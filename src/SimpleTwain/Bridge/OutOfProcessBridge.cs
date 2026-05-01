// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SimpleTwain.Ipc;

namespace SimpleTwain.Bridge;

/// <summary>Default bridge for x64 consumers: launches the bundled
/// <c>SimpleTwain.Host.x86.exe</c> and talks to it over named pipes (control)
/// + memory-mapped files (image data). Crashes in the host produce a
/// <see cref="TwainHostException"/> rather than killing the consumer's
/// process -- the same robustness pattern as Cerner's BrowserTools host.</summary>
internal sealed class OutOfProcessBridge : IBridge
{
    private readonly TwainSessionOptions _options;
    private readonly ILogger? _log;

    private Process? _hostProcess;
    private NamedPipeClientStream? _pipe;
    private string? _pipeName;
    private CancellationTokenSource? _readLoopCts;
    private Task? _readLoopTask;
    private Task? _heartbeatTask;

    // Pipe writes happen from heartbeat, request, page-ack, cancellation,
    // and shutdown paths -- all of which can race. Without a write lock,
    // two writes can interleave length+payload bytes and corrupt the wire
    // format. The host has the same lock; the consumer needs one too.
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private readonly Dictionary<Guid, TaskCompletionSource<IpcEnvelope>> _pendingResponses = new();
    private readonly object _pendingLock = new();

    /// <summary>Page channel: while a scan is active,
    /// <see cref="ScanStreamAsync"/> drains pages from here as the host
    /// reports them. Bounded to give backpressure and avoid runaway memory
    /// if the consumer is slow.</summary>
    private Channel<ScannedPage>? _pageChannel;
    private TaskCompletionSource<ScanComplete>? _scanCompletionTcs;
    // bool TCS to keep net48-compat (the non-generic TCS landed in .NET 5).
    private TaskCompletionSource<bool>? _configDialogTcs;

    private DateTime _lastHostHeartbeat = DateTime.UtcNow;
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HeartbeatGrace = TimeSpan.FromSeconds(8); // 3 missed = dead

    public OutOfProcessBridge(TwainSessionOptions options)
    {
        _options = options;
        _log = options.Logger;
    }

    public async Task ConnectAsync(CancellationToken ct)
    {
        var hostExe = HostExtractor.EnsureExtracted();

        // Random pipe name; passed to the child via command-line argument.
        _pipeName = "SimpleTwain_" + Guid.NewGuid().ToString("N");

        var psi = new ProcessStartInfo
        {
            FileName = hostExe,
            Arguments = $"--pipe \"{_pipeName}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(hostExe) ?? ".",
        };
        if (_options.UseSyntheticScanner)
            psi.EnvironmentVariables["SIMPLETWAIN_TESTMODE"] = "1";

        _hostProcess = Process.Start(psi)
            ?? throw new TwainHostException("Process.Start returned null for host exe.");
        _log?.LogInformation("SimpleTwain host started (pid={Pid}, exe={Exe})", _hostProcess.Id, hostExe);

        // Connect the pipe. The host creates the server side and waits.
        _pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(_options.HostStartupTimeout);
            await _pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TwainHostException(
                $"Host did not accept pipe connection within {_options.HostStartupTimeout.TotalSeconds:0}s. " +
                $"See log at %LOCALAPPDATA%\\SimpleTwain\\logs\\.");
        }

        _readLoopCts = new CancellationTokenSource();
        _readLoopTask = Task.Run(() => ReadLoopAsync(_readLoopCts.Token), CancellationToken.None);

        // Hello handshake -- also acts as initial heartbeat.
        var helloAck = await SendAndAwaitAsync<HelloAck>(IpcOp.Hello, new HelloRequest
        {
            ApplicationName = _options.ApplicationName,
            Manufacturer = _options.Manufacturer,
            ApplicationVersion = _options.ApplicationVersion.ToString(),
            UseSyntheticScanner = _options.UseSyntheticScanner,
        }, ct).ConfigureAwait(false);

        _log?.LogInformation("Host hello: protocol={P}, hostVersion={V}, hostPid={Pid}",
            helloAck.ProtocolVersion, helloAck.HostVersion, helloAck.HostProcessId);

        _lastHostHeartbeat = DateTime.UtcNow;
        _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(_readLoopCts.Token), CancellationToken.None);
    }

    public async Task<IReadOnlyList<ScannerInfo>> ListScannersAsync(CancellationToken ct)
    {
        var result = await SendAndAwaitAsync<ListScannersResult>(IpcOp.ListScanners, payload: null, ct).ConfigureAwait(false);
        var list = new List<ScannerInfo>(result.Scanners.Count);
        foreach (var dto in result.Scanners)
            list.Add(ToScannerInfo(dto));
        return list;
    }

    public async Task<ScannerInfo?> GetDefaultScannerAsync(CancellationToken ct)
    {
        var result = await SendAndAwaitAsync<GetDefaultScannerResult>(IpcOp.GetDefaultScanner, payload: null, ct).ConfigureAwait(false);
        return result.Scanner is null ? null : ToScannerInfo(result.Scanner);
    }

    public async IAsyncEnumerable<ScannedPage> ScanStreamAsync(
        ScanRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (_pageChannel != null)
            throw new InvalidOperationException("Another scan is already in progress on this session.");

        _pageChannel = Channel.CreateBounded<ScannedPage>(new BoundedChannelOptions(8)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _scanCompletionTcs = new TaskCompletionSource<ScanComplete>(TaskCreationOptions.RunContinuationsAsynchronously);

        var beginPayload = new BeginScanRequest
        {
            ScannerId = request.ScannerId,
            ColorMode = request.ColorMode.ToString(),
            Resolution = request.Resolution,
            PaperSource = request.PaperSource.ToString(),
            Duplex = request.Duplex,
            PageWidthInches = request.PageSize?.WidthInches,
            PageHeightInches = request.PageSize?.HeightInches,
            ShowScannerUI = request.ShowScannerUI,
            MaxPages = request.MaxPages,
            OwnerHwnd = request.OwnerHwnd.ToInt64(),
            PreferredFormat = request.PreferredFormat?.ToString(),
        };

        await SendAsync(PipeProtocol.New(IpcOp.BeginScan, beginPayload), ct).ConfigureAwait(false);

        // Stream pages. ct.Register fires Cancel on the wire; the host then
        // emits ScanComplete (with whatever pages it managed) and drains.
        using var ctRegistration = ct.Register(() =>
        {
            try { SendAsync(PipeProtocol.New(IpcOp.Cancel, payload: null), CancellationToken.None).GetAwaiter().GetResult(); }
            catch { /* best-effort */ }
        });

        try
        {
            while (true)
            {
                var hasItem = await _pageChannel.Reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false);
                if (!hasItem) break;
                while (_pageChannel.Reader.TryRead(out var page))
                    yield return page;
            }
        }
        finally
        {
            // ScanComplete completes the TCS; we await it to surface any
            // host-side error before letting the consumer move on.
            try { await _scanCompletionTcs.Task.ConfigureAwait(false); }
            finally
            {
                _pageChannel = null;
                _scanCompletionTcs = null;
            }
        }
    }

    public async Task ShowConfigDialogAsync(IntPtr ownerHwnd, CancellationToken ct)
    {
        _configDialogTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendAsync(PipeProtocol.New(IpcOp.ShowConfigDialog, new ShowConfigDialogRequest
        {
            OwnerHwnd = ownerHwnd.ToInt64(),
        }), ct).ConfigureAwait(false);
        using var reg = ct.Register(() => _configDialogTcs.TrySetCanceled());
        await _configDialogTcs.Task.ConfigureAwait(false);
        _configDialogTcs = null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_pipe?.IsConnected == true)
                await SendAsync(PipeProtocol.New(IpcOp.Shutdown, payload: null), CancellationToken.None)
                    .ConfigureAwait(false);
        }
        catch { /* host might already be gone */ }

        // Give the host a moment to exit cleanly on its own. Tearing down
        // the pipe while the host is still mid-write produces "pipe broken"
        // errors that aren't actually problems but pollute logs.
        if (_hostProcess is not null && !_hostProcess.HasExited)
        {
            try { _hostProcess.WaitForExit(1500); } catch { }
        }

        _readLoopCts?.Cancel();
        try { _pipe?.Dispose(); } catch { }
        try { if (_readLoopTask is not null) await _readLoopTask.ConfigureAwait(false); } catch { }
        try { if (_heartbeatTask is not null) await _heartbeatTask.ConfigureAwait(false); } catch { }

        if (_hostProcess is not null && !_hostProcess.HasExited)
        {
            try { _hostProcess.Kill(); } catch { }
        }
        _hostProcess?.Dispose();
    }

    // -- internals -----------------------------------------------------------

    private async Task<T> SendAndAwaitAsync<T>(IpcOp op, object? payload, CancellationToken ct)
    {
        var envelope = PipeProtocol.New(op, payload);
        var tcs = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingLock) _pendingResponses[envelope.Id] = tcs;

        await SendAsync(envelope, ct).ConfigureAwait(false);

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        var response = await tcs.Task.ConfigureAwait(false);

        if (response.Op == IpcOp.Error)
        {
            var err = response.GetPayload<IpcError>() ?? new IpcError { Message = "Unknown error" };
            throw TranslateError(err);
        }

        var typed = response.GetPayload<T>()
            ?? throw new TwainException($"Empty/invalid payload for response to {op}.");
        return typed;
    }

    private async Task SendAsync(IpcEnvelope envelope, CancellationToken ct)
    {
        if (_pipe is null || !_pipe.IsConnected)
            throw new TwainHostException("IPC pipe is not connected.");
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await PipeProtocol.WriteAsync(_pipe, envelope, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var msg = await PipeProtocol.ReadAsync(_pipe!, ct).ConfigureAwait(false);
                if (msg is null) break;
                _lastHostHeartbeat = DateTime.UtcNow;
                Dispatch(msg);
            }
        }
        catch (OperationCanceledException) { /* shutdown */ }
        catch (Exception ex)
        {
            _log?.LogError(ex, "IPC read loop crashed");
            FailEverythingPending(new TwainHostException("Host disconnected unexpectedly.", ex));
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(HeartbeatInterval, ct).ConfigureAwait(false);
                if (DateTime.UtcNow - _lastHostHeartbeat > HeartbeatGrace)
                {
                    _log?.LogError("Host heartbeat lost (last seen {Ago}s ago)",
                        (DateTime.UtcNow - _lastHostHeartbeat).TotalSeconds);
                    FailEverythingPending(new TwainHostException("Host heartbeat lost; assumed crashed."));
                    return;
                }
                try { await SendAsync(PipeProtocol.New(IpcOp.Heartbeat, payload: null), ct).ConfigureAwait(false); }
                catch { /* read loop will surface the disconnect */ }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Dispatch(IpcEnvelope msg)
    {
        // Match a correlated response if any.
        if (msg.CorrelationId is { } corr)
        {
            TaskCompletionSource<IpcEnvelope>? tcs;
            lock (_pendingLock)
            {
                _pendingResponses.TryGetValue(corr, out tcs);
                if (tcs is not null) _pendingResponses.Remove(corr);
            }
            tcs?.TrySetResult(msg);
            if (tcs is not null) return;
        }

        switch (msg.Op)
        {
            case IpcOp.Heartbeat:
            case IpcOp.HeartbeatAck:
                // touched _lastHostHeartbeat already
                break;

            case IpcOp.PageReady:
                HandlePageReady(msg);
                break;

            case IpcOp.ScanComplete:
                HandleScanComplete(msg);
                break;

            case IpcOp.ConfigDialogClosed:
                _configDialogTcs?.TrySetResult(true);
                break;

            case IpcOp.Error:
                {
                    var err = msg.GetPayload<IpcError>() ?? new IpcError { Message = "Unknown error" };
                    var ex = TranslateError(err);
                    _scanCompletionTcs?.TrySetException(ex);
                    _configDialogTcs?.TrySetException(ex);
                }
                break;

            case IpcOp.Goodbye:
                _readLoopCts?.Cancel();
                break;
        }
    }

    private void HandlePageReady(IpcEnvelope msg)
    {
        if (_pageChannel is null) return;
        var dto = msg.GetPayload<PageReady>();
        if (dto is null) return;

        // Read bytes out of the shared-memory file. Copy into a managed
        // array; release the MMF immediately. Avoids a 100MB blob through
        // the pipe (the original spec issue) and avoids long-lived shared
        // memory pressure.
        byte[] bytes;
        using (var mmf = MemoryMappedFile.OpenExisting(dto.MmfName, MemoryMappedFileRights.Read))
        using (var view = mmf.CreateViewAccessor(0, dto.Length, MemoryMappedFileAccess.Read))
        {
            bytes = new byte[dto.Length];
            view.ReadArray(0, bytes, 0, dto.Length);
        }

        // Acknowledge so the host can release its MMF mapping.
        _ = SendAsync(PipeProtocol.New(IpcOp.PageAck, new { dto.PageNumber }, msg.Id), CancellationToken.None);

        var page = new ScannedPage(
            PageNumber: dto.PageNumber,
            IsBackSide: dto.IsBackSide,
            WidthPixels: dto.WidthPixels,
            HeightPixels: dto.HeightPixels,
            Dpi: dto.Dpi,
            ColorMode: ParseEnum<ColorMode>(dto.ColorMode),
            ImageData: bytes,
            Format: ParseEnum<ImageFormat>(dto.Format));

        if (!_pageChannel.Writer.TryWrite(page))
        {
            // Channel is bounded; if writer fails we're in shutdown.
            _log?.LogWarning("Dropped page {N}: channel closed.", page.PageNumber);
        }
    }

    private void HandleScanComplete(IpcEnvelope msg)
    {
        var dto = msg.GetPayload<ScanComplete>() ?? new ScanComplete();
        _pageChannel?.Writer.TryComplete();
        _scanCompletionTcs?.TrySetResult(dto);
    }

    private void FailEverythingPending(Exception ex)
    {
        TaskCompletionSource<IpcEnvelope>[] all;
        lock (_pendingLock)
        {
            all = new TaskCompletionSource<IpcEnvelope>[_pendingResponses.Count];
            var i = 0;
            foreach (var kv in _pendingResponses) all[i++] = kv.Value;
            _pendingResponses.Clear();
        }
        foreach (var t in all) t.TrySetException(ex);

        _pageChannel?.Writer.TryComplete(ex);
        _scanCompletionTcs?.TrySetException(ex);
        _configDialogTcs?.TrySetException(ex);
    }

    private static ScannerInfo ToScannerInfo(ScannerInfoDto dto) =>
        new(dto.Id, dto.Name, dto.Manufacturer, dto.ProductFamily,
            Version.TryParse(dto.DriverVersion, out var v) ? v : new Version(0, 0),
            dto.IsDefault);

    private static T ParseEnum<T>(string s) where T : struct, Enum =>
        Enum.TryParse<T>(s, ignoreCase: true, out var v) ? v : default;

    private static TwainException TranslateError(IpcError err) =>
        err.Type switch
        {
            nameof(PaperJamException) => new PaperJamException(),
            nameof(NoPaperException) => new NoPaperException(),
            nameof(ScannerNotFoundException) => new ScannerNotFoundException(err.Message),
            nameof(ScanCancelledException) => new ScanCancelledException(),
            nameof(TwainHostException) => new TwainHostException(err.Message),
            _ => new TwainException(string.IsNullOrEmpty(err.Detail)
                ? err.Message
                : $"{err.Message}\n{err.Detail}"),
        };
}

// SPDX-License-Identifier: MIT
// SimpleTwain.Host.x86: a 32-bit helper process that loads TWAIN_32.DLL
// and serves a single SimpleTwain client over a named pipe.
//
// Lifecycle:
//   1. Parse --pipe <name>.
//   2. Create the named-pipe server side and wait for the client.
//   3. Hello/HelloAck handshake.
//   4. Pump IPC messages forever; route TWAIN work to the engine.
//   5. Goodbye / Shutdown -> exit cleanly.
//
// Crashes inside the TWAIN driver kill THIS process, not the client. The
// client detects the exit (heartbeat or pipe close) and surfaces a
// TwainHostException.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using SimpleTwain.Ipc;
using SimpleTwain.Native;

namespace SimpleTwain.Host;

internal static class Program
{
    private static StreamWriter? _log;
    private static TwainEngine? _engine;
    private static NamedPipeServerStream? _pipe;
    private static readonly SemaphoreSlim WriteLock = new(1, 1);
    private static readonly System.Collections.Generic.Dictionary<int, MemoryMappedFile> ActiveMmfs = new();

    [STAThread]
    private static int Main(string[] args)
    {
        var pipeName = ParsePipeName(args);
        if (string.IsNullOrEmpty(pipeName))
        {
            Console.Error.WriteLine("usage: SimpleTwain.Host.x86 --pipe <name>");
            return 2;
        }

        InitLog();
        Log("host start, pid={0}, pipe={1}, exe={2}", Process.GetCurrentProcess().Id, pipeName, Assembly.GetExecutingAssembly().Location);

        // Last-resort log for unobserved background-task exceptions
        // (DOCIMAGING-9191 fix).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log("UNHANDLED: {0}", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log("UNOBSERVED TASK: {0}", e.Exception);
            e.SetObserved();
        };

        try
        {
            RunAsync(pipeName).GetAwaiter().GetResult();
            Log("host exit clean");
            return 0;
        }
        catch (Exception ex)
        {
            Log("host fatal: {0}", ex);
            return 1;
        }
        finally
        {
            try { _engine?.Dispose(); } catch { }
            try { _pipe?.Dispose(); } catch { }
            try { _log?.Flush(); _log?.Dispose(); } catch { }
        }
    }

    private static string? ParsePipeName(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--pipe") return args[i + 1];
        return null;
    }

    private static void InitLog()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SimpleTwain", "logs");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"host-{DateTime.Now:yyyyMMdd-HHmmss}-{Process.GetCurrentProcess().Id}.log");
            _log = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            { AutoFlush = true };
        }
        catch
        {
            // Logging is best-effort. If we can't write to LOCALAPPDATA we
            // just don't log.
        }
    }

    private static void Log(string fmt, params object?[] args)
    {
        try
        {
            _log?.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] " + string.Format(fmt, args));
        }
        catch { }
    }

    private static async Task RunAsync(string pipeName)
    {
        _pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        Log("waiting for client...");
        await _pipe.WaitForConnectionAsync().ConfigureAwait(false);
        Log("client connected");

        while (_pipe.IsConnected)
        {
            IpcEnvelope? msg;
            try { msg = await PipeProtocol.ReadAsync(_pipe, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is System.IO.EndOfStreamException)
            {
                // Consumer disposed the pipe without saying goodbye.
                // That's normal during process exit and not interesting.
                Log("pipe closed by consumer");
                break;
            }

            if (msg is null) break;

            try
            {
                await HandleAsync(msg).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is System.ObjectDisposedException)
            {
                // Pipe already broken (consumer disposed mid-conversation).
                // Best-effort handler -- can't reply, just exit.
                Log("pipe broken during op={0}, exiting", msg.Op);
                break;
            }
            catch (Exception ex)
            {
                Log("handler error for op={0}: {1}", msg.Op, ex);
                try { await SendErrorAsync(msg.Id, ex).ConfigureAwait(false); }
                catch { /* pipe is gone too */ }
            }

            if (msg.Op == IpcOp.Shutdown)
                break;
        }

        Log("client loop exited");
    }

    private static async Task HandleAsync(IpcEnvelope msg)
    {
        switch (msg.Op)
        {
            case IpcOp.Hello: await HandleHelloAsync(msg).ConfigureAwait(false); break;
            case IpcOp.Heartbeat: await SendAsync(IpcOp.HeartbeatAck, null, msg.Id).ConfigureAwait(false); break;
            case IpcOp.ListScanners: await HandleListAsync(msg).ConfigureAwait(false); break;
            case IpcOp.GetDefaultScanner: await HandleGetDefaultAsync(msg).ConfigureAwait(false); break;
            case IpcOp.BeginScan: await HandleBeginScanAsync(msg).ConfigureAwait(false); break;
            case IpcOp.PageAck: HandlePageAck(msg); break;
            case IpcOp.ShowConfigDialog: await HandleShowConfigAsync(msg).ConfigureAwait(false); break;
            case IpcOp.Cancel: /* TODO: route to engine cancellation */ break;
            case IpcOp.Shutdown:
                await SendAsync(IpcOp.Goodbye, null, msg.Id).ConfigureAwait(false);
                break;
        }
    }

    private static Task HandleHelloAsync(IpcEnvelope msg)
    {
        var hello = msg.GetPayload<HelloRequest>() ?? new HelloRequest();
        Version v;
        try { v = new Version(hello.ApplicationVersion); }
        catch { v = new Version(1, 0); }

        _engine = new TwainEngine(
            hello.ApplicationName,
            hello.Manufacturer,
            v,
            useSyntheticScanner: hello.UseSyntheticScanner);
        Log("engine created (synthetic={0})", _engine.UseSyntheticScanner);
        return SendAsync(IpcOp.HelloAck, new HelloAck
        {
            ProtocolVersion = 1,
            HostVersion = (Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0)).ToString(),
            HostProcessId = Process.GetCurrentProcess().Id,
        }, msg.Id);
    }

    private static async Task HandleListAsync(IpcEnvelope msg)
    {
        var raw = await _engine!.ListScannersAsync().ConfigureAwait(false);
        var dto = new ListScannersResult();
        foreach (var s in raw)
        {
            dto.Scanners.Add(new ScannerInfoDto
            {
                Id = s.Id,
                Name = s.Name,
                Manufacturer = s.Manufacturer,
                ProductFamily = s.ProductFamily,
                DriverVersion = s.DriverVersion,
                IsDefault = s.IsDefault,
            });
        }
        await SendAsync(IpcOp.ListScannersResult, dto, msg.Id).ConfigureAwait(false);
    }

    private static async Task HandleGetDefaultAsync(IpcEnvelope msg)
    {
        var s = await _engine!.GetDefaultScannerAsync().ConfigureAwait(false);
        var dto = new GetDefaultScannerResult();
        if (s is not null)
            dto.Scanner = new ScannerInfoDto
            {
                Id = s.Id,
                Name = s.Name,
                Manufacturer = s.Manufacturer,
                ProductFamily = s.ProductFamily,
                DriverVersion = s.DriverVersion,
                IsDefault = true,
            };
        await SendAsync(IpcOp.GetDefaultScannerResult, dto, msg.Id).ConfigureAwait(false);
    }

    private static async Task HandleBeginScanAsync(IpcEnvelope msg)
    {
        var req = msg.GetPayload<BeginScanRequest>() ?? new BeginScanRequest();

        var pageCount = 0;
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scannerName = "";

        EnginePageHandler onPage = (page) =>
        {
            pageCount++;
            try { ForwardPage(page).GetAwaiter().GetResult(); }
            catch (Exception ex) { Log("forward page failed: {0}", ex); }
        };
        EngineErrorHandler onErr = (ex) => done.TrySetException(ex);
        EngineCompleteHandler onDone = (n) => done.TrySetResult(n);

        _engine!.PageScanned += onPage;
        _engine.ErrorOccurred += onErr;
        _engine.ScanCompleted += onDone;

        var sw = Stopwatch.StartNew();
        try
        {
            var er = new EngineScanRequest
            {
                ScannerId = req.ScannerId,
                ColorMode = req.ColorMode,
                Resolution = req.Resolution,
                PaperSource = req.PaperSource,
                Duplex = req.Duplex,
                PageWidthInches = req.PageWidthInches,
                PageHeightInches = req.PageHeightInches,
                ShowScannerUI = req.ShowScannerUI,
                MaxPages = req.MaxPages,
                OwnerHwnd = new IntPtr(req.OwnerHwnd),
                PreferredFormat = req.PreferredFormat,
            };

            // Discover the scanner name for the ScanComplete payload.
            try
            {
                var sc = string.IsNullOrEmpty(req.ScannerId)
                    ? await _engine.GetDefaultScannerAsync().ConfigureAwait(false)
                    : System.Linq.Enumerable.FirstOrDefault(
                        await _engine.ListScannersAsync().ConfigureAwait(false),
                        s => s.Id == req.ScannerId);
                if (sc is not null) scannerName = sc.Name;
            }
            catch { }

            await _engine.ScanAsync(er).ConfigureAwait(false);
            await done.Task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await SendErrorAsync(msg.Id, ex).ConfigureAwait(false);
        }
        finally
        {
            _engine.PageScanned -= onPage;
            _engine.ErrorOccurred -= onErr;
            _engine.ScanCompleted -= onDone;
            sw.Stop();
        }

        await SendAsync(IpcOp.ScanComplete, new ScanComplete
        {
            PageCount = pageCount,
            ScannerName = scannerName,
            ElapsedTicks = sw.Elapsed.Ticks,
        }, msg.Id).ConfigureAwait(false);
    }

    private static Task ForwardPage(EnginePage page)
    {
        // Stage bytes in a memory-mapped file and announce via pipe.
        // Memory-mapped because pages can be 100 MB+ and we don't want to
        // shovel that through a synchronous pipe write.
        var mmfName = "SimpleTwain_Page_" + Guid.NewGuid().ToString("N");
        var len = page.ImageData.Length;

        // Edge case: 0-byte page (we still want to emit it so the consumer
        // sees the page count). Use 1 byte minimum.
        var capacity = Math.Max(1, len);

        var mmf = MemoryMappedFile.CreateNew(mmfName, capacity);
        try
        {
            using (var view = mmf.CreateViewAccessor(0, capacity))
                if (len > 0) view.WriteArray(0, page.ImageData, 0, len);

            lock (ActiveMmfs) ActiveMmfs[page.PageNumber] = mmf;
            mmf = null!; // ownership transferred
        }
        finally
        {
            mmf?.Dispose();
        }

        return SendAsync(IpcOp.PageReady, new PageReady
        {
            PageNumber = page.PageNumber,
            IsBackSide = page.IsBackSide,
            WidthPixels = page.WidthPixels,
            HeightPixels = page.HeightPixels,
            Dpi = page.Dpi,
            ColorMode = page.ColorMode,
            Format = page.Format,
            MmfName = mmfName,
            Length = len,
        }, correlationId: null);
    }

    private static void HandlePageAck(IpcEnvelope msg)
    {
        try
        {
            // Best-effort parse: { "PageNumber": N }.
            var json = System.Text.Json.JsonSerializer.SerializeToElement(msg.Payload);
            if (!json.TryGetProperty("pageNumber", out var prop) &&
                !json.TryGetProperty("PageNumber", out prop))
                return;
            var n = prop.GetInt32();
            MemoryMappedFile? mmf = null;
            lock (ActiveMmfs)
            {
                if (ActiveMmfs.TryGetValue(n, out mmf)) ActiveMmfs.Remove(n);
            }
            mmf?.Dispose();
        }
        catch (Exception ex) { Log("PageAck parse failed: {0}", ex); }
    }

    private static async Task HandleShowConfigAsync(IpcEnvelope msg)
    {
        var req = msg.GetPayload<ShowConfigDialogRequest>() ?? new ShowConfigDialogRequest();
        await _engine!.ShowConfigDialogAsync(new IntPtr(req.OwnerHwnd)).ConfigureAwait(false);
        // Foreground the consumer's window once the dialog closes -- the
        // Citrix z-order fix from EDM-1978/DOCIMAGING-5989. SafeForeground
        // walks the process tree to handle Citrix helper processes too.
        try
        {
            if (req.OwnerHwnd != 0)
                ForegroundHelper.RaiseToFront(new IntPtr(req.OwnerHwnd));
        }
        catch { }
        await SendAsync(IpcOp.ConfigDialogClosed, null, msg.Id).ConfigureAwait(false);
    }

    private static async Task SendAsync(IpcOp op, object? payload, Guid? correlationId)
    {
        if (_pipe is null || !_pipe.IsConnected) return;
        await WriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await PipeProtocol.WriteAsync(_pipe, PipeProtocol.New(op, payload, correlationId), CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static Task SendErrorAsync(Guid correlationId, Exception ex)
    {
        var dto = new IpcError
        {
            Type = ex.GetType().Name,
            Message = ex.Message,
            Detail = ex.ToString(),
        };
        return SendAsync(IpcOp.Error, dto, correlationId);
    }
}

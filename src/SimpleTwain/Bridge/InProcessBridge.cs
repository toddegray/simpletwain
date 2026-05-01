// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SimpleTwain.Native;

namespace SimpleTwain.Bridge;

/// <summary>Drives TWAIN_32.DLL directly inside the consumer process.
/// Only valid when the consumer is x86 (TWAIN_32.DLL cannot be loaded into
/// an x64 process). For x64 use <see cref="OutOfProcessBridge"/>.</summary>
internal sealed class InProcessBridge : IBridge
{
    private readonly TwainSessionOptions _options;
    private readonly ILogger? _log;
    private TwainEngine? _engine;

    public InProcessBridge(TwainSessionOptions options)
    {
        _options = options;
        _log = options.Logger;
    }

    public Task ConnectAsync(CancellationToken ct)
    {
        // Bitness compatibility: x86 consumers can load TWAIN_32.DLL; x64
        // consumers need twaindsm.dll (the 2.x DSM, sometimes shipped by
        // Windows, sometimes provided by the driver vendor). Synthetic
        // mode bypasses both.
        if (!_options.UseSyntheticScanner)
        {
            if (Environment.Is64BitProcess && !TwainDsmProbe.Has64BitDsm())
                throw new TwainHostException(
                    "InProcess host mode requires the 64-bit TWAIN DSM (twaindsm.dll) " +
                    "to be installed when the consumer process is x64. " +
                    "Either install the 64-bit DSM, switch to TwainHostMode.OutOfProcessX86, " +
                    "or set TwainSessionOptions.UseSyntheticScanner = true for testing.");

            if (!Environment.Is64BitProcess && !TwainDsmProbe.Has32BitDsm())
                throw new TwainHostException(
                    "InProcess host mode requires the 32-bit TWAIN DSM (twain_32.dll) " +
                    "to be present in SysWOW64 when the consumer process is x86.");
        }

        _engine = new TwainEngine(
            _options.ApplicationName,
            _options.Manufacturer,
            _options.ApplicationVersion,
            useSyntheticScanner: _options.UseSyntheticScanner);
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<ScannerInfo>> ListScannersAsync(CancellationToken ct)
    {
        var raw = await _engine!.ListScannersAsync(ct).ConfigureAwait(false);
        var list = new List<ScannerInfo>(raw.Count);
        foreach (var s in raw)
            list.Add(new ScannerInfo(s.Id, s.Name, s.Manufacturer, s.ProductFamily,
                Version.TryParse(s.DriverVersion, out var v) ? v : new Version(0, 0),
                s.IsDefault));
        return list;
    }

    public async Task<ScannerInfo?> GetDefaultScannerAsync(CancellationToken ct)
    {
        var s = await _engine!.GetDefaultScannerAsync(ct).ConfigureAwait(false);
        if (s is null) return null;
        return new ScannerInfo(s.Id, s.Name, s.Manufacturer, s.ProductFamily,
            Version.TryParse(s.DriverVersion, out var v) ? v : new Version(0, 0),
            true);
    }

    public async IAsyncEnumerable<ScannedPage> ScanStreamAsync(
        ScanRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateBounded<ScannedPage>(new BoundedChannelOptions(8)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        var completionTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnPage(EnginePage p)
        {
            var page = new ScannedPage(
                PageNumber: p.PageNumber,
                IsBackSide: p.IsBackSide,
                WidthPixels: p.WidthPixels,
                HeightPixels: p.HeightPixels,
                Dpi: p.Dpi,
                ColorMode: ParseEnum<ColorMode>(p.ColorMode),
                ImageData: p.ImageData,
                Format: ParseEnum<ImageFormat>(p.Format));
            channel.Writer.TryWrite(page);
        }
        void OnError(Exception ex)
        {
            channel.Writer.TryComplete(ex);
            completionTcs.TrySetException(ex);
        }
        void OnComplete(int count)
        {
            channel.Writer.TryComplete();
            completionTcs.TrySetResult(count);
        }

        _engine!.PageScanned += OnPage;
        _engine.ErrorOccurred += OnError;
        _engine.ScanCompleted += OnComplete;

        try
        {
            var engineRequest = new EngineScanRequest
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
                OwnerHwnd = request.OwnerHwnd,
                PreferredFormat = request.PreferredFormat?.ToString(),
            };
            // Kick off the scan; do NOT await yet -- pages stream while it runs.
            var scanTask = _engine.ScanAsync(engineRequest, ct);

            // ReadAllAsync isn't on the net48 surface of ChannelReader, so
            // hand-rolled equivalent.
            while (await channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out var page))
                    yield return page;
            }

            await scanTask.ConfigureAwait(false);
        }
        finally
        {
            _engine.PageScanned -= OnPage;
            _engine.ErrorOccurred -= OnError;
            _engine.ScanCompleted -= OnComplete;
        }
    }

    public Task ShowConfigDialogAsync(IntPtr ownerHwnd, CancellationToken ct) =>
        _engine!.ShowConfigDialogAsync(ownerHwnd, ct);

    public ValueTask DisposeAsync()
    {
        _engine?.Dispose();
        _engine = null;
        return default;
    }

    private static T ParseEnum<T>(string s) where T : struct, Enum =>
        Enum.TryParse<T>(s, ignoreCase: true, out var v) ? v : default;
}

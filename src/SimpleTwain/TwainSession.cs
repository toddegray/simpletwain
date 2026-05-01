// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SimpleTwain.Bridge;

namespace SimpleTwain;

/// <summary>The single public type a consumer uses. Construct via
/// <see cref="CreateAsync"/>; dispose to release the host. Methods are
/// thread-safe but only one scan can be in flight at a time per session.</summary>
public sealed class TwainSession : IAsyncDisposable
{
    private readonly TwainSessionOptions _options;
    private readonly IBridge _bridge;
    private bool _disposed;

    private TwainSession(TwainSessionOptions options, IBridge bridge)
    {
        _options = options;
        _bridge = bridge;
    }

    /// <summary>Build and connect the host. Always succeeds or throws --
    /// no half-constructed sessions.</summary>
    public static async Task<TwainSession> CreateAsync(
        TwainSessionOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new TwainSessionOptions();

        var mode = options.HostMode;
        if (mode == TwainHostMode.Auto)
        {
            if (options.UseSyntheticScanner)
            {
                // Synthetic mode -- pipe overhead is unnecessary, run in
                // process for speed.
                mode = TwainHostMode.InProcess;
            }
            else if (!Environment.Is64BitProcess)
            {
                // x86 consumer: in-process always. Has been the easy
                // case since 1992.
                mode = TwainHostMode.InProcess;
            }
            else
            {
                // x64 consumer: spawn the x86 host. This is safer than
                // in-process for two reasons:
                //   1. Many vendor TWAIN drivers (Canon, legacy Fujitsu)
                //      ship x86-only DLLs that won't load into x64.
                //   2. Qt-based DSes (e.g. the TWAIN Working Group sample
                //      DS) crash under non-Qt x64 hosts because their
                //      WndProc state assumes Qt's filter is installed.
                //      32-bit Qt 4 dialogs are unaffected.
                // Crash isolation is a free bonus -- a driver crash kills
                // the host, not the consumer.
                mode = TwainHostMode.OutOfProcessX86;
            }
        }

        IBridge bridge = mode switch
        {
            TwainHostMode.InProcess => new InProcessBridge(options),
            TwainHostMode.OutOfProcessX86 => new OutOfProcessBridge(options),
            _ => throw new ArgumentException($"Unknown host mode {mode}"),
        };

        try
        {
            await bridge.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await bridge.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        options.Logger?.LogInformation("SimpleTwain session ready (mode={Mode})", mode);
        return new TwainSession(options, bridge);
    }

    /// <summary>Enumerate all TWAIN scanners registered with the DSM.</summary>
    public Task<IReadOnlyList<ScannerInfo>> ListScannersAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return _bridge.ListScannersAsync(ct);
    }

    /// <summary>Returns the system-default TWAIN scanner, or null if none.</summary>
    public Task<ScannerInfo?> GetDefaultScannerAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return _bridge.GetDefaultScannerAsync(ct);
    }

    /// <summary>Run a complete scan and aggregate every page in memory.
    /// For very large jobs prefer <see cref="ScanStreamAsync"/>.</summary>
    /// <param name="request">Scan parameters.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="ct">Cancellation. If at least one page was captured
    /// before cancellation, the partial result is returned and no
    /// exception is thrown. If zero pages were captured,
    /// <see cref="ScanCancelledException"/> is thrown.</param>
    public async Task<ScanResult> ScanAsync(
        ScanRequest request,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (request is null) throw new ArgumentNullException(nameof(request));

        var pages = new List<ScannedPage>();
        var sw = Stopwatch.StartNew();
        var scannerName = "";

        try
        {
            await foreach (var page in _bridge.ScanStreamAsync(request, ct).ConfigureAwait(false))
            {
                pages.Add(page);
                progress?.Report(new ScanProgress(page.PageNumber, "PageReceived"));
            }
        }
        catch (OperationCanceledException) when (pages.Count > 0)
        {
            // Partial-results-on-cancel semantics: return what we got.
        }
        catch (OperationCanceledException) when (pages.Count == 0)
        {
            throw new ScanCancelledException();
        }

        sw.Stop();

        if (string.IsNullOrEmpty(scannerName))
        {
            try
            {
                if (request.ScannerId is null)
                {
                    scannerName = (await _bridge.GetDefaultScannerAsync(CancellationToken.None).ConfigureAwait(false))?.Name ?? "";
                }
                else
                {
                    foreach (var s in await _bridge.ListScannersAsync(CancellationToken.None).ConfigureAwait(false))
                        if (s.Id == request.ScannerId) { scannerName = s.Name; break; }
                }
            }
            catch { /* best-effort */ }
        }

        return new ScanResult(pages, sw.Elapsed, scannerName);
    }

    /// <summary>Stream pages as they're produced by the scanner. Use this
    /// for batches large enough that holding all pages in memory is
    /// painful (e.g. 200-page legal docs at 600 DPI color).</summary>
    public IAsyncEnumerable<ScannedPage> ScanStreamAsync(
        ScanRequest request,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (request is null) throw new ArgumentNullException(nameof(request));
        return _bridge.ScanStreamAsync(request, ct);
    }

    /// <summary>Show the system-provided "Select Source" dialog, parented
    /// to <paramref name="ownerHwnd"/>. Always works regardless of whether
    /// per-user .ini files exist (DOCIMAGING-5850 fix).</summary>
    public Task ShowConfigurationDialogAsync(IntPtr ownerHwnd, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return _bridge.ShowConfigDialogAsync(ownerHwnd, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _bridge.DisposeAsync().ConfigureAwait(false);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(TwainSession));
    }
}

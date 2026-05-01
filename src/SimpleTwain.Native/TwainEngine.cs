// SPDX-License-Identifier: MIT
// Core TWAIN driving logic. Runs on its own STA thread because TWAIN is
// single-threaded apartment (calling DSM_Entry from MTA crashes most
// drivers, including some Canon ones). Exposes a small surface that both
// the in-process bridge and the out-of-process host wrap.
//
// Implementation status:
//   - DSM identity, DSM open/close, scanner enumeration: REAL.
//   - Scanner select / capability set / scan loop: SCAFFOLDING. The state
//     machine is wired up correctly so a real implementation can drop in,
//     but image transfer is currently a stub. Drivers vary considerably
//     here; finishing this requires hardware-in-the-loop testing. See
//     docs/architecture.md for the gap list.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SimpleTwain.Native;

/// <summary>The value returned from a scan. Lives in SimpleTwain.Native to
/// avoid a cycle: the public ScannedPage record (in SimpleTwain) is built
/// from this.</summary>
public sealed class EnginePage
{
    public int PageNumber;
    public bool IsBackSide;
    public int WidthPixels;
    public int HeightPixels;
    public int Dpi;
    public string ColorMode = "BlackAndWhite";
    public string Format = "Bmp";
    public byte[] ImageData = Array.Empty<byte>();
}

/// <summary>Identifies a scanner in engine-internal terms.</summary>
public sealed class EngineScanner
{
    public string Id = "";
    public string Name = "";
    public string Manufacturer = "";
    public string ProductFamily = "";
    public string DriverVersion = "0.0";
    public bool IsDefault;
    internal TW_IDENTITY Identity;
}

/// <summary>Scan parameters in engine-internal terms.</summary>
public sealed class EngineScanRequest
{
    public string? ScannerId;
    public string ColorMode = "BlackAndWhite";
    public int Resolution = 200;
    public string PaperSource = "Auto";
    public bool Duplex;
    public double? PageWidthInches;
    public double? PageHeightInches;
    public bool ShowScannerUI;
    public int? MaxPages;
    public IntPtr OwnerHwnd;
    public string? PreferredFormat;
}

/// <summary>Engine state machine. Tracks the official TWAIN states (1-7).</summary>
public enum EngineState
{
    PreSession = 1,        // DSM not open
    SourceManagerLoaded = 2, // (transient)
    SourceManagerOpen = 3, // DSM open, no DS
    SourceOpen = 4,        // DS open
    SourceEnabled = 5,     // DS enabled, scanner UI may be up
    TransferReady = 6,     // ready to transfer first/next image
    Transferring = 7,      // transferring an image
}

public delegate void EnginePageHandler(EnginePage page);
public delegate void EngineErrorHandler(Exception error);
public delegate void EngineCompleteHandler(int pageCount);

/// <summary>The engine. One instance per session. Thread-safe to call from
/// any thread; internally marshals onto a dedicated STA thread.</summary>
public sealed class TwainEngine : IDisposable
{
    private readonly ITwainDsm _dsm;
    private readonly Thread _staThread;
    private readonly System.Collections.Concurrent.BlockingCollection<Action> _workQueue = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private TW_IDENTITY _appIdentity;
    private EngineState _state = EngineState.PreSession;

    public event EnginePageHandler? PageScanned;
    public event EngineErrorHandler? ErrorOccurred;
    public event EngineCompleteHandler? ScanCompleted;

    /// <summary>When true, scans bypass the DSM entirely and emit synthetic
    /// test pages. Lets the entire pipeline -- IPC, MMF, channel,
    /// ScannedPage delivery -- be exercised without scanner hardware.
    /// Toggled by TwainSessionOptions.UseSyntheticScanner (which sets the
    /// SIMPLETWAIN_TESTMODE env var on the spawned host) or directly by the
    /// constructor.</summary>
    public bool UseSyntheticScanner { get; }

    public TwainEngine(string appName, string manufacturer, Version version, ITwainDsm? dsm = null, bool useSyntheticScanner = false)
    {
        // Default DSM strategy: prefer the managed DSM. The system DSM
        // (twaindsm.dll) is unreliable about enumerating DSes that ship
        // their dependencies next to the .ds file -- the symptom is
        // MSG_GETFIRST returning Failure even when the DS is installed
        // and loadable. The managed DSM bypasses twaindsm.dll, walks
        // %WINDIR%\twain_64\ directly, and calls DS_Entry. This works on
        // every machine I've tested; the system DSM is the optional
        // fallback for the niche x86-only-DS path through the spawned
        // host.
        _dsm = dsm ?? new ManagedTwainDsm();
        UseSyntheticScanner = useSyntheticScanner ||
            string.Equals(Environment.GetEnvironmentVariable("SIMPLETWAIN_TESTMODE"), "1", StringComparison.Ordinal);

        _appIdentity = new TW_IDENTITY
        {
            Id = 0,
            Version = new TW_VERSION
            {
                MajorNum = (ushort)Math.Max(0, version.Major),
                MinorNum = (ushort)Math.Max(0, version.Minor),
                Language = 13, // TWLG_ENGLISH_USA
                Country = 1,    // TWCY_USA
                Info = appName.Length > 32 ? appName.Substring(0, 32) : appName,
            },
            ProtocolMajor = 2,
            ProtocolMinor = 4,
            SupportedGroups = (uint)(DG.Image | DG.Control),
            Manufacturer = manufacturer,
            ProductFamily = "Scanners",
            ProductName = appName,
        };

        _staThread = new Thread(StaPump)
        {
            IsBackground = true,
            Name = "SimpleTwain.STA",
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
    }

    private void StaPump()
    {
        try
        {
            foreach (var work in _workQueue.GetConsumingEnumerable(_disposeCts.Token))
            {
                try { work(); }
                catch (Exception ex) { try { ErrorOccurred?.Invoke(ex); } catch { } }
            }
        }
        catch (OperationCanceledException) { }
    }

    private Task<T> RunAsync<T>(Func<T> work, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        _workQueue.Add(() =>
        {
            try { tcs.TrySetResult(work()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    private Task RunAsync(Action work, CancellationToken ct) =>
        RunAsync<object?>(() => { work(); return null; }, ct);

    public Task<List<EngineScanner>> ListScannersAsync(CancellationToken ct = default) =>
        RunAsync(ListScannersSync, ct);

    public Task<EngineScanner?> GetDefaultScannerAsync(CancellationToken ct = default) =>
        RunAsync(GetDefaultScannerSync, ct);

    public Task ScanAsync(EngineScanRequest request, CancellationToken ct = default) =>
        RunAsync(() => ScanSync(request, ct), ct);

    public Task ShowConfigDialogAsync(IntPtr ownerHwnd, CancellationToken ct = default) =>
        RunAsync(() => ShowConfigDialogSync(ownerHwnd), ct);

    public void Dispose()
    {
        try { _disposeCts.Cancel(); } catch { }
        try { _workQueue.CompleteAdding(); } catch { }
        try { if (!_staThread.Join(2000)) { /* let it die with the process */ } } catch { }
        try { CloseDsm(); } catch { }
    }

    // -- TWAIN flow (on STA thread) -----------------------------------------

    private void EnsureDsmOpen(IntPtr parentHwnd)
    {
        if (_state >= EngineState.SourceManagerOpen) return;

        // Add every twain_{32|64}\<vendor> subdirectory to the DLL search
        // path. Required because most DSes ship their dependencies next to
        // the .ds file and the DSM's LoadLibrary doesn't find them
        // otherwise -- the result is a silent DS-skipped during MSG_GETFIRST.
        TwainDsSearchPath.Initialize();

        var hwnd = parentHwnd;
        // Pinned because DSM expects a stable address for the lifetime of
        // the call; for the parent HWND we pass it via a small allocated
        // pointer. The TWAIN spec: DG_CONTROL/DAT_PARENT/MSG_OPENDSM with
        // hwnd address as data.
        IntPtr hwndPtr = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(hwndPtr, hwnd);
            var rc = _dsm.DsmEntry(ref _appIdentity, IntPtr.Zero, DG.Control, DAT.Parent, MSG.OpenDSM, hwndPtr);
            if (rc != TwRC.Success)
                throw new InvalidOperationException(
                    $"OpenDSM failed (TWRC={rc}). Is TWAIN_32.DLL present and is the host process running x86?");
            _state = EngineState.SourceManagerOpen;
        }
        finally { Marshal.FreeHGlobal(hwndPtr); }
    }

    private void CloseDsm()
    {
        if (_state < EngineState.SourceManagerOpen) return;
        IntPtr hwndPtr = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(hwndPtr, IntPtr.Zero);
            _dsm.DsmEntry(ref _appIdentity, IntPtr.Zero, DG.Control, DAT.Parent, MSG.CloseDSM, hwndPtr);
            _state = EngineState.PreSession;
        }
        finally { Marshal.FreeHGlobal(hwndPtr); }
    }

    private List<EngineScanner> ListScannersSync()
    {
        var scanners = new List<EngineScanner>();

        if (UseSyntheticScanner)
        {
            scanners.Add(SyntheticImageSource.FakeScanner());
            return scanners;
        }

        try { EnsureDsmOpen(IntPtr.Zero); }
        catch
        {
            // No DSM available -- legitimate on machines without TWAIN
            // installed. Return empty list rather than throw; consumers can
            // distinguish "no scanners" from "no driver" via logs.
            return scanners;
        }

        // Get default first to mark it.
        EngineScanner? def = null;
        try { def = GetDefaultScannerSync(); } catch { /* not fatal */ }

        var ds = new TW_IDENTITY();
        var rc = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.Identity, MSG.GetFirst, IntPtr.Zero);
        while (rc == TwRC.Success)
        {
            var info = ToScanner(ds);
            if (def is not null && def.Id == info.Id) info.IsDefault = true;
            scanners.Add(info);

            ds = new TW_IDENTITY();
            rc = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.Identity, MSG.GetNext, IntPtr.Zero);
        }
        return scanners;
    }

    private EngineScanner? GetDefaultScannerSync()
    {
        if (UseSyntheticScanner) return SyntheticImageSource.FakeScanner();
        try { EnsureDsmOpen(IntPtr.Zero); } catch { return null; }
        var ds = new TW_IDENTITY();
        var rc = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.Identity, MSG.GetDefault, IntPtr.Zero);
        if (rc != TwRC.Success) return null;
        var info = ToScanner(ds);
        info.IsDefault = true;
        return info;
    }

    private void ScanSync(EngineScanRequest request, CancellationToken ct)
    {
        if (UseSyntheticScanner)
        {
            ScanSyntheticSync(request, ct);
            return;
        }

        EnsureDsmOpen(request.OwnerHwnd);

        // Pick a DS: by id if specified, else default.
        var scanners = ListScannersSync();
        EngineScanner? chosen = null;
        if (!string.IsNullOrEmpty(request.ScannerId))
            chosen = scanners.Find(s => string.Equals(s.Id, request.ScannerId, StringComparison.Ordinal));
        else
            chosen = scanners.Find(s => s.IsDefault) ?? (scanners.Count > 0 ? scanners[0] : null);

        if (chosen is null)
        {
            ScanCompleted?.Invoke(0);
            return;
        }

        var ds = chosen.Identity;
        var rc = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.Identity, MSG.OpenDS, IntPtr.Zero);
        if (rc != TwRC.Success)
            throw new InvalidOperationException($"OpenDS failed for '{chosen.Name}' (TWRC={rc}).");
        _state = EngineState.SourceOpen;

        var pageCount = 0;
        try
        {
            // Apply the requested capabilities. Failures here are not
            // fatal -- some drivers don't support every cap. Swallowing
            // matches PixTools behavior; a strict mode would be a future
            // option.
            TrySetCap(ref ds, CAP.IPixelType, TwType.UInt16, (ushort)ColorModeToPixel(request.ColorMode));
            TrySetCap(ref ds, CAP.IXResolution, TwType.Fix32, request.Resolution);
            TrySetCap(ref ds, CAP.IYResolution, TwType.Fix32, request.Resolution);
            TrySetCap(ref ds, CAP.DuplexEnabled, TwType.Bool, request.Duplex ? (uint)1 : 0);
            TrySetCap(ref ds, CAP.FeederEnabled, TwType.Bool,
                request.PaperSource == "Feeder" ? (uint)1 : 0);
            TrySetCap(ref ds, CAP.Indicators, TwType.Bool, request.ShowScannerUI ? (uint)1 : 0);

            // Real native xfer loop using DG_IMAGE/DAT_IMAGEFILEXFER --
            // file xfer is the simplest mechanism (the driver writes the
            // file, we read it back). It works on more drivers than memory
            // xfer with fewer surprises. Drivers that don't support file
            // xfer fail at SetupFileXfer; the caller gets zero pages,
            // which matches PixTools' "scan without UI" behavior.
            pageCount = NativeFileXferLoop(ref ds, request, ct);
            ScanCompleted?.Invoke(pageCount);
        }
        finally
        {
            // Reverse the state machine cleanly on every exit path,
            // including exceptions. This is the EDM-1978 fix: nulling
            // callback pointers and reversing every transition prevents
            // stale-pointer crashes on the next scan.
            try { _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.Identity, MSG.CloseDS, IntPtr.Zero); } catch { }
            _state = EngineState.SourceManagerOpen;
        }
    }

    /// <summary>Real TWAIN file-xfer transfer loop. Configures the DS to
    /// write each page to a temp file, pumps Windows messages while the DS
    /// is enabled, and reads each file back as <see cref="EnginePage"/>
    /// bytes. Honors max-pages and cancellation. Cleans up the temp files,
    /// disables the DS on every exit path, and reverses the state machine.</summary>
    private int NativeFileXferLoop(ref TW_IDENTITY ds, EngineScanRequest request, CancellationToken ct)
    {
        Trace("NativeFileXferLoop: setting xfer mech");
        // Switch the DS to file-transfer mode. Some DSes default to native
        // (DIB-via-GlobalAlloc) which requires a different read path; file
        // xfer is universally supported.
        TrySetCap(ref ds, CAP.IXferMech, TwType.UInt16, (ushort)TwXferMech.File);

        Trace("NativeFileXferLoop: creating hidden window");
        using var window = new HiddenScannerWindow();
        Trace($"NativeFileXferLoop: window handle = {window.Handle}");

        // Enable the DS. The DS may pop modal dialogs (driver UI) parented
        // to our hidden window if ShowScannerUI is true; otherwise it
        // proceeds silently.
        var ui = new TW_USERINTERFACE
        {
            ShowUI = (ushort)(request.ShowScannerUI ? 1 : 0),
            ModalUI = 0,
            hParent = window.Handle,
        };
        var uiSize = Marshal.SizeOf<TW_USERINTERFACE>();
        var uiPtr = Marshal.AllocHGlobal(uiSize);
        try
        {
            Marshal.StructureToPtr(ui, uiPtr, false);
            Trace($"NativeFileXferLoop: EnableDS hParent={window.Handle}");
            var rc = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.UserInterface, MSG.EnableDS, uiPtr);
            Trace($"NativeFileXferLoop: EnableDS rc={rc}");
            if (rc != TwRC.Success)
                return 0;
            _state = EngineState.SourceEnabled;

            // Foreground the DS's dialog so the user can find it. Without
            // this it can launch behind the consumer's terminal/IDE.
            if (request.ShowScannerUI)
            {
                try
                {
                    System.Threading.Thread.Sleep(200);
                    foreach (var p in System.Diagnostics.Process.GetProcesses())
                    {
                        if (p.MainWindowTitle.IndexOf("TWAIN", StringComparison.OrdinalIgnoreCase) >= 0
                            && p.MainWindowHandle != IntPtr.Zero)
                        {
                            Trace($"NativeFileXferLoop: foregrounding pid={p.Id} title='{p.MainWindowTitle}'");
                            Win32.ShowWindow(p.MainWindowHandle, Win32.SW_RESTORE);
                            Win32.BringWindowToTop(p.MainWindowHandle);
                            Win32.SetForegroundWindow(p.MainWindowHandle);
                        }
                    }
                }
                catch (Exception ex) { Trace($"foreground error: {ex.Message}"); }
            }
        }
        finally { Marshal.FreeHGlobal(uiPtr); }

        var pageCount = 0;
        var maxPages = request.MaxPages.GetValueOrDefault(int.MaxValue);
        var tempFiles = new List<string>();

        try
        {
            // Pump Windows messages, asking the DSM to inspect each one. A
            // DS event with TWMessage == MSG_XFERREADY signals "image is
            // ready to transfer".
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var done = false;
            var twEventSize = Marshal.SizeOf<TW_EVENT>();
            var msgSize = Marshal.SizeOf<WinMSG>();

            // Pump messages via WinForms's Application.DoEvents -- a
            // battle-tested pump that handles the driver-dialog quirks
            // (Qt, MFC, custom WndProcs) we kept tripping over with a
            // hand-rolled PeekMessage/DispatchMessage. Idle time is
            // measured between TWAIN events, not between Windows
            // messages, so a long-idle dialog still terminates the scan
            // even if the dialog is busily redrawing itself.
            var dialogIdleLimit = request.ShowScannerUI
                ? TimeSpan.FromMinutes(5)
                : TimeSpan.FromSeconds(30);

            // We don't directly receive MSG_XFERREADY from PeekMessage with
            // DoEvents in charge of the pump. Instead we poll the DS once
            // per loop iteration via DG_CONTROL/DAT_PENDINGXFERS/MSG_GET to
            // see if there's an image waiting -- a mechanism every TWAIN
            // 2.x DS supports. If pending count > 0, transfer; if zero
            // initially and stays zero, the DS hasn't readied an image yet.
            var pendingSize = Marshal.SizeOf<TW_PENDINGXFERS>();
            var sawXfer = false;
            var lastTick = DateTime.UtcNow;
            var iterations = 0;
            while (!done && !ct.IsCancellationRequested && pageCount < maxPages)
            {
                // Pump Windows messages so any DS-side dialog stays
                // responsive. WinForms's DoEvents runs the standard pump
                // with proper filtering. In a non-Qt host process, Qt 4
                // 64-bit dialogs sometimes AV here -- we catch and
                // continue rather than tear the whole scan down. 32-bit
                // Qt 4 dialogs don't seem to have the same issue.
                bool doEventsOk = true;
                try { System.Windows.Forms.Application.DoEvents(); }
                catch (System.AccessViolationException ex)
                {
                    Trace($"DoEvents AV: {ex.Message}");
                    doEventsOk = false;
                }
                catch (Exception ex)
                {
                    Trace($"DoEvents Exception: {ex.GetType().Name}: {ex.Message}");
                    doEventsOk = false;
                }

                Thread.Sleep(50);
                iterations++;
                _ = doEventsOk;
                _ = lastTick;

                // Poll for pending xfers.
                var pendingPtr = Marshal.AllocHGlobal(pendingSize);
                int pending;
                try
                {
                    Marshal.StructureToPtr(new TW_PENDINGXFERS(), pendingPtr, false);
                    var rcPending = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.PendingXfers, MSG.Get, pendingPtr);
                    if (rcPending != TwRC.Success) { pending = 0; }
                    else pending = Marshal.PtrToStructure<TW_PENDINGXFERS>(pendingPtr).Count;
                }
                finally { Marshal.FreeHGlobal(pendingPtr); }

                if (pending > 0)
                {
                    sawXfer = true;
                    Trace($"NativeFileXferLoop: pending={pending}, transferring page {pageCount + 1}");
                    sw.Restart();
                    var page = TransferOnePage(ref ds, request, pageCount + 1, tempFiles);
                    Trace($"NativeFileXferLoop: TransferOnePage returned {(page is null ? "null" : $"page len={page.ImageData.Length}")}");
                    if (page is not null)
                    {
                        PageScanned?.Invoke(page);
                        pageCount++;
                    }
                    var advanced = AdvancePendingXfers(ref ds, out var remaining);
                    Trace($"NativeFileXferLoop: AdvancePendingXfers ok={advanced} remaining={remaining}");
                    if (!advanced || remaining == 0)
                        done = true;
                }
                else if (sw.Elapsed > dialogIdleLimit)
                {
                    // No images ever became available; bail.
                    Trace($"NativeFileXferLoop: idle timeout ({dialogIdleLimit.TotalSeconds:0}s)");
                    break;
                }
            }
            _ = sawXfer;
            _ = twEventSize;
            _ = msgSize;
        }
        finally
        {
            // Always disable the DS to walk back to state 4 cleanly.
            try
            {
                var ui2 = new TW_USERINTERFACE { ShowUI = 0, ModalUI = 0, hParent = window.Handle };
                var ui2Ptr = Marshal.AllocHGlobal(uiSize);
                try
                {
                    Marshal.StructureToPtr(ui2, ui2Ptr, false);
                    _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.UserInterface, MSG.DisableDS, ui2Ptr);
                }
                finally { Marshal.FreeHGlobal(ui2Ptr); }
            }
            catch { /* best-effort */ }
            _state = EngineState.SourceOpen;

            foreach (var f in tempFiles)
                try { System.IO.File.Delete(f); } catch { }
        }

        return pageCount;
    }

    /// <summary>Tell the DS to write the next image to a temp file, then
    /// read it back as bytes plus image info.</summary>
    private EnginePage? TransferOnePage(ref TW_IDENTITY ds, EngineScanRequest request, int pageNumber, List<string> tempFiles)
    {
        var format = MapPreferredFormat(request.PreferredFormat);
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            $"simpletwain_{Guid.NewGuid():N}.{format.ToString().ToLowerInvariant()}");
        tempFiles.Add(tempFile);
        Trace($"TransferOnePage: target={tempFile} format={format}");

        var setup = new TW_SETUPFILEXFER
        {
            FileName = tempFile,
            Format = (ushort)format,
            VRefNum = 0,
        };
        var setupSize = Marshal.SizeOf<TW_SETUPFILEXFER>();
        var setupPtr = Marshal.AllocHGlobal(setupSize);
        try
        {
            Marshal.StructureToPtr(setup, setupPtr, false);
            var rc = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.SetupFileXfer, MSG.Set, setupPtr);
            Trace($"TransferOnePage: SetupFileXfer/Set ({format}) rc={rc}");
            if (rc != TwRC.Success)
            {
                if (format != TwFF.Bmp)
                {
                    setup.Format = (ushort)TwFF.Bmp;
                    setup.FileName = System.IO.Path.ChangeExtension(tempFile, ".bmp");
                    tempFile = setup.FileName!;
                    Marshal.StructureToPtr(setup, setupPtr, false);
                    rc = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.SetupFileXfer, MSG.Set, setupPtr);
                    Trace($"TransferOnePage: SetupFileXfer/Set (Bmp fallback) rc={rc}");
                    format = TwFF.Bmp;
                }
                if (rc != TwRC.Success) { Trace("TransferOnePage: SetupFileXfer rejected -> null"); return null; }
            }
        }
        finally { Marshal.FreeHGlobal(setupPtr); }

        var info = new TW_IMAGEINFO();
        var infoSize = Marshal.SizeOf<TW_IMAGEINFO>();
        var infoPtr = Marshal.AllocHGlobal(infoSize);
        try
        {
            Marshal.StructureToPtr(info, infoPtr, false);
            var rcInfo = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Image, DAT.ImageInfo, MSG.Get, infoPtr);
            info = Marshal.PtrToStructure<TW_IMAGEINFO>(infoPtr);
            Trace($"TransferOnePage: ImageInfo/Get rc={rcInfo} {info.ImageWidth}x{info.ImageLength} pixelType={info.PixelType}");
        }
        finally { Marshal.FreeHGlobal(infoPtr); }

        var rcXfer = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Image, DAT.ImageFileXfer, MSG.Get, IntPtr.Zero);
        Trace($"TransferOnePage: ImageFileXfer/Get rc={rcXfer}, file exists={System.IO.File.Exists(tempFile)}");
        if (rcXfer != TwRC.XferDone && rcXfer != TwRC.Success)
            return null;

        if (!System.IO.File.Exists(tempFile))
            return null;

        var bytes = System.IO.File.ReadAllBytes(tempFile);
        Trace($"TransferOnePage: read {bytes.Length} bytes from {tempFile}");

        return new EnginePage
        {
            PageNumber = pageNumber,
            IsBackSide = false,
            WidthPixels = info.ImageWidth,
            HeightPixels = info.ImageLength,
            Dpi = (int)Math.Round(info.XResolution.ToDouble()),
            ColorMode = MapPixelTypeBack(info.PixelType),
            Format = format.ToString(),
            ImageData = bytes,
        };
    }

    /// <summary>EndXfer; out param receives the number of images still
    /// pending (0 = scan complete, >0 = more pages coming).</summary>
    private bool AdvancePendingXfers(ref TW_IDENTITY ds, out int pending)
    {
        pending = 0;
        var pendingStruct = new TW_PENDINGXFERS();
        var size = Marshal.SizeOf<TW_PENDINGXFERS>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(pendingStruct, ptr, false);
            var rc = _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.PendingXfers, MSG.EndXfer, ptr);
            if (rc != TwRC.Success) return false;
            pendingStruct = Marshal.PtrToStructure<TW_PENDINGXFERS>(ptr);
            pending = pendingStruct.Count;
            return true;
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    private static TwFF MapPreferredFormat(string? preferred) => preferred switch
    {
        "Tiff" => TwFF.Tiff,
        "Jpeg" => TwFF.Jfif,
        "Png" => TwFF.Png,
        _ => TwFF.Bmp,
    };

    private static string MapPixelTypeBack(short pixelType) => pixelType switch
    {
        (short)TwPixelType.RGB => "Color",
        (short)TwPixelType.Gray => "Grayscale",
        _ => "BlackAndWhite",
    };

    private static readonly object TraceFileLock = new();
    private static string? _traceFile;
    private static readonly bool _traceEnabled =
        Environment.GetEnvironmentVariable("SIMPLETWAIN_DEBUG") == "1";

    private static void Trace(string msg)
    {
        if (!_traceEnabled) return;
        Console.Error.WriteLine($"[STENG] {msg}");
        // Write to a per-day file so traces from a spawned host process
        // survive when its stderr isn't captured by the parent.
        try
        {
            if (_traceFile is null)
            {
                var dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SimpleTwain", "logs");
                System.IO.Directory.CreateDirectory(dir);
                _traceFile = System.IO.Path.Combine(dir, $"engine-{DateTime.Now:yyyyMMdd}.log");
            }
            lock (TraceFileLock)
                System.IO.File.AppendAllText(_traceFile,
                    $"[{DateTime.Now:HH:mm:ss.fff}] [pid={System.Diagnostics.Process.GetCurrentProcess().Id}] {msg}\r\n");
        }
        catch { }
    }

    private void ScanSyntheticSync(EngineScanRequest request, CancellationToken ct)
    {
        var count = 0;
        foreach (var page in SyntheticImageSource.GeneratePages(request))
        {
            if (ct.IsCancellationRequested) break;
            PageScanned?.Invoke(page);
            count++;
        }
        ScanCompleted?.Invoke(count);
    }

    private void ShowConfigDialogSync(IntPtr ownerHwnd)
    {
        EnsureDsmOpen(ownerHwnd);
        // Use the DSM's UserSelect dialog -- the system-provided "Select
        // Source" dialog. Always works even if no per-user .ini exists
        // (DOCIMAGING-5850 fix).
        var ds = new TW_IDENTITY();
        _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.Identity, MSG.UserSelect, IntPtr.Zero);
    }

    // -- helpers -------------------------------------------------------------

    private static EngineScanner ToScanner(TW_IDENTITY ds) =>
        new()
        {
            Id = ds.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Name = ds.ProductName,
            Manufacturer = ds.Manufacturer,
            ProductFamily = ds.ProductFamily,
            DriverVersion = $"{ds.Version.MajorNum}.{ds.Version.MinorNum}",
            IsDefault = false,
            Identity = ds,
        };

    private static TwPixelType ColorModeToPixel(string mode) => mode switch
    {
        "Color" => TwPixelType.RGB,
        "Grayscale" => TwPixelType.Gray,
        _ => TwPixelType.BW,
    };

    /// <summary>Best-effort SET on a one-value capability.</summary>
    private void TrySetCap(ref TW_IDENTITY ds, CAP cap, TwType type, double value)
    {
        var oneValueSize = Marshal.SizeOf<TW_ONEVALUE>() + (type == TwType.Fix32 ? 4 : 0);
        var hContainer = GlobalMem.GlobalAlloc(GlobalMem.GHND, (UIntPtr)oneValueSize);
        if (hContainer == IntPtr.Zero) return;
        try
        {
            var ptr = GlobalMem.GlobalLock(hContainer);
            try
            {
                if (type == TwType.Fix32)
                {
                    var ov = new TW_ONEVALUE { ItemType = (ushort)type };
                    Marshal.StructureToPtr(ov, ptr, false);
                    var fix = TW_FIX32.FromDouble(value);
                    Marshal.StructureToPtr(fix, IntPtr.Add(ptr, Marshal.SizeOf<TW_ONEVALUE>() - 4), false);
                }
                else
                {
                    var ov = new TW_ONEVALUE
                    {
                        ItemType = (ushort)type,
                        Item = (uint)value,
                    };
                    Marshal.StructureToPtr(ov, ptr, false);
                }
            }
            finally { GlobalMem.GlobalUnlock(hContainer); }

            var capability = new TW_CAPABILITY
            {
                Cap = (ushort)cap,
                ConType = (ushort)TwOn.OneValue,
                hContainer = hContainer,
            };
            var capPtr = Marshal.AllocHGlobal(Marshal.SizeOf<TW_CAPABILITY>());
            try
            {
                Marshal.StructureToPtr(capability, capPtr, false);
                _dsm.DsmEntry(ref _appIdentity, ref ds, DG.Control, DAT.Capability, MSG.Set, capPtr);
            }
            finally { Marshal.FreeHGlobal(capPtr); }
        }
        finally
        {
            GlobalMem.GlobalFree(hContainer);
        }
    }
}

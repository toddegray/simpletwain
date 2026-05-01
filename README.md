# SimpleTwain

A small, MIT-licensed C# wrapper around TWAIN. Async/await native, multi-targets `net48 / net6.0-windows / net8.0-windows`, ships an embedded 32-bit host so x64 consumers can drive 32-bit TWAIN drivers without bitness contortions.

```csharp
await using var session = await TwainSession.CreateAsync();
var result = await session.ScanAsync(new ScanRequest
{
    ColorMode = ColorMode.Color,
    Resolution = 300,
    Duplex = true,
});
foreach (var page in result.Pages)
    File.WriteAllBytes($"page_{page.PageNumber}.bmp", page.ImageData.ToArray());
```

The full public API is eleven types in [`src/SimpleTwain/PublicApi.cs`](src/SimpleTwain/PublicApi.cs).

---

## Scope

SimpleTwain enumerates TWAIN scanners, drives a scan, and gives you the resulting image bytes. That's it. It does **not** do:

- Image cleanup (deskew, despeckle, blank-page detection, auto-rotate, dropout). For that you want a dedicated image-enhancement library.
- OCR, barcode reading, patch-code detection.
- WIA. Different API, possibly a sister library later.
- Linux, macOS. Windows-only.
- ICAP / TWAIN Direct.

If you need any of the above, this isn't your library.

## Status

**v0.1.** Public API is frozen. Scanning has been verified end-to-end against the TWAIN Working Group's Sample DS, producing a real 1700×2200 24-bit BMP through the full pipeline (consumer process → spawned 32-bit host → managed DSM → vendor `DS_Entry` → file transfer → memory-mapped delivery → consumer file write). 38 unit tests pass, including 8 end-to-end tests that drive a real spawned host process.

It hasn't been tested against production hardware (e.g. Fujitsu fi-series, Canon DR-series, Brother MFC). The protocol code is the same code that worked against the Sample DS, so the path is plausible — but I can't claim it's been driven against a real flatbed/feeder yet.

There is no NuGet package yet. Build from source.

## Hello, world

```csharp
using SimpleTwain;

await using var session = await TwainSession.CreateAsync(new TwainSessionOptions
{
    ApplicationName = "My Scanning App",
});

var scanners = await session.ListScannersAsync();
var result = await session.ScanAsync(new ScanRequest
{
    ScannerId = scanners.FirstOrDefault()?.Id,   // null = system default
    ColorMode = ColorMode.Color,
    Resolution = 300,
    Duplex = true,
    MaxPages = 50,
    OwnerHwnd = Handle,
});

foreach (var page in result.Pages)
    await File.WriteAllBytesAsync(
        $"page_{page.PageNumber:D3}{(page.IsBackSide ? "B" : "F")}.bmp",
        page.ImageData.ToArray());
```

For very large jobs, stream pages instead of buffering them all in memory:

```csharp
await foreach (var page in session.ScanStreamAsync(request, ct))
    await SaveToDisk(page);
```

## Architecture

```
┌──────────────────────────────────────────┐
│ Consumer App (AnyCPU or x64)             │
│   SimpleTwain.dll                        │
│         │                                │
│         ▼                                │
│   TwainSession ─── IBridge ──┐           │
│                              │           │
└──────────────────────────────┼───────────┘
                               │ named pipe (control)
                               │ memory-mapped files (page bytes)
                               ▼
        ┌──────────────────────────────────────┐
        │ SimpleTwain.Host.x86.exe (32-bit)    │
        │   - extracted to %LOCALAPPDATA% on   │
        │     first use, embedded as a         │
        │     resource in SimpleTwain.dll      │
        │   - one STA thread per scan          │
        │         │                            │
        │         ▼                            │
        │   ManagedTwainDsm                    │
        │     ├─ scans %WINDIR%\twain_32\      │
        │     ├─ pre-loads each *.ds with      │
        │     │  LOAD_WITH_ALTERED_SEARCH_PATH │
        │     ├─ calls DS_Entry directly       │
        │     │  (skips the system DSM, whose  │
        │     │  enumeration is unreliable on  │
        │     │  some installs)                │
        │     └─ registers DAT_ENTRYPOINT      │
        │         │                            │
        │         ▼                            │
        │   vendor TWAIN Data Source           │
        └──────────────────────────────────────┘
```

### Why the out-of-process 32-bit host

1. **x86-only drivers exist.** Some vendor TWAIN drivers ship 32-bit DLLs that cannot be loaded into an x64 process. The 32-bit host hides the bitness mismatch from the consumer.
2. **Crash isolation.** A driver crash kills the host process; the consumer raises `TwainHostException` and can retry.
3. **Qt-based DSes.** The TWAIN Working Group Sample DS uses Qt 4 internally. From a non-Qt x64 host its WndProc dereferences uninitialized state and the process AVs. The 32-bit Qt 4 build doesn't hit the same path. Driving Qt-based DSes through the x86 host is the path that actually works in this codebase.

`TwainHostMode.Auto` defaults to:
- **x64 consumer** → `OutOfProcessX86` (the validated path).
- **x86 consumer** → `InProcess`.
- **synthetic mode** → `InProcess`.

`TwainHostMode.InProcess` is still available as an explicit opt-in for x64 consumers who know their target driver is well-behaved.

### Why a managed DSM

The system DSM (`twaindsm.dll` on x64, `twain_32.dll` on x86) enumerates TWAIN data sources and forwards calls to them. On the dev machine where I built this, the 64-bit system DSM successfully *loaded* the Sample DS but failed `MSG_GETFIRST` because its internal table recorded `DS_Entry` as null — making the scanner invisible to every TWAIN consumer on that machine.

[`ManagedTwainDsm`](src/SimpleTwain.Native/ManagedTwainDsm.cs) is a managed reimplementation of the DSM:

1. Walks `%WINDIR%\twain_64\<vendor>\*.ds` (or twain_32 for the 32-bit host).
2. Pre-loads each `.ds` with `LoadLibraryEx(LOAD_WITH_ALTERED_SEARCH_PATH)` so the DS's vendor-bundled dependencies (Qt, FreeImage, custom DLLs) resolve.
3. Calls `DS_Entry` directly for both enumeration and operation.
4. Registers `DAT_ENTRYPOINT` callbacks at `OpenDS` time per the TWAIN 2.x spec.
5. Marshals destination identities into the data parameter for `OpenDS` / `CloseDS`.

It uses the same `ITwainDsm` interface as the system-DSM wrapper, so the engine doesn't care which is in use.

## Synthetic mode

SimpleTwain ships a synthetic scanner so you can integrate without hardware. Set `TwainSessionOptions.UseSyntheticScanner = true` and the session emits real BMP bytes (a hand-rolled 24-bit BMP encoder) through the full production pipeline — host process spawn, named-pipe IPC, memory-mapped file image transfer, `ScannedPage` delivery. The bytes are valid Windows bitmaps with a per-page colored header, gradient body, checkerboard footer, and a "P*N*" page-number label. They open in any image viewer.

```csharp
await using var session = await TwainSession.CreateAsync(new TwainSessionOptions
{
    UseSyntheticScanner = true,
});
// scan exactly like normal — no driver required
```

The samples auto-fall-back to synthetic mode when no TWAIN drivers are installed.

## Project layout

| Folder | Contents |
|---|---|
| [`src/SimpleTwain/`](src/SimpleTwain) | Public AnyCPU library. Multi-targets `net48;net6.0-windows;net8.0-windows`. |
| [`src/SimpleTwain.Native/`](src/SimpleTwain.Native) | P/Invoke types, the managed DSM, the engine, the BMP writer. |
| [`src/SimpleTwain.Host.x86/`](src/SimpleTwain.Host.x86) | The 32-bit host exe. Embedded as a resource into `SimpleTwain.dll` at build time. |
| [`samples/ConsoleSample/`](samples/ConsoleSample) | Smallest scan-to-disk app. `--test` for synthetic mode, `--diag` for DSM diagnostics. |
| [`samples/WinFormsSample/`](samples/WinFormsSample) | Refresh + scan + preview, WinForms. |
| [`samples/WpfSample/`](samples/WpfSample) | Same, in WPF. |
| [`tests/SimpleTwain.Tests/`](tests/SimpleTwain.Tests) | xUnit tests, including 8 end-to-end tests against the synthetic backend. |
| [`docs/`](docs) | Architecture, troubleshooting, Citrix notes. |

## Building from source

Requires .NET 8 SDK.

```powershell
dotnet build SimpleTwain.sln
dotnet test tests/SimpleTwain.Tests/SimpleTwain.Tests.csproj
```

The build target `EmbedHostExecutable` in [`src/SimpleTwain/SimpleTwain.csproj`](src/SimpleTwain/SimpleTwain.csproj) compiles the x86 host first and embeds its output into `SimpleTwain.dll`.

To run the console sample against your real TWAIN scanner:

```powershell
dotnet run --project samples/ConsoleSample
```

To force synthetic mode:

```powershell
dotnet run --project samples/ConsoleSample -- --test --pages=3
```

To run a DSM diagnostic probe (useful when troubleshooting "no scanners found"):

```powershell
dotnet run --project samples/ConsoleSample -- --diag
```

## Public API surface

```csharp
public sealed class TwainSession : IAsyncDisposable
{
    public static Task<TwainSession> CreateAsync(TwainSessionOptions? options = null, CancellationToken ct = default);

    public Task<IReadOnlyList<ScannerInfo>> ListScannersAsync(CancellationToken ct = default);
    public Task<ScannerInfo?> GetDefaultScannerAsync(CancellationToken ct = default);

    public Task<ScanResult> ScanAsync(ScanRequest request, IProgress<ScanProgress>? progress = null, CancellationToken ct = default);
    public IAsyncEnumerable<ScannedPage> ScanStreamAsync(ScanRequest request, CancellationToken ct = default);

    public Task ShowConfigurationDialogAsync(IntPtr ownerHwnd, CancellationToken ct = default);

    public ValueTask DisposeAsync();
}

public sealed record TwainSessionOptions { /* ApplicationName, HostMode, Logger, UseSyntheticScanner, ... */ }
public sealed record ScanRequest          { /* ScannerId, ColorMode, Resolution, Duplex, PageSize, MaxPages, OwnerHwnd, ... */ }
public sealed record ScannedPage          { /* PageNumber, IsBackSide, WidthPixels, HeightPixels, Dpi, ColorMode, ImageData, Format */ }
public sealed record ScanResult           { /* Pages, Elapsed, ScannerName */ }
public sealed record ScannerInfo          { /* Id, Name, Manufacturer, ProductFamily, DriverVersion, IsDefault */ }
public sealed record ScanProgress         { /* CurrentPage, Status */ }
public sealed record PageSize             { /* WidthInches, HeightInches; with Letter, Legal, A4, A3, A5 presets */ }

public enum TwainHostMode { Auto, InProcess, OutOfProcessX86 }
public enum ColorMode     { BlackAndWhite, Grayscale, Color }
public enum PaperSource   { Auto, Flatbed, Feeder }
public enum ImageFormat   { Tiff, Jpeg, Png, Bmp }

public class TwainException             : Exception { }
public class TwainHostException         : TwainException { }
public class ScannerNotFoundException   : TwainException { }
public class ScanCancelledException     : TwainException { }
public class PaperJamException          : TwainException { }
public class NoPaperException           : TwainException { }
```

## Design choices worth flagging

These are deliberate decisions in the code, not aspirational features. Most of them I haven't proven against production hardware; I'm describing what the code does and why.

- **Public API is enum-typed.** No localized strings cross the boundary. Capability lookup uses TWAIN cap IDs (numeric), so locale-dependent comparisons can't break in non-en-US locales.
- **Out-of-process by default for x64.** Driver crashes kill the host, not the consumer.
- **Single STA thread per scan.** TWAIN drivers expect single-threaded apartment hosting; running the DSM/DS calls on a dedicated STA thread avoids COM-marshaling weirdness and the "Server Busy" dialog that synchronous COM-on-UI triggers.
- **State machine reversal on every exit path.** The TWAIN state machine is walked back through `CloseDS` / `CloseDSM` whether the scan completed, was cancelled, or threw — so subsequent scans don't inherit dirty driver state.
- **Hidden window owns the driver, not the consumer's HWND.** The host parents the driver's UI to its own hidden window. After the driver pops its UI, the host raises both that hidden window and the consumer's `OwnerHwnd`, which is what `ScanRequest.OwnerHwnd` is for.
- **`AggregateException` is unwrapped at the IPC boundary.** Consumers see clean `TwainException`s, not `AggregateException` wrapping `AggregateException` wrapping the actual cause.

The "Citrix-friendly Z-order" code in [`ForegroundHelper`](src/SimpleTwain.Host.x86/ForegroundHelper.cs) is written but I haven't tested it inside a real Citrix session. It does the standard `AttachThreadInput` dance plus walks Citrix-named helper processes; it should work, but treat it as untested until someone does.

## License

MIT. See [LICENSE](LICENSE).

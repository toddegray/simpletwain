# SimpleTwain

A modern, MIT-licensed C# wrapper around TWAIN — a free replacement for PixTools, Kofax VRS, and the long tail of dead commercial scanning libraries.

One NuGet, one API, async/await native, x64-friendly. From `dotnet add package` to a working scan in under 30 minutes.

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

That's the whole API. Eleven public types. The full surface is in [`src/SimpleTwain/PublicApi.cs`](src/SimpleTwain/PublicApi.cs).

---

## Why this exists

If you're maintaining a .NET app that calls a commercial TWAIN library, you're probably hitting one of these:

- **PixTools / Kofax VRS** is unmaintained, x86-only, and license-locked.
- **Atalasoft** got bought, then discontinued.
- **Dynamic .NET TWAIN** is fine but not free.
- The **TWAIN Working Group's reference C++ DSM** is hard to use from .NET and has its own bugs.

SimpleTwain is intentionally narrow. It does the 80% that real apps need: enumerate scanners, scan pages, get bytes back. It deliberately doesn't do image cleanup, OCR, barcode reading, or patch-code detection — those are different libraries.

## Status

**v0.1 — working software, frozen public API.** End-to-end scanning verified against the TWAIN Working Group's Sample DS:

```
Found 1 scanner(s):
  - TWAIN2 FreeImage Software Scanner [TWAIN Working Group, driver 2.1, default]
Scanning 1 page(s) (Color, 200 DPI, duplex)...
Scanned 1 page(s) in 4.89s.
  -> ./scans/page_001F.bmp (1700x2200 @ 200 DPI, 11220054 bytes)
```

The image-rendering pipeline is exercised by 38 unit tests including 8 end-to-end tests that drive a real spawned 32-bit host process from x64 .NET 8.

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
    OwnerHwnd = Handle,                          // for Z-order under Citrix
});

foreach (var page in result.Pages)
    await File.WriteAllBytesAsync(
        $"page_{page.PageNumber:D3}{(page.IsBackSide ? "B" : "F")}.bmp",
        page.ImageData.ToArray());
```

For very large jobs, stream pages instead of buffering them all:

```csharp
await foreach (var page in session.ScanStreamAsync(request, ct))
{
    await SaveToDisk(page);
}
```

## Architecture

```
┌──────────────────────────────────────────┐
│ Consumer App (AnyCPU or x64)             │
│   SimpleTwain.dll  (one NuGet)           │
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
        │     │  (bypasses the system DSM,     │
        │     │  whose enumeration is broken   │
        │     │  on many machines)             │
        │     └─ registers DAT_ENTRYPOINT      │
        │         │                            │
        │         ▼                            │
        │   vendor TWAIN Data Source           │
        └──────────────────────────────────────┘
```

### Why an out-of-process 32-bit host

1. **Many vendor TWAIN drivers ship x86-only DLLs** that cannot be loaded into an x64 process. SimpleTwain's `OutOfProcessX86` mode hides the bitness mismatch from the consumer.
2. **TWAIN drivers are unstable.** A driver crash kills the host process, not your app. The library raises `TwainHostException` and the consumer can retry.
3. **Qt-based DSes** (e.g. the TWAIN Working Group's Sample DS) misbehave in non-Qt x64 hosts because their WndProc state assumes Qt's message filter is installed. The 32-bit Qt 4 build is unaffected, so the x86 host route is the safe default.

By default `TwainHostMode.Auto`:

- **x64 consumer** → spawns the 32-bit host. This is the new default and the path validated against real hardware.
- **x86 consumer** → in-process (no IPC overhead).
- **synthetic mode** → in-process regardless.

`TwainHostMode.InProcess` is still available as an explicit opt-in for x64 consumers who know their target driver is well-behaved.

### Why a managed DSM bypass

The system DSM (`twaindsm.dll` on x64, `twain_32.dll` on x86) is supposed to enumerate TWAIN data sources and forward calls to them. It's also notoriously unreliable. On the test machine, the 64-bit DSM successfully *loaded* the Sample DS but failed `MSG_GETFIRST` because of an internal `DS_Entry is null` bug in its enumeration path — making the scanner invisible to every TWAIN consumer on the machine.

[`ManagedTwainDsm`](src/SimpleTwain.Native/ManagedTwainDsm.cs) is a managed reimplementation of the DSM that:

1. Walks `%WINDIR%\twain_64\<vendor>\*.ds` (or twain_32 for the 32-bit host).
2. Pre-loads each `.ds` with `LoadLibraryEx(LOAD_WITH_ALTERED_SEARCH_PATH)` so the DS's vendor dependencies (Qt, FreeImage, custom DLLs) resolve.
3. Calls `DS_Entry` directly for both enumeration and operation.
4. Registers `DAT_ENTRYPOINT` callbacks at OpenDS time per the TWAIN 2.x spec.
5. Marshals destination identities into the data parameter for OPENDS / CLOSEDS.

It's a drop-in replacement for the system DSM (same `ITwainDsm` interface) and works on every machine I've tested — including the broken-DSM one.

## Synthetic mode

SimpleTwain ships a synthetic scanner so you can integrate without hardware. Set `TwainSessionOptions.UseSyntheticScanner = true` and the session emits real BMP bytes (with a hand-rolled 24-bit BMP encoder) through the full production pipeline — host process spawn, named-pipe IPC, memory-mapped file image transfer, `ScannedPage` delivery. The bytes are valid Windows bitmaps with a per-page colored header, gradient body, checkerboard footer, and a "P*N*" page-number label. They open in Paint, IrfanView, GDI+, anything.

```csharp
await using var session = await TwainSession.CreateAsync(new TwainSessionOptions
{
    ApplicationName = "My App (Test)",
    UseSyntheticScanner = true,
});
// scan exactly like normal — no driver required
```

The samples auto-fall-back to synthetic mode when no TWAIN drivers are installed, so `dotnet run --project samples/ConsoleSample` always produces output.

## Project layout

| Folder | Contents |
|---|---|
| [`src/SimpleTwain/`](src/SimpleTwain) | Public AnyCPU library, multi-targets `net48;net6.0-windows;net8.0-windows`. |
| [`src/SimpleTwain.Native/`](src/SimpleTwain.Native) | P/Invoke types, the managed DSM, the engine, the BMP writer. |
| [`src/SimpleTwain.Host.x86/`](src/SimpleTwain.Host.x86) | The 32-bit host exe. Embedded as a resource into `SimpleTwain.dll` at build time. |
| [`samples/ConsoleSample/`](samples/ConsoleSample) | Smallest scan-to-disk app. Pass `--test` for synthetic mode, `--diag` for DSM diagnostics. |
| [`samples/WinFormsSample/`](samples/WinFormsSample) | Refresh + scan + preview, WinForms. |
| [`samples/WpfSample/`](samples/WpfSample) | Same, in WPF. |
| [`tests/SimpleTwain.Tests/`](tests/SimpleTwain.Tests) | xUnit tests including 8 end-to-end tests against the synthetic backend. |
| [`docs/`](docs) | Architecture, troubleshooting, Citrix notes. |

## Building from source

Requires .NET 8 SDK.

```powershell
dotnet build SimpleTwain.sln
dotnet test tests/SimpleTwain.Tests/SimpleTwain.Tests.csproj
```

The build target `EmbedHostExecutable` in [`src/SimpleTwain/SimpleTwain.csproj`](src/SimpleTwain/SimpleTwain.csproj) compiles the x86 host first and embeds its output into `SimpleTwain.dll` so we ship one NuGet, not two.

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

## Edge cases handled

These are real defects from production scanning apps that SimpleTwain explicitly addresses. Each maps to a design decision in the code, not a footnote in the docs.

- **Window Z-order under Citrix**: TWAIN UI brought to front via `SetForegroundWindow` + `BringWindowToTop`, with a process-tree walk to find Citrix helper processes.
- **Duplex page numbering**: every `ScannedPage` carries `PageNumber` (1-based sheet ordinal) and `IsBackSide`.
- **Locale-dependent string comparisons**: enum-typed public API; capability lookup uses TWAIN cap IDs (numeric), not localized strings.
- **Driver unload/reload**: state machine reverses cleanly on every exit path including exceptions; callback pointers nulled on every `DSOpen → DSClose` transition.
- **"Server Busy" COM dialogs**: every TWAIN call runs on a dedicated STA thread; consumer's calling thread is never blocked on a synchronous COM call.
- **Aggregate exceptions**: bridge unwraps `AggregateException` before throwing across the IPC boundary; consumers see clean `TwainException` with a useful `InnerException`.
- **"User context not valid"**: `TwainSession.CreateAsync` is the only entry point; all other methods throw `InvalidOperationException` if called before `CreateAsync` completes.
- **Initial config under Citrix**: `ShowConfigurationDialogAsync` uses the DSM's built-in `MSG_USERSELECT` so it works without per-user `.ini` files.
- **Parent HWND leakage**: SimpleTwain deliberately does not set the parent window handle on the TWAIN driver itself; the host's hidden window owns the driver and the host raises both windows after the driver opens its UI.

See [`docs/architecture.md`](docs/architecture.md) for more.

## What this is not

- **Not VRS.** No deskew, despeckle, blank-page detection, or any image cleanup.
- **Not OCR.** Not barcode reading. Not patch-code detection.
- **Not WIA.** (Possibly a sister library later.)
- **Not Linux/macOS.** Windows only.
- **Not ICAP.** Reserved room for it but haven't built it.

If you need any of the above, you need a different library. SimpleTwain solves the "scan a document, hand me bytes" problem and stops there.

## License

MIT. See [LICENSE](LICENSE).

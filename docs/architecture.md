# Architecture

This is the longer version of the README's "30 seconds" picture, plus the implementation status of each layer.

## Process model

```
Consumer App (AnyCPU or x64)
  SimpleTwain.dll (AnyCPU)
        v
  TwainSession ---- IBridge -------+
                                   |
  In-process (x86 only)            |  Out-of-process (default for x64)
        |                          |
        v                          v
  TwainEngine             SimpleTwain.Host.x86.exe (32-bit, embedded)
                            |
                            +-- TwainEngine
                            +-- IPC server (named pipes + MMFs)
                            +-- STA message pump
        |
        +-- DSM (TWAIN_32.DLL or twaindsm.dll)
              |
              +-- vendor Data Source (DS)
```

### Why out-of-process at all

1. **x86-only drivers.** Many vendor TWAIN drivers ship 32-bit DLLs that cannot be loaded into an x64 process. `OutOfProcessX86` mode keeps the consumer's bitness independent.
2. **Crash isolation.** TWAIN drivers are notoriously unstable. A driver crash kills the host, not the consumer. The bridge detects exit/heartbeat loss and surfaces `TwainHostException` so the consumer can retry.
3. **State reset.** Drivers leak. Restarting the host between scans (a future option) gives a hard reset.

This is the same pattern Cerner's `Cerner.BrowserTools.ModuleHost.x86` used.

## IPC protocol

- **Control channel:** Named pipe, length-prefixed JSON. See [`Messages.cs`](../src/SimpleTwain.Native/Ipc/Messages.cs) for the envelope and payload types. Currently JSON; reserved to switch to MemoryPack later. None of the wire types are public.
- **Data channel:** A memory-mapped file per page. The pipe message announces `{ pageNumber, mmfName, length }`; the consumer maps, copies into a pooled byte array, signals release with `PageAck`. This avoids 100 MB blobs through a synchronous pipe.
- **Heartbeat:** Bridge pings host every 2 s. Three missed pings (~8 s) means the host is dead.
- **Cancellation:** `CancellationToken.Register` sends an out-of-band `Cancel` envelope. The host translates to TWAIN's `MSG_RESET`/`DAT_PENDINGXFERS`.

## State machine

`TwainEngine` tracks the seven canonical TWAIN states:

| # | Name | Meaning |
|---|---|---|
| 1 | `PreSession` | DSM not open. |
| 2 | `SourceManagerLoaded` | Transient — only seen during open. |
| 3 | `SourceManagerOpen` | DSM open, no DS selected. |
| 4 | `SourceOpen` | DS open. |
| 5 | `SourceEnabled` | DS enabled, scanner UI may be up. |
| 6 | `TransferReady` | Ready to transfer the next image. |
| 7 | `Transferring` | An image is in flight. |

Every exit path — including exceptions and cancellation — reverses the state machine cleanly. Callback pointers are nulled at every `DSOpen → DSClose` transition, the lesson from `EDM-1978`.

## Implementation status (v0.1)

| Layer | Status | Notes |
|---|---|---|
| Public API | **done** | 11 types, frozen. See `src/SimpleTwain/PublicApi.cs`. |
| `SimpleTwain.Native` P/Invoke | **done** | `DSM_Entry` for 32/64-bit DSM, all major TWAIN structs, GlobalMem helpers. |
| `ManagedTwainDsm` | **done** | Replacement for the unreliable system DSM. Walks `twain_64\` (or twain_32), pre-loads each `.ds` with `LOAD_WITH_ALTERED_SEARCH_PATH`, calls `DS_Entry` directly, registers `DAT_ENTRYPOINT` per TWAIN 2.x. |
| Host extractor | **done** | Versioned per-user dir, atomic write, idempotent, cross-process mutex. |
| Out-of-process bridge | **done** | Pipes + MMFs, heartbeat, cancellation, partial-results-on-cancel, write-lock for concurrent send-paths. |
| In-process bridge | **done** | Wraps `TwainEngine` directly. Defaults to off for x64 (Auto picks OutOfProcessX86). |
| `TwainEngine` DSM open/close | **done** | Idempotent, robust to repeat calls. |
| `TwainEngine` enumerate scanners | **done** | Via `ManagedTwainDsm`. |
| `TwainEngine` capability set | **done** | `TrySetCap` covers `OneValue` containers (the 95% case). |
| `TwainEngine` config dialog | **done** | Uses `MSG_USERSELECT` so it works without per-user `.ini`. |
| **Synthetic scanner E2E** | **done** | Hand-rolled 24-bit BMP encoder, page generator honors color mode + duplex + resolution + size. Drives the full production pipeline. 8 unit tests verify. |
| **Real-DS file-xfer loop** | **done** | `NativeFileXferLoop` polls `DAT_PENDINGXFERS/MSG_GET`, transfers via `DAT_IMAGEFILEXFER/MSG_GET`, reads the resulting file. Validated end-to-end against the TWAIN Working Group Sample DS — produces a real 1700×2200 24-bit BMP. |
| Image encoding (PNG/JPEG/TIFF) | **bmp-only** | Driver chooses format on file xfer; we accept whatever the driver wrote. Synthetic emits BMP. PNG/JPEG/TIFF requested via `ScanRequest.PreferredFormat` falls back to BMP if the DS doesn't support the format. |
| Citrix foregrounding | **done** | `ForegroundHelper.RaiseToFront` does the AttachThreadInput dance plus walks Citrix helper processes. Needs in-Citrix smoke test to validate. |

## Why `TaskCompletionSource<bool>` instead of the non-generic TCS

The non-generic `TaskCompletionSource` landed in .NET 5. We multi-target back to `net48`. The generic-with-`bool` form costs nothing at runtime and works on every TFM.

## Why `Channel<T>` for streaming pages

`IAsyncEnumerable` is the public contract; internally a bounded `Channel<ScannedPage>` (capacity 8) provides backpressure so a slow consumer doesn't pile up 100 MB pages in memory. The host fills the channel; `ScanStreamAsync` drains it.

## What deliberately isn't here

- A capability `Get` API. We never need to read caps as part of the public surface — consumers describe what they want via `ScanRequest` and let the engine apply.
- An event-based progress API. We use `IProgress<ScanProgress>` instead because it composes with cancellation and `Task<T>` cleanly.
- `ICAP_AUTOMATICDESKEW`, blank-page detection, and friends. Out of scope; that's VRS territory.

## Future-proofing

- The IPC protocol carries a `ProtocolVersion` field so we can roll a v2 wire format without breaking old clients.
- The bridge interface (`IBridge`) is internal but the public surface doesn't expose how scanning happens, so future bridges (a managed-only DSM, a remote scanner over TCP, a WebTwain backend) drop in without touching `TwainSession`.
- Image data is `ReadOnlyMemory<byte>` everywhere — easy to swap for a stream-based contract later if a real customer needs it.

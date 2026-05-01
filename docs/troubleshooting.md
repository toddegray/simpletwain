# Troubleshooting

## "Host did not accept pipe connection"

Symptoms: `TwainHostException` from `TwainSession.CreateAsync` after the configured timeout (default 10 s).

Likely causes:

1. **AV is quarantining the host exe.** Check `%LOCALAPPDATA%\SimpleTwain\host\<version>\` — the exe should be present after the first `CreateAsync`. If it's gone or has `.AV-quarantined` next to it, whitelist that directory.
2. **Anti-DLL injection software blocked the host process.** Some EDR products block TWAIN_32.DLL load. Check the host's log file in `%LOCALAPPDATA%\SimpleTwain\logs\host-*.log` — if the log was created but the process exited immediately, an EDR is the most likely culprit.
3. **The host crashed during startup.** Check the same log file. If you see a TWAIN-related stack and `OpenDSM failed`, the DSM is probably absent or wrong-bitness.

## "OpenDSM failed (TWRC=Failure)"

The 32-bit `TWAIN_32.DLL` is shipped with Windows in `C:\Windows\SysWOW64\twain_32.dll`. If it's missing, you have a deeper Windows problem.

The 64-bit `twaindsm.dll` is *not* shipped with Windows on every SKU. SimpleTwain works around this by always running TWAIN in the 32-bit host, but if you've forced `TwainHostMode.InProcess` from a 32-bit consumer and still see this, your `SysWOW64` is corrupt.

## "Scan returns zero pages"

Most common: **paper isn't actually loaded**, or **the feeder sensor is dirty** and reports the feeder empty. If `ScanRequest.PaperSource = Feeder` and the scanner thinks the feeder is empty, most drivers complete the scan without scanning anything rather than throwing.

If the page count is consistently zero across multiple drivers, the v0.1 transfer loop scaffold is showing through — see [docs/architecture.md](architecture.md). v0.2 fills in the actual transfer.

## "TWAIN UI shows behind my app, especially on Citrix"

This is exactly what the `ForegroundHelper.RaiseToFront` machinery and `ScanRequest.OwnerHwnd` are for. Make sure you're passing `OwnerHwnd`:

```csharp
await session.ScanAsync(new ScanRequest { ..., OwnerHwnd = this.Handle });
```

If you're still seeing it on Citrix, check [docs/citrix.md](citrix.md) for the helper-process exclusions.

## "I get `AggregateException` from `ScanAsync`"

You shouldn't. The bridge unwraps and re-throws clean exceptions. If you do, file a bug — it's a regression of the `DOCIMAGING-9191` fix.

## "Locale-dependent string comparisons fail"

You shouldn't see any. The public API is enum-typed; locale-string comparisons are an internal detail. If a vendor driver returns a string capability we have to interpret, we use `StringComparison.OrdinalIgnoreCase` against a synonym table (`color`/`colour`, `gray`/`grey`).

## "Cancellation half-works"

`CancellationToken` plus `TwainSession`:

- `CreateAsync(ct)`: cancels session creation cleanly.
- `ListScannersAsync(ct)`: cancels enumeration cleanly.
- `ScanAsync(req, progress, ct)`: if at least one page was captured before cancellation, returns the partial result without throwing. If zero pages, throws `ScanCancelledException`.
- `ScanStreamAsync(req, ct)`: stops yielding pages and completes the enumerator.

If you see `OperationCanceledException` escape `ScanAsync`, the partial-result branch fired but the inner state was wrong — file a bug with the host's log.

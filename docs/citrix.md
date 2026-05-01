# Citrix

Citrix-aware scanning is the killer feature for healthcare buyers. This page documents what we do, what we don't, and how to test it.

## What works out of the box

1. **Window foregrounding.** The TWAIN UI shows on top of the consumer's window after the driver opens it. The mechanism is `ForegroundHelper.RaiseToFront` in the host:

   - `AttachThreadInput` from the host's STA thread to the foreground thread and the target's thread.
   - `BringWindowToTop` + `SetForegroundWindow` on the consumer's `OwnerHwnd`.
   - Walk processes named like `Receiver*`, `WfShell*`, `ModuleHost*` and `BringWindowToTop` their main windows too. This is the `EDM-1978` workaround for the Citrix helper that re-orders windows after the host raises ours.

2. **Initial-config dialog.** SimpleTwain doesn't depend on per-user `.ini` files. `ShowConfigurationDialogAsync` always works — it goes through the DSM's built-in `MSG_USERSELECT`. This is the `DOCIMAGING-5850` fix.

3. **Parent HWND isolation.** SimpleTwain deliberately does *not* set the parent window handle on the TWAIN driver itself. Instead, the host's hidden message-pump window owns the driver, and the host raises that window plus the consumer's `OwnerHwnd` after the driver opens its UI. This avoids `DOCIMAGING-6049` — the PixTools parent-window tag that dropped PowerChart behind other windows.

## What needs your help

- Pass `OwnerHwnd` in every `ScanRequest`. Without it the host can't foreground anything.
- Make sure the consumer's window is actually visible (not minimized to system tray) when the scan starts. Foregrounding a hidden window does nothing useful.

## What we don't do

- We don't do anything about Citrix's session-isolation around USB redirection. If the scanner isn't redirected into the session, no software trick lets the session see it.
- We don't second-guess the user's PolicySetting on `SetForegroundWindow` — if the user has explicitly disabled foreground stealing, we respect that.

## How to test

1. Provision a CitrixCloud trial environment.
2. Publish the WinForms or WPF sample as a seamless app.
3. Plug a USB scanner into the client; redirect it into the session.
4. From inside the session, run the sample and click Scan.
5. The TWAIN UI should appear on top of the seamless window without flashing the taskbar.

If the TWAIN UI flashes in the taskbar and stays there, file a bug with:

- Citrix Receiver / Workspace App version,
- Citrix VDA version,
- the host's `%LOCALAPPDATA%\SimpleTwain\logs\host-*.log` from inside the session,
- whether the `Receiver`/`WfShell`/`ModuleHost` processes are running on the client side.

The combination is sometimes load-bearing — Workspace App 2402 with VDA 2203 LTSR behaves differently from 2402+2402.

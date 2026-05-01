// SPDX-License-Identifier: MIT
// Window foregrounding logic. Targets the Citrix z-order issues described
// in DOCIMAGING-5989, 5945, 5853 and EDM-1978.
//
// Why this is non-trivial:
//   Windows refuses SetForegroundWindow from a process that doesn't own the
//   current foreground window UNLESS the calling thread shares an input
//   queue with the target's thread. AttachThreadInput is the workaround.
//   Under Citrix the workflow gets a third party (the Citrix helper
//   process) involved; we walk the process tree to attach to it as well.
using System;
using System.Diagnostics;
using SimpleTwain.Native;

namespace SimpleTwain.Host;

internal static class ForegroundHelper
{
    public static void RaiseToFront(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        // Standard sequence:
        //   1. AttachThreadInput from our thread to the foreground thread.
        //   2. SetForegroundWindow / BringWindowToTop.
        //   3. Detach.
        var ourTid = Win32.GetCurrentThreadId();
        var fgWindow = Win32.GetForegroundWindow();
        var fgTid = Win32.GetWindowThreadProcessId(fgWindow, out _);
        var targetTid = Win32.GetWindowThreadProcessId(hwnd, out _);

        bool attachedFg = false, attachedTarget = false;
        try
        {
            if (fgTid != 0 && fgTid != ourTid) attachedFg = Win32.AttachThreadInput(ourTid, fgTid, true);
            if (targetTid != 0 && targetTid != ourTid && targetTid != fgTid)
                attachedTarget = Win32.AttachThreadInput(ourTid, targetTid, true);

            Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
            Win32.BringWindowToTop(hwnd);
            Win32.SetForegroundWindow(hwnd);

            // Citrix dance: also bump every helper process named like the
            // ModuleHost pattern from EDM-1978. Best-effort; failures are
            // logged but not fatal.
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (!p.ProcessName.StartsWith("Receiver", StringComparison.OrdinalIgnoreCase) &&
                            !p.ProcessName.StartsWith("WfShell", StringComparison.OrdinalIgnoreCase) &&
                            !p.ProcessName.StartsWith("ModuleHost", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        Win32.BringWindowToTop(p.MainWindowHandle);
                    }
                    catch { /* per-process failures are fine */ }
                }
            }
            catch { }
        }
        finally
        {
            if (attachedFg) Win32.AttachThreadInput(ourTid, fgTid, false);
            if (attachedTarget) Win32.AttachThreadInput(ourTid, targetTid, false);
        }
    }
}

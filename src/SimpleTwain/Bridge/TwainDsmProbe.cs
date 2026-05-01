// SPDX-License-Identifier: MIT
// Cheap "is the right DSM installed?" probe. Used by Auto-mode selection
// and by the InProcess bridge to fail fast with a clear error when the
// DSM is missing.
using System;
using System.IO;

namespace SimpleTwain.Bridge;

internal static class TwainDsmProbe
{
    /// <summary>Is twaindsm.dll (the 64-bit DSM) present in System32?</summary>
    public static bool Has64BitDsm()
    {
        // System32 is the 64-bit binary dir on x64 Windows. The DSM exists
        // there if either Windows shipped it (some SKUs) or the driver
        // vendor installed it.
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "twaindsm.dll");
        if (File.Exists(path)) return true;
        // Some installers drop it next to the application instead.
        var local = Path.Combine(AppContext.BaseDirectory, "twaindsm.dll");
        if (File.Exists(local)) return true;
        return false;
    }

    /// <summary>Is twain_32.dll (the 32-bit DSM) present in SysWOW64
    /// (or System32 on x86 Windows)?</summary>
    public static bool Has32BitDsm()
    {
        // SysWOW64 is the 32-bit binary dir on x64 Windows. On x86
        // Windows the 32-bit binaries live in System32.
        var sysWow64 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SysWOW64", "twain_32.dll");
        if (File.Exists(sysWow64)) return true;
        var system32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "twain_32.dll");
        if (File.Exists(system32)) return true;
        return false;
    }
}

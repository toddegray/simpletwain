// SPDX-License-Identifier: MIT
// P/Invoke shims for the TWAIN Data Source Manager. The 32-bit DSM is
// twain_32.dll (Windows-shipped); the 64-bit DSM is twaindsm.dll which is
// not always present, hence our out-of-process x86 host strategy.
using System;
using System.Runtime.InteropServices;

namespace SimpleTwain.Native;

/// <summary>Abstraction over DSM_Entry so we can mock the DSM in tests.</summary>
public interface ITwainDsm
{
    TwRC DsmEntry(
        ref TW_IDENTITY origin,
        IntPtr destination,
        DG dg,
        DAT dat,
        MSG msg,
        IntPtr data);

    TwRC DsmEntry(
        ref TW_IDENTITY origin,
        ref TW_IDENTITY destination,
        DG dg,
        DAT dat,
        MSG msg,
        IntPtr data);
}

/// <summary>The real DSM, picked at runtime based on bitness.</summary>
public sealed class NativeTwainDsm : ITwainDsm
{
    static NativeTwainDsm()
    {
        // Make every TWAIN DS subdirectory loadable. Has to run before any
        // DSM call -- the DSM's LoadLibrary of the DSes happens during
        // MSG_OPENDSM, and if the DS's vendor DLLs (Qt, FreeImage, ...)
        // can't be found, the DS is silently skipped during enumeration.
        try { TwainDsSearchPath.Initialize(); } catch { /* best-effort */ }
    }

    // 32-bit DSM that ships in System32 on every Windows install.
    private const string Dsm32 = "twain_32.dll";

    // Optional 64-bit DSM (Windows ships twaindsm.dll on some SKUs; otherwise
    // it must be installed alongside our app).
    private const string Dsm64 = "twaindsm.dll";

    [DllImport(Dsm32, EntryPoint = "DSM_Entry", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private static extern TwRC DsmEntry32App(ref TW_IDENTITY origin, IntPtr dest, DG dg, DAT dat, MSG msg, IntPtr data);

    [DllImport(Dsm32, EntryPoint = "DSM_Entry", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private static extern TwRC DsmEntry32Ds(ref TW_IDENTITY origin, ref TW_IDENTITY dest, DG dg, DAT dat, MSG msg, IntPtr data);

    [DllImport(Dsm64, EntryPoint = "DSM_Entry", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern TwRC DsmEntry64App(ref TW_IDENTITY origin, IntPtr dest, DG dg, DAT dat, MSG msg, IntPtr data);

    [DllImport(Dsm64, EntryPoint = "DSM_Entry", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern TwRC DsmEntry64Ds(ref TW_IDENTITY origin, ref TW_IDENTITY dest, DG dg, DAT dat, MSG msg, IntPtr data);

    private static readonly bool Use64 = IntPtr.Size == 8;

    public TwRC DsmEntry(ref TW_IDENTITY origin, IntPtr dest, DG dg, DAT dat, MSG msg, IntPtr data) =>
        Use64 ? DsmEntry64App(ref origin, dest, dg, dat, msg, data)
              : DsmEntry32App(ref origin, dest, dg, dat, msg, data);

    public TwRC DsmEntry(ref TW_IDENTITY origin, ref TW_IDENTITY dest, DG dg, DAT dat, MSG msg, IntPtr data) =>
        Use64 ? DsmEntry64Ds(ref origin, ref dest, dg, dat, msg, data)
              : DsmEntry32Ds(ref origin, ref dest, dg, dat, msg, data);
}

/// <summary>Pre-loads every installed TWAIN data source so the DSM can
/// find them.
///
/// The pain: TWAIN 2.x stores DSes in C:\Windows\twain_64\&lt;vendor&gt;\&lt;name&gt;.ds
/// (or twain_32 for 32-bit). Most DSes ship their dependencies (Qt,
/// FreeImage, vendor DLLs) alongside the .ds file. The TWAIN Working Group
/// DSM calls plain <c>LoadLibrary</c> on the .ds, which uses the standard
/// DLL search path -- not including the .ds's own directory. The deps fail
/// to resolve, the DLL load fails with ERROR_MOD_NOT_FOUND (126), and the
/// DSM silently skips that DS during enumeration (later log line:
/// "DS_Entry is null"). Net effect: the scanner is invisible to every
/// TWAIN consumer on the machine.
///
/// The fix: we pre-load each .ds with <c>LoadLibraryEx</c> +
/// <c>LOAD_WITH_ALTERED_SEARCH_PATH</c>, which DOES include the .ds's own
/// directory. The DLL gets loaded with deps resolved and stays loaded.
/// When the DSM later does its plain LoadLibrary on the same path, Windows
/// returns the already-loaded module handle without redoing the dep
/// resolution -- so GetProcAddress("DS_Entry") succeeds and the DS shows
/// up in MSG_GETFIRST/MSG_GETNEXT.</summary>
public static class TwainDsSearchPath
{
    private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryExW(string lpFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr AddDllDirectory(string lpPathName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint dirFlags);

    private static bool _initialized;
    private static readonly System.Collections.Generic.List<IntPtr> _loadedDsHandles = new();

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var twainDirName = IntPtr.Size == 8 ? "twain_64" : "twain_32";
        var twainDir = System.IO.Path.Combine(winDir, twainDirName);
        if (!System.IO.Directory.Exists(twainDir)) return;

        // Belt-and-braces: try every DLL search-path expansion API
        // available. AddDllDirectory affects loaders that respect the
        // user-dirs flag (and is set as a default search location below).
        // SetDllDirectory adds to the legacy LoadLibrary search list.
        // PATH prepend covers everything else.
        var pathExtra = new System.Text.StringBuilder();
        foreach (var sub in System.IO.Directory.GetDirectories(twainDir))
        {
            try { AddDllDirectory(sub); } catch { }
            if (pathExtra.Length > 0) pathExtra.Append(';');
            pathExtra.Append(sub);
        }
        if (pathExtra.Length > 0)
        {
            // SetDllDirectory adds ONE directory; pick the first .ds vendor
            // dir. For multi-vendor systems this is imperfect, but most
            // machines have one vendor.
            var firstSub = System.IO.Directory.GetDirectories(twainDir);
            if (firstSub.Length > 0) try { SetDllDirectoryW(firstSub[0]); } catch { }

            var existing = Environment.GetEnvironmentVariable("PATH") ?? "";
            Environment.SetEnvironmentVariable("PATH", pathExtra + ";" + existing);
        }

        foreach (var dsPath in System.IO.Directory.GetFiles(twainDir, "*.ds", System.IO.SearchOption.AllDirectories))
        {
            try
            {
                var h = LoadLibraryExW(dsPath, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
                if (h != IntPtr.Zero)
                {
                    // Hold the handle so Windows doesn't unload the
                    // module -- we want it to stay resident through every
                    // subsequent DSM call. Never freed; the OS reclaims at
                    // process exit.
                    _loadedDsHandles.Add(h);
                    if (Environment.GetEnvironmentVariable("SIMPLETWAIN_DEBUG") == "1")
                        Console.Error.WriteLine($"[SimpleTwain] preloaded DS {dsPath} -> {h}");
                }
                else if (Environment.GetEnvironmentVariable("SIMPLETWAIN_DEBUG") == "1")
                {
                    Console.Error.WriteLine($"[SimpleTwain] FAILED to preload DS {dsPath} err={Marshal.GetLastWin32Error()}");
                }
            }
            catch
            {
                // Best-effort. A DS we can't preload will just be invisible
                // to the DSM, same as if it weren't installed.
            }
        }
    }
}

/// <summary>Win32 helpers used by the host's STA message pump and the
/// foregrounding logic that fixes the Citrix z-order issues described in
/// DOCIMAGING-5989/5945/5853 and EDM-1978.</summary>
public static class Win32
{
    public const int WM_NULL = 0x0000;
    public const int WM_CLOSE = 0x0010;
    public const int WM_QUIT = 0x0012;

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;
}

/// <summary>Win32 GlobalAlloc helpers -- TWAIN exchanges memory through these
/// for legacy reasons.</summary>
public static class GlobalMem
{
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    public static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    public static extern UIntPtr GlobalSize(IntPtr hMem);

    public const uint GHND = 0x0042;
    public const uint GMEM_FIXED = 0x0000;
    public const uint GMEM_MOVEABLE = 0x0002;
    public const uint GMEM_ZEROINIT = 0x0040;
}

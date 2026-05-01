// SPDX-License-Identifier: MIT
// Direct probe of the underlying DSM. Bypasses TwainSession to give a
// raw view of what the DSM is doing. Run with: dotnet run -- --diag
using System;
using System.Runtime.InteropServices;
using SimpleTwain.Native;

internal static class DsmDiag
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr h, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr h, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr h);

    public static void RunAndPrint()
    {
        Console.WriteLine($"Process bitness: {(Environment.Is64BitProcess ? "x64" : "x86")}");
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Console.WriteLine($"twaindsm.dll: {(System.IO.File.Exists(System.IO.Path.Combine(sys, "twaindsm.dll")) ? "present" : "missing")}");
        Console.WriteLine($"twain_32.dll: {(System.IO.File.Exists(System.IO.Path.Combine(win, "SysWOW64", "twain_32.dll")) ? "present" : "missing")}");

        // Probe the .ds files in the standard location and dump what
        // GetProcAddress sees with various flag combinations.
        var twainDir = System.IO.Path.Combine(win, "twain_64");
        if (System.IO.Directory.Exists(twainDir))
        {
            foreach (var dsPath in System.IO.Directory.GetFiles(twainDir, "*.ds", System.IO.SearchOption.AllDirectories))
            {
                Console.WriteLine($"\nDS: {dsPath}");
                ProbeDs(dsPath, "  plain LoadLibrary (flags=0)        ", 0);
                ProbeDs(dsPath, "  LOAD_WITH_ALTERED_SEARCH_PATH (8)  ", 0x8);
                // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | DEFAULT_DIRS | SYSTEM32
                ProbeDs(dsPath, "  LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR   ", 0x100 | 0x1000 | 0x800);
            }
        }
        Console.WriteLine();

        // Try setting CWD to the DS dir -- maybe the DSM uses plain
        // LoadLibrary, in which case CWD is on the search path.
        var savedCwd = Environment.CurrentDirectory;
        try
        {
            var dsDir = System.IO.Path.Combine(win, "twain_64", "sample2");
            if (System.IO.Directory.Exists(dsDir))
            {
                Environment.CurrentDirectory = dsDir;
                Console.WriteLine($"\nCWD set to: {Environment.CurrentDirectory}");
            }
        }
        catch (Exception ex) { Console.WriteLine($"CWD switch failed: {ex.Message}"); }

        var dsm = new NativeTwainDsm();
        var app = new TW_IDENTITY
        {
            Id = 0,
            Version = new TW_VERSION
            {
                MajorNum = 1, MinorNum = 0, Language = 13, Country = 1,
                Info = "SimpleTwain Diag",
            },
            ProtocolMajor = 2,
            ProtocolMinor = 4,
            SupportedGroups = (uint)(DG.Image | DG.Control),
            Manufacturer = "SimpleTwain",
            ProductFamily = "Diagnostics",
            ProductName = "SimpleTwain Diag",
        };

        Console.Write("OpenDSM ... ");
        var hwnd = Marshal.AllocHGlobal(IntPtr.Size);
        Marshal.WriteIntPtr(hwnd, IntPtr.Zero);
        var rc = dsm.DsmEntry(ref app, IntPtr.Zero, DG.Control, DAT.Parent, MSG.OpenDSM, hwnd);
        Console.WriteLine($"rc={rc}");
        if (rc != TwRC.Success)
        {
            Marshal.FreeHGlobal(hwnd);
            return;
        }

        Console.Write("MSG.GetDefault ... ");
        var ds = new TW_IDENTITY();
        rc = dsm.DsmEntry(ref app, ref ds, DG.Control, DAT.Identity, MSG.GetDefault, IntPtr.Zero);
        Console.WriteLine($"rc={rc}");
        if (rc == TwRC.Success)
            Console.WriteLine($"  default: {ds.ProductName} (mfr={ds.Manufacturer}, family={ds.ProductFamily}, id={ds.Id})");

        Console.Write("MSG.GetFirst ... ");
        ds = new TW_IDENTITY();
        rc = dsm.DsmEntry(ref app, ref ds, DG.Control, DAT.Identity, MSG.GetFirst, IntPtr.Zero);
        Console.WriteLine($"rc={rc}");
        var i = 0;
        while (rc == TwRC.Success)
        {
            Console.WriteLine($"  [{i}] {ds.ProductName} (mfr={ds.Manufacturer}, family={ds.ProductFamily})");
            ds = new TW_IDENTITY();
            rc = dsm.DsmEntry(ref app, ref ds, DG.Control, DAT.Identity, MSG.GetNext, IntPtr.Zero);
            i++;
        }
        Console.WriteLine($"GetNext loop ended: rc={rc}, count={i}");

        // Check the DSM's status if the calls failed.
        if (i == 0)
        {
            var status = new TW_STATUS();
            var statusPtr = Marshal.AllocHGlobal(Marshal.SizeOf<TW_STATUS>());
            try
            {
                Marshal.StructureToPtr(status, statusPtr, false);
                var sr = dsm.DsmEntry(ref app, IntPtr.Zero, DG.Control, DAT.Status, MSG.Get, statusPtr);
                if (sr == TwRC.Success)
                {
                    status = Marshal.PtrToStructure<TW_STATUS>(statusPtr);
                    Console.WriteLine($"DSM status: ConditionCode={(TwCC)status.ConditionCode}, Data={status.Data}");
                }
                else
                {
                    Console.WriteLine($"Get DSM status: rc={sr}");
                }
            }
            finally { Marshal.FreeHGlobal(statusPtr); }
        }

        Marshal.WriteIntPtr(hwnd, IntPtr.Zero);
        rc = dsm.DsmEntry(ref app, IntPtr.Zero, DG.Control, DAT.Parent, MSG.CloseDSM, hwnd);
        Marshal.FreeHGlobal(hwnd);
        Console.WriteLine($"CloseDSM: rc={rc}");
    }

    private static void ProbeDs(string path, string label, uint flags)
    {
        var h = LoadLibraryExW(path, IntPtr.Zero, flags);
        if (h == IntPtr.Zero)
        {
            Console.WriteLine($"{label}: load FAILED, err={Marshal.GetLastWin32Error()}");
            return;
        }
        var dsEntry = GetProcAddress(h, "DS_Entry");
        Console.WriteLine($"{label}: handle={h}, DS_Entry={dsEntry}");

        if (label.Contains("LOAD_WITH_ALTERED") && dsEntry != IntPtr.Zero)
        {
            // Try calling DS_Entry directly bypassing the DSM. Per TWAIN
            // spec the DS responds to DG_CONTROL/DAT_IDENTITY/MSG_GET
            // (for self-identification) without needing MSG_OPENDS first.
            var entry = Marshal.GetDelegateForFunctionPointer<DSEntryDelegate>(dsEntry);
            var origin = new TW_IDENTITY
            {
                Id = 0,
                Version = new TW_VERSION { MajorNum = 1, MinorNum = 0, Language = 13, Country = 1, Info = "Probe" },
                ProtocolMajor = 2, ProtocolMinor = 4,
                SupportedGroups = (uint)(DG.Image | DG.Control),
                Manufacturer = "Probe", ProductFamily = "Probe", ProductName = "Probe",
            };
            var idStruct = new TW_IDENTITY();
            var idPtr = Marshal.AllocHGlobal(Marshal.SizeOf<TW_IDENTITY>());
            try
            {
                Marshal.StructureToPtr(idStruct, idPtr, false);
                var rc = entry(ref origin, (uint)DG.Control, (ushort)DAT.Identity, (ushort)MSG.Get, idPtr);
                Console.WriteLine($"    direct DS_Entry MSG_GET: rc={(TwRC)rc}");
                if (rc == 0) // success
                {
                    var got = Marshal.PtrToStructure<TW_IDENTITY>(idPtr);
                    Console.WriteLine($"      Mfr='{got.Manufacturer}' Family='{got.ProductFamily}' Name='{got.ProductName}'");
                }
            }
            finally { Marshal.FreeHGlobal(idPtr); }
        }
        FreeLibrary(h);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private delegate ushort DSEntryDelegate(
        ref TW_IDENTITY origin, uint dg, ushort dat, ushort msg, IntPtr data);
}

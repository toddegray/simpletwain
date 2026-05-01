// SPDX-License-Identifier: MIT
// A managed reimplementation of the TWAIN Data Source Manager.
//
// Why we need this:
//   The TWAIN Working Group's twaindsm.dll on a stock Windows install
//   often fails to enumerate 64-bit data sources -- the DSM's plain
//   LoadLibrary call doesn't find the DS's vendor dependencies (Qt,
//   FreeImage, ...) that ship next to the .ds file, so MSG_GETFIRST
//   returns Failure and consumers see "no scanners installed". Even when
//   the .ds is loaded successfully via LOAD_WITH_ALTERED_SEARCH_PATH and
//   DS_Entry resolves cleanly, the DSM's internal table still has DS_Entry
//   recorded as null. The result: invisible scanners on the user's
//   machine.
//
//   Bypassing the DSM and calling DS_Entry directly works. The DSM is just
//   a thin marshalling layer. This file replaces it.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SimpleTwain.Native;

/// <summary>Drop-in replacement for the system DSM. Walks
/// <c>%WINDIR%\twain_64\</c> (or twain_32 for 32-bit hosts), pre-loads
/// every <c>*.ds</c> file with <c>LOAD_WITH_ALTERED_SEARCH_PATH</c> so
/// vendor dependencies resolve, calls each DS's <c>DS_Entry</c> directly
/// for both enumeration and operation. Uses the same <see cref="ITwainDsm"/>
/// interface as <see cref="NativeTwainDsm"/> so the engine doesn't care
/// which DSM is in use.</summary>
public sealed class ManagedTwainDsm : ITwainDsm
{
    private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryExW(string lpFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private delegate ushort DSEntryDelegate(
        ref TW_IDENTITY origin, uint dg, ushort dat, ushort msg, IntPtr data);

    // Memory callbacks given to the DS via TW_ENTRYPOINT. The DS uses
    // these to allocate/free/lock memory so allocations are compatible
    // with the DSM. TWAIN 2.x DSes typically *require* these to be
    // registered before EnableDS.
    private delegate IntPtr DsmMemAllocate(uint size);
    private delegate void DsmMemFree(IntPtr handle);
    private delegate IntPtr DsmMemLock(IntPtr handle);
    private delegate void DsmMemUnlock(IntPtr handle);

    // Stub DSM_Entry callback the DSes can call back into. We don't fully
    // implement reverse calls -- most DSes don't actually use this -- but
    // having a non-null pointer keeps drivers that probe it from
    // crashing.
    private delegate ushort DsmEntryCallback(
        ref TW_IDENTITY origin, ref TW_IDENTITY dest, uint dg, ushort dat, ushort msg, IntPtr data);

    // Hold delegates as fields so the GC doesn't reclaim them while the
    // DS holds the function pointers. Function pointers obtained via
    // Marshal.GetFunctionPointerForDelegate are only valid while the
    // delegate object is alive.
    private DsmMemAllocate? _memAllocate;
    private DsmMemFree? _memFree;
    private DsmMemLock? _memLock;
    private DsmMemUnlock? _memUnlock;
    private DsmEntryCallback? _dsmEntryBack;

    private sealed class LoadedDs
    {
        public string FilePath = "";
        public IntPtr Handle;
        public DSEntryDelegate Entry = null!;
        public TW_IDENTITY Identity;
        public bool EntryPointRegistered;
    }

    private readonly List<LoadedDs> _dataSources = new();
    private bool _enumerated;

    /// <summary>Whether any TWAIN data sources are visible to this DSM. Use
    /// to decide between this DSM and a system DSM.</summary>
    public int DataSourceCount
    {
        get
        {
            EnsureEnumerated();
            return _dataSources.Count;
        }
    }

    private void EnsureEnumerated()
    {
        if (_enumerated) return;
        _enumerated = true;

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var twainDirName = IntPtr.Size == 8 ? "twain_64" : "twain_32";
        var twainDir = System.IO.Path.Combine(winDir, twainDirName);
        if (!System.IO.Directory.Exists(twainDir)) return;

        // Probe identity for each DS. Skip any DS we can't load or whose
        // DS_Entry is missing or whose MSG_GET fails.
        uint nextId = 1;
        foreach (var dsPath in System.IO.Directory.GetFiles(twainDir, "*.ds", System.IO.SearchOption.AllDirectories))
        {
            var ds = TryLoadAndIdentify(dsPath, nextId);
            if (ds != null)
            {
                _dataSources.Add(ds);
                nextId++;
            }
        }
    }

    private static LoadedDs? TryLoadAndIdentify(string dsPath, uint id)
    {
        var h = LoadLibraryExW(dsPath, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (h == IntPtr.Zero) return null;

        var entryPtr = GetProcAddress(h, "DS_Entry");
        if (entryPtr == IntPtr.Zero) return null;

        var entry = Marshal.GetDelegateForFunctionPointer<DSEntryDelegate>(entryPtr);

        // Probe origin: minimum-viable app identity for asking the DS who
        // it is.
        var origin = new TW_IDENTITY
        {
            Id = 0,
            Version = new TW_VERSION
            {
                MajorNum = 1, MinorNum = 0, Language = 13, Country = 1,
                Info = "SimpleTwain ManagedDSM",
            },
            ProtocolMajor = 2, ProtocolMinor = 4,
            SupportedGroups = (uint)(DG.Image | DG.Control),
            Manufacturer = "SimpleTwain",
            ProductFamily = "ManagedDSM",
            ProductName = "SimpleTwain",
        };

        var idPtr = Marshal.AllocHGlobal(Marshal.SizeOf<TW_IDENTITY>());
        try
        {
            Marshal.StructureToPtr(new TW_IDENTITY(), idPtr, false);
            var rc = entry(ref origin, (uint)DG.Control, (ushort)DAT.Identity, (ushort)MSG.Get, idPtr);
            if (rc != 0) return null; // not Success
            var identity = Marshal.PtrToStructure<TW_IDENTITY>(idPtr);
            // We assign the Id since the DSM normally does. The DS will
            // see this Id when we open it.
            identity.Id = id;
            return new LoadedDs
            {
                FilePath = dsPath,
                Handle = h,
                Entry = entry,
                Identity = identity,
            };
        }
        finally
        {
            Marshal.FreeHGlobal(idPtr);
        }
    }

    // -- ITwainDsm impl ------------------------------------------------------

    public TwRC DsmEntry(ref TW_IDENTITY origin, IntPtr destination, DG dg, DAT dat, MSG msg, IntPtr data) =>
        DsmTargetedDispatch(ref origin, dg, dat, msg, data);

    public TwRC DsmEntry(ref TW_IDENTITY origin, ref TW_IDENTITY destination, DG dg, DAT dat, MSG msg, IntPtr data)
    {
        // DSM-handled enumeration ops fill destination from our DS list.
        if (IsDsmHandled(dg, dat, msg))
        {
            return DsmIdentityDispatch(ref origin, ref destination, msg);
        }

        EnsureEnumerated();
        var ds = FindDs(destination.Id);
        if (ds is null) return TwRC.Failure;

        // For DAT_IDENTITY / MSG_OPENDS and MSG_CLOSEDS, the DS expects
        // its identity in the data parameter. The system DSM normally
        // marshals destination -> data; we have to do the same.
        if (dg == DG.Control && dat == DAT.Identity &&
            (msg == MSG.OpenDS || msg == MSG.CloseDS))
        {
            var destPtr = Marshal.AllocHGlobal(Marshal.SizeOf<TW_IDENTITY>());
            try
            {
                Marshal.StructureToPtr(destination, destPtr, false);
                var rc = (TwRC)ds.Entry(ref origin, (uint)dg, (ushort)dat, (ushort)msg, destPtr);
                // DS may have updated the identity (e.g. supportedGroups).
                destination = Marshal.PtrToStructure<TW_IDENTITY>(destPtr);
                // Keep our cached copy in sync.
                ds.Identity = destination;

                // Right after a successful OpenDS, register our entry-point
                // callbacks. TWAIN 2.x DSes need these before EnableDS or
                // they crash. Best-effort: failures (e.g. on a TWAIN 1.x
                // DS that doesn't understand DAT_ENTRYPOINT) are ignored.
                if (msg == MSG.OpenDS && rc == TwRC.Success && !ds.EntryPointRegistered)
                {
                    TryRegisterEntryPoint(ref origin, ds);
                    ds.EntryPointRegistered = true;
                }
                else if (msg == MSG.CloseDS)
                {
                    ds.EntryPointRegistered = false;
                }
                return rc;
            }
            finally
            {
                Marshal.FreeHGlobal(destPtr);
            }
        }

        // All other DS-targeted calls forward as-is. The DS implicitly
        // knows its own identity; destination is just for routing.
        return (TwRC)ds.Entry(ref origin, (uint)dg, (ushort)dat, (ushort)msg, data);
    }

    private static bool IsDsmHandled(DG dg, DAT dat, MSG msg)
    {
        if (dg != DG.Control) return false;
        if (dat == DAT.Parent) return true; // OPENDSM/CLOSEDSM
        if (dat == DAT.Identity)
            return msg == MSG.GetFirst || msg == MSG.GetNext || msg == MSG.GetDefault;
        return false;
    }

    private TwRC DsmTargetedDispatch(ref TW_IDENTITY origin, DG dg, DAT dat, MSG msg, IntPtr data)
    {
        if (dg != DG.Control) return TwRC.Failure;

        if (dat == DAT.Parent)
        {
            // OpenDSM / CloseDSM are no-ops; we're our own DSM. Both
            // succeed unconditionally.
            EnsureEnumerated();
            return TwRC.Success;
        }

        return TwRC.Failure;
    }

    private int _enumIndex = -1;

    private TwRC DsmIdentityDispatch(ref TW_IDENTITY origin, ref TW_IDENTITY dest, MSG msg)
    {
        EnsureEnumerated();
        if (_dataSources.Count == 0) return TwRC.Failure;

        switch (msg)
        {
            case MSG.GetDefault:
                dest = _dataSources[0].Identity;
                return TwRC.Success;

            case MSG.GetFirst:
                _enumIndex = 0;
                dest = _dataSources[0].Identity;
                return TwRC.Success;

            case MSG.GetNext:
                _enumIndex++;
                if (_enumIndex >= _dataSources.Count) return TwRC.EndOfList;
                dest = _dataSources[_enumIndex].Identity;
                return TwRC.Success;

            default:
                return TwRC.Failure;
        }
    }

    private LoadedDs? FindDs(uint id)
    {
        foreach (var ds in _dataSources)
            if (ds.Identity.Id == id) return ds;
        return null;
    }

    private void TryRegisterEntryPoint(ref TW_IDENTITY origin, LoadedDs ds)
    {
        // Lazily build the callback table on first use, then reuse for
        // every DS this DSM manages.
        if (_memAllocate is null)
        {
            _memAllocate = size => GlobalMem.GlobalAlloc(GlobalMem.GHND, (UIntPtr)size);
            _memFree = h => GlobalMem.GlobalFree(h);
            _memLock = h => GlobalMem.GlobalLock(h);
            _memUnlock = h => { GlobalMem.GlobalUnlock(h); };
            _dsmEntryBack = (ref TW_IDENTITY o, ref TW_IDENTITY d, uint dg, ushort dat, ushort msg, IntPtr data) =>
            {
                // Re-entrant calls from a DS into the DSM. Forward to our
                // own DsmEntry. Most DSes don't actually use this so the
                // path is rarely exercised.
                return (ushort)DsmEntry(ref o, ref d, (DG)dg, (DAT)dat, (MSG)msg, data);
            };
        }

        var ep = new TW_ENTRYPOINT
        {
            Size = (uint)Marshal.SizeOf<TW_ENTRYPOINT>(),
            DSM_Entry = Marshal.GetFunctionPointerForDelegate(_dsmEntryBack!),
            DSM_MemAllocate = Marshal.GetFunctionPointerForDelegate(_memAllocate),
            DSM_MemFree = Marshal.GetFunctionPointerForDelegate(_memFree!),
            DSM_MemLock = Marshal.GetFunctionPointerForDelegate(_memLock!),
            DSM_MemUnlock = Marshal.GetFunctionPointerForDelegate(_memUnlock!),
        };

        var epPtr = Marshal.AllocHGlobal(Marshal.SizeOf<TW_ENTRYPOINT>());
        try
        {
            Marshal.StructureToPtr(ep, epPtr, false);
            ds.Entry(ref origin, (uint)DG.Control, (ushort)DAT.EntryPoint, (ushort)MSG.Set, epPtr);
        }
        catch
        {
            // Some TWAIN 1.x DSes don't understand DAT_ENTRYPOINT. They'll
            // either return Failure or in worst case AV. Silence both --
            // no entry point means the DS is on its own for memory, which
            // is fine for most normal flows.
        }
        finally
        {
            Marshal.FreeHGlobal(epPtr);
        }
    }
}

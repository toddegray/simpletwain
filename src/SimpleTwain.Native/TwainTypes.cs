// SPDX-License-Identifier: MIT
// TWAIN 2.x core type definitions, distilled from the TWAIN Specification.
// Names follow the spec ("TW_IDENTITY", "TW_USERINTERFACE", ...) so cross-
// referencing the spec PDF is straightforward. Only the surface area we
// actually use is defined here -- the full spec is much larger.
using System;
using System.Runtime.InteropServices;

namespace SimpleTwain.Native;

#pragma warning disable CA1051, CA1815, CA1707, IDE1006

/// <summary>TWAIN return codes (TWRC_xxx).</summary>
public enum TwRC : ushort
{
    Success = 0,
    Failure = 1,
    CheckStatus = 2,
    Cancel = 3,
    DSEvent = 4,
    NotDSEvent = 5,
    XferDone = 6,
    EndOfList = 7,
    InfoNotSupported = 8,
    DataNotAvailable = 9,
}

/// <summary>TWAIN condition codes (TWCC_xxx) reported via DG_CONTROL/DAT_STATUS.</summary>
public enum TwCC : ushort
{
    Success = 0,
    Bummer = 1,
    LowMemory = 2,
    NoDS = 3,
    MaxConnections = 4,
    OperationError = 5,
    BadCap = 6,
    BadProtocol = 9,
    BadValue = 10,
    SeqError = 11,
    BadDest = 12,
    CapUnsupported = 13,
    CapBadOperation = 14,
    CapSeqError = 15,
    Denied = 16,
    FileExists = 17,
    FileNotFound = 18,
    NotEmpty = 19,
    PaperJam = 20,
    PaperDoubleFeed = 21,
    FileWriteError = 22,
    CheckDeviceOnline = 23,
    InterLock = 24,
    DamagedCorner = 25,
    FocusError = 26,
    DocTooLight = 27,
    DocTooDark = 28,
    NoMedia = 29,
}

/// <summary>Data Group identifiers (DG_xxx).</summary>
[Flags]
public enum DG : uint
{
    Control = 0x0001,
    Image = 0x0002,
    Audio = 0x0004,
}

/// <summary>Data Argument Types (DAT_xxx) -- only the ones we actually use.</summary>
public enum DAT : ushort
{
    Null = 0x0000,
    Capability = 0x0001,
    Event = 0x0002,
    Identity = 0x0003,
    Parent = 0x0004,
    PendingXfers = 0x0005,
    SetupMemXfer = 0x0006,
    SetupFileXfer = 0x0007,
    Status = 0x0008,
    UserInterface = 0x0009,
    XferGroup = 0x000a,
    Callback = 0x0010,
    Callback2 = 0x0012,
    EntryPoint = 0x0014,
    ImageInfo = 0x0101,
    ImageLayout = 0x0102,
    ImageMemXfer = 0x0103,
    ImageNativeXfer = 0x0104,
    ImageFileXfer = 0x0105,
    CieColor = 0x0106,
    GrayResponse = 0x0107,
    RgbResponse = 0x0108,
    JpegCompression = 0x0109,
    Palette8 = 0x010a,
    ExtImageInfo = 0x010b,
    ImageMemFileXfer = 0x010f,
}

/// <summary>TW_CALLBACK / TW_CALLBACK2 -- application registers a function
/// the DS calls back when something interesting happens (XferReady etc.).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_CALLBACK
{
    public IntPtr CallBack;
    public uint RefCon;
    public ushort Message;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_CALLBACK2
{
    public IntPtr CallBack;
    public IntPtr RefCon;
    public ushort Message;
}

/// <summary>Messages (MSG_xxx) for DSM_Entry.</summary>
public enum MSG : ushort
{
    Null = 0x0000,
    Get = 0x0001,
    GetCurrent = 0x0002,
    GetDefault = 0x0003,
    GetFirst = 0x0004,
    GetNext = 0x0005,
    Set = 0x0006,
    Reset = 0x0007,
    QuerySupport = 0x0008,
    OpenDSM = 0x0301,
    CloseDSM = 0x0302,
    OpenDS = 0x0401,
    CloseDS = 0x0402,
    UserSelect = 0x0403,
    DisableDS = 0x0501,
    EnableDS = 0x0502,
    EnableDSUIOnly = 0x0503,
    ProcessEvent = 0x0601,
    EndXfer = 0x0701,
    StopFeeder = 0x0702,
    Reset1 = 0x0703,

    // Notifications from the DS, received as TW_EVENT.TWMessage during
    // MSG_PROCESSEVENT. Same enum, different namespace by convention.
    XferReady = 0x0101,
    CloseDSReq = 0x0102,
    CloseDSOK = 0x0103,
    DeviceEvent = 0x0104,
}

/// <summary>Capability identifiers (CAP_xxx and ICAP_xxx) -- only ones used.</summary>
public enum CAP : ushort
{
    XferCount = 0x0001,
    Indicators = 0x000b,
    UIControllable = 0x0010,
    DuplexEnabled = 0x1012,
    Duplex = 0x1011,
    FeederEnabled = 0x1002,
    FeederLoaded = 0x1003,
    PaperDetectable = 0x100d,
    AutoFeed = 0x1007,

    ICompression = 0x0100,
    IPixelType = 0x0101,
    IUnits = 0x0102,
    IXferMech = 0x0103,
    IBitDepth = 0x010b,
    IBitOrder = 0x010c,
    IXResolution = 0x1118,
    IYResolution = 0x1119,
    ISupportedSizes = 0x1110,
}

/// <summary>ICAP_PIXELTYPE values (TWPT_xxx).</summary>
public enum TwPixelType : ushort
{
    BW = 0,
    Gray = 1,
    RGB = 2,
    Palette = 3,
    CMY = 4,
    CMYK = 5,
    YUV = 6,
    YUVK = 7,
    CIEXYZ = 8,
}

/// <summary>ICAP_XFERMECH values.</summary>
public enum TwXferMech : ushort
{
    Native = 0,
    File = 1,
    Memory = 2,
    MemFile = 4,
}

/// <summary>ICAP_UNITS values.</summary>
public enum TwUnits : ushort
{
    Inches = 0,
    Centimeters = 1,
    Picas = 2,
    Points = 3,
    Twips = 4,
    Pixels = 5,
    Millimeters = 6,
}

/// <summary>Container types for TW_CAPABILITY (TWON_xxx).</summary>
public enum TwOn : ushort
{
    Array = 3,
    Enum = 4,
    OneValue = 5,
    Range = 6,
    DontCare = 0xffff,
}

/// <summary>Type codes used inside capability containers (TWTY_xxx).</summary>
public enum TwType : ushort
{
    Int8 = 0x0000,
    Int16 = 0x0001,
    Int32 = 0x0002,
    UInt8 = 0x0003,
    UInt16 = 0x0004,
    UInt32 = 0x0005,
    Bool = 0x0006,
    Fix32 = 0x0007,
    Frame = 0x0008,
    Str32 = 0x0009,
    Str64 = 0x000a,
    Str128 = 0x000b,
    Str255 = 0x000c,
    Handle = 0x000f,
}

/// <summary>TW_VERSION (used inside TW_IDENTITY).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2, CharSet = CharSet.Ansi)]
public struct TW_VERSION
{
    public ushort MajorNum;
    public ushort MinorNum;
    public ushort Language;
    public ushort Country;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string Info;
}

/// <summary>TW_IDENTITY: identifies an application or a Data Source.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2, CharSet = CharSet.Ansi)]
public struct TW_IDENTITY
{
    public uint Id;
    public TW_VERSION Version;
    public ushort ProtocolMajor;
    public ushort ProtocolMinor;
    public uint SupportedGroups;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string Manufacturer;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string ProductFamily;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string ProductName;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_USERINTERFACE
{
    public ushort ShowUI;
    public ushort ModalUI;
    public IntPtr hParent;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_EVENT
{
    public IntPtr pEvent;
    public ushort TWMessage;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_PENDINGXFERS
{
    public ushort Count;
    public uint EOJ;
}

[StructLayout(LayoutKind.Sequential, Pack = 2, CharSet = CharSet.Ansi)]
public struct TW_STATUS
{
    public ushort ConditionCode;
    public ushort Data;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_FIX32
{
    public short Whole;
    public ushort Frac;

    // TW_FIX32 is the high 16 bits (signed) + low 16 bits (unsigned) of a
    // single int32 representing value*65536. The "split" form is wire
    // format; the int form is what's mathematically meaningful.
    public double ToDouble() => Whole + Frac / 65536.0;

    public static TW_FIX32 FromDouble(double d)
    {
        var v = (int)Math.Round(d * 65536.0);
        return new TW_FIX32
        {
            Whole = (short)(v >> 16),
            Frac = (ushort)(v & 0xFFFF),
        };
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_FRAME
{
    public TW_FIX32 Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_CAPABILITY
{
    public ushort Cap;        // CAP
    public ushort ConType;    // TwOn
    public IntPtr hContainer; // GlobalAlloc'd
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_ONEVALUE
{
    public ushort ItemType;
    public uint Item;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_IMAGEINFO
{
    public TW_FIX32 XResolution;
    public TW_FIX32 YResolution;
    public int ImageWidth;
    public int ImageLength;
    public short SamplesPerPixel;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public short[] BitsPerSample;
    public short BitsPerPixel;
    public ushort Planar;
    public short PixelType;
    public ushort Compression;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_IMAGEMEMXFER
{
    public ushort Compression;
    public uint BytesPerRow;
    public uint Columns;
    public uint Rows;
    public uint XOffset;
    public uint YOffset;
    public uint BytesWritten;
    public TW_MEMORY Memory;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_MEMORY
{
    public uint Flags;
    public uint Length;
    public IntPtr TheMem;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_SETUPMEMXFER
{
    public uint MinBufSize;
    public uint MaxBufSize;
    public uint Preferred;
}

/// <summary>TW_ENTRYPOINT: the DSM's callback table given to the DS at
/// open time so the DS can talk back (allocate memory, send triplets to
/// the DSM). TWAIN 2.0+ DSes generally require this; without it many
/// crash in EnableDS or later.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct TW_ENTRYPOINT
{
    public uint Size;            // sizeof(TW_ENTRYPOINT)
    public IntPtr DSM_Entry;     // back-call to our DSM
    public IntPtr DSM_MemAllocate;
    public IntPtr DSM_MemFree;
    public IntPtr DSM_MemLock;
    public IntPtr DSM_MemUnlock;
}

/// <summary>TW_SETUPFILEXFER: tells the DS where to write the next image
/// when xfer mech is TWSX_FILE.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2, CharSet = CharSet.Ansi)]
public struct TW_SETUPFILEXFER
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string FileName;
    public ushort Format;
    public short VRefNum;
}

/// <summary>File-xfer formats (TWFF_xxx).</summary>
public enum TwFF : ushort
{
    Tiff = 0,
    Pict = 1,
    Bmp = 2,
    Xbm = 3,
    Jfif = 4, // JPEG
    Fpx = 5,
    Tiffmulti = 6,
    Png = 11,
    Spiff = 12,
    Exif = 13,
}


#pragma warning restore CA1051, CA1815, CA1707, IDE1006

// SPDX-License-Identifier: MIT
// The full public API surface of SimpleTwain. Eleven types, by design --
// this is the contract; everything else is internal plumbing.
using System;
using System.Collections.Generic;

namespace SimpleTwain;

/// <summary>How <see cref="TwainSession"/> hosts the TWAIN driver.</summary>
public enum TwainHostMode
{
    /// <summary>Pick automatically: <see cref="OutOfProcessX86"/> on x64,
    /// <see cref="InProcess"/> on x86.</summary>
    Auto,

    /// <summary>Load TWAIN_32.DLL directly into the consuming process.
    /// Requires the consumer to be x86 (TWAIN_32.DLL cannot be loaded into
    /// an x64 process).</summary>
    InProcess,

    /// <summary>Launch the bundled <c>SimpleTwain.Host.x86.exe</c> and talk
    /// to it over named pipes + shared memory. Required for x64 apps; also
    /// useful as a crash boundary even on x86.</summary>
    OutOfProcessX86,
}

/// <summary>Color/bit-depth mode requested for a scan. Enum-only at the
/// public API to dodge the locale-string trap from DOCIMAGING-9137 (PixTools
/// returned localized "Colour"/"Color" strings; hardcoded comparisons broke
/// in en-GB).</summary>
public enum ColorMode
{
    BlackAndWhite,
    Grayscale,
    Color,
}

/// <summary>Where the scanner pulls paper from.</summary>
public enum PaperSource
{
    /// <summary>Scanner picks: feeder if loaded, flatbed otherwise.</summary>
    Auto,
    Flatbed,
    Feeder,
}

/// <summary>Container format of <see cref="ScannedPage.ImageData"/>.</summary>
public enum ImageFormat
{
    Tiff,
    Jpeg,
    Png,
    Bmp,
}

/// <summary>Page dimensions in inches (width x height). Use null on
/// <see cref="ScanRequest.PageSize"/> to defer to the scanner default.</summary>
public sealed record PageSize(double WidthInches, double HeightInches)
{
    public static PageSize Letter { get; } = new(8.5, 11.0);
    public static PageSize Legal { get; } = new(8.5, 14.0);
    public static PageSize A4 { get; } = new(8.27, 11.69);
    public static PageSize A3 { get; } = new(11.69, 16.54);
    public static PageSize A5 { get; } = new(5.83, 8.27);
}

/// <summary>Describes one scanner enumerated from the DSM.</summary>
public sealed record ScannerInfo(
    string Id,
    string Name,
    string Manufacturer,
    string ProductFamily,
    Version DriverVersion,
    bool IsDefault);

/// <summary>The settings for a single scan operation.</summary>
public sealed record ScanRequest
{
    /// <summary><see cref="ScannerInfo.Id"/> of a scanner returned from
    /// <see cref="TwainSession.ListScannersAsync"/>. Null uses the system
    /// default.</summary>
    public string? ScannerId { get; init; }

    public ColorMode ColorMode { get; init; } = ColorMode.BlackAndWhite;

    /// <summary>Resolution in DPI. 200 is the documents standard, 300 for
    /// archival, 600 for OCR-friendly.</summary>
    public int Resolution { get; init; } = 200;

    public PaperSource PaperSource { get; init; } = PaperSource.Auto;

    public bool Duplex { get; init; }

    /// <summary>Null defers to the scanner's current default page size.</summary>
    public PageSize? PageSize { get; init; }

    /// <summary>Show the scanner driver's UI? Setting false maps to the
    /// equivalent of PixTools' "scan without settings" tag (CAP_INDICATORS=
    /// false, CAP_UICONTROLLABLE=false).</summary>
    public bool ShowScannerUI { get; init; }

    /// <summary>Cap on number of pages to capture. Null means "until feeder
    /// empty" or one flatbed page.</summary>
    public int? MaxPages { get; init; }

    /// <summary>Window handle of the consumer's main window. Used so the
    /// host can foreground the TWAIN UI on top of it. The host
    /// deliberately does NOT pass this through as the driver's parent
    /// (DOCIMAGING-6049 -- PixTools' parent-handle tag dropped PowerChart
    /// behind other windows). Instead the host parents the driver to its
    /// own hidden message-pump window and explicitly raises both windows
    /// after the driver opens its UI.</summary>
    public IntPtr OwnerHwnd { get; init; }

    /// <summary>Preferred container format for returned image data. The
    /// host honors this where possible; for some drivers and modes
    /// (uncompressed BW) BMP is forced for speed.</summary>
    public ImageFormat? PreferredFormat { get; init; }
}

/// <summary>One page returned from a scan.</summary>
public sealed record ScannedPage(
    int PageNumber,
    bool IsBackSide,
    int WidthPixels,
    int HeightPixels,
    int Dpi,
    ColorMode ColorMode,
    ReadOnlyMemory<byte> ImageData,
    ImageFormat Format);

/// <summary>Aggregate result returned by
/// <see cref="TwainSession.ScanAsync"/>.</summary>
public sealed record ScanResult(
    IReadOnlyList<ScannedPage> Pages,
    TimeSpan Elapsed,
    string ScannerName);

/// <summary>Progress reporting payload for
/// <see cref="TwainSession.ScanAsync"/>.</summary>
public sealed record ScanProgress(int CurrentPage, string Status);

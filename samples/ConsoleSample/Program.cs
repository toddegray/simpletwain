// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SimpleTwain;

bool forceTest = args.Contains("--test", StringComparer.OrdinalIgnoreCase);
bool diag = args.Contains("--diag", StringComparer.OrdinalIgnoreCase);
bool forceX86 = args.Contains("--x86", StringComparer.OrdinalIgnoreCase);
int pages = 3;
foreach (var a in args)
{
    if (a.StartsWith("--pages=", StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(a.Substring("--pages=".Length), out var p))
        pages = Math.Max(1, p);
}

if (diag)
{
    DsmDiag.RunAndPrint();
    return 0;
}

var session = await OpenSessionAsync(forceTest, forceX86);

await using (session)
{
    var scanners = await session.ListScannersAsync();
    Console.WriteLine($"Found {scanners.Count} scanner(s):");
    foreach (var s in scanners)
        Console.WriteLine($"  - {s.Name} [{s.Manufacturer}, driver {s.DriverVersion}{(s.IsDefault ? ", default" : "")}]");

    var def = await session.GetDefaultScannerAsync();
    Console.WriteLine($"\nDefault: {def?.Name ?? "<none>"}");

    Console.WriteLine($"\nScanning {pages} page(s) (Color, 200 DPI, duplex)...");

    var result = await session.ScanAsync(new ScanRequest
    {
        ColorMode = ColorMode.Color,
        Resolution = 200,
        MaxPages = pages,
        Duplex = true,
        ShowScannerUI = true,
    });

    Console.WriteLine($"Scanned {result.Pages.Count} page(s) in {result.Elapsed.TotalSeconds:0.00}s.");

    var outputDir = Path.Combine(Environment.CurrentDirectory, "scans");
    Directory.CreateDirectory(outputDir);

    foreach (var page in result.Pages)
    {
        var ext = page.Format.ToString().ToLowerInvariant();
        var side = page.IsBackSide ? "B" : "F";
        var path = Path.Combine(outputDir, $"page_{page.PageNumber:D3}{side}.{ext}");
        File.WriteAllBytes(path, page.ImageData.ToArray());
        Console.WriteLine($"  -> {path} ({page.WidthPixels}x{page.HeightPixels} @ {page.Dpi} DPI, {page.ImageData.Length} bytes)");
    }
}

return 0;

static async Task<TwainSession> OpenSessionAsync(bool forceTest, bool forceX86)
{
    if (forceTest)
    {
        return await TwainSession.CreateAsync(new TwainSessionOptions
        {
            ApplicationName = "SimpleTwain Console Sample (Test)",
            UseSyntheticScanner = true,
        });
    }

    var session = await TwainSession.CreateAsync(new TwainSessionOptions
    {
        ApplicationName = "SimpleTwain Console Sample",
        HostMode = forceX86 ? TwainHostMode.OutOfProcessX86 : TwainHostMode.Auto,
    });
    var realList = await session.ListScannersAsync();
    if (realList.Count > 0) return session;

    Console.WriteLine("No TWAIN scanners detected -- falling back to synthetic mode.");
    Console.WriteLine("(Pass --test to skip this probe and go straight to synthetic, --diag for diagnostics.)\n");
    await session.DisposeAsync();
    return await TwainSession.CreateAsync(new TwainSessionOptions
    {
        ApplicationName = "SimpleTwain Console Sample (Test)",
        UseSyntheticScanner = true,
    });
}


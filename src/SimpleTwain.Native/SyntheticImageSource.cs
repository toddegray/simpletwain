// SPDX-License-Identifier: MIT
// Generates synthetic test pages. Activated by setting the env var
// SIMPLETWAIN_TESTMODE=1 on the host process (which the bridge does when
// TwainSessionOptions.UseSyntheticScanner is true) or when no real DSM is
// available. Lets the entire pipeline -- IPC, MMF, channel, ScannedPage --
// be exercised without scanner hardware. The bytes produced are valid
// Windows BMPs that can be opened in Paint, IrfanView, etc.
using System;
using System.Collections.Generic;

namespace SimpleTwain.Native;

internal static class SyntheticImageSource
{
    /// <summary>The pseudo-scanner ID this source advertises.</summary>
    public const string SyntheticScannerId = "synthetic-0";
    public const string SyntheticScannerName = "SimpleTwain Synthetic Scanner";
    public const string SyntheticManufacturer = "SimpleTwain";
    public const string SyntheticProductFamily = "Test Devices";
    public const string SyntheticDriverVersion = "0.1";

    public static EngineScanner FakeScanner() => new()
    {
        Id = SyntheticScannerId,
        Name = SyntheticScannerName,
        Manufacturer = SyntheticManufacturer,
        ProductFamily = SyntheticProductFamily,
        DriverVersion = SyntheticDriverVersion,
        IsDefault = true,
        Identity = default,
    };

    /// <summary>Generate the pages the request asks for. Honors duplex,
    /// max-pages, color mode, resolution, and page size.</summary>
    public static IEnumerable<EnginePage> GeneratePages(EngineScanRequest request)
    {
        var pageCount = request.MaxPages.GetValueOrDefault(1);
        if (pageCount < 1) pageCount = 1;
        if (pageCount > 100) pageCount = 100; // safety

        var widthInches = request.PageWidthInches.GetValueOrDefault(8.5);
        var heightInches = request.PageHeightInches.GetValueOrDefault(11.0);
        if (widthInches <= 0) widthInches = 8.5;
        if (heightInches <= 0) heightInches = 11.0;

        var dpi = request.Resolution > 0 ? request.Resolution : 200;
        // Cap resolution so the generated buffer doesn't go nuts (a
        // letter-size page at 600 DPI color is ~100 MB; we don't need
        // realism that heavy for a test stream). 200 DPI letter is ~10 MB.
        if (dpi > 300) dpi = 300;

        var widthPx = (int)Math.Round(widthInches * dpi);
        var heightPx = (int)Math.Round(heightInches * dpi);
        // Cap dimensions defensively.
        if (widthPx > 4000) widthPx = 4000;
        if (heightPx > 5000) heightPx = 5000;
        if (widthPx < 32) widthPx = 32;
        if (heightPx < 32) heightPx = 32;

        var sheets = pageCount;
        var emitBack = request.Duplex;
        var emitted = 0;
        var sheetNumber = 1;

        while (emitted < pageCount)
        {
            yield return RenderPage(sheetNumber, isBack: false, widthPx, heightPx, dpi, request.ColorMode);
            emitted++;
            if (emitted >= pageCount) break;
            if (emitBack)
            {
                yield return RenderPage(sheetNumber, isBack: true, widthPx, heightPx, dpi, request.ColorMode);
                emitted++;
            }
            sheetNumber++;
        }

        // Suppress unused-variable warning for `sheets`; it's there for
        // future where we may want to stop based on sheet vs page count.
        _ = sheets;
    }

    private static EnginePage RenderPage(int sheetNumber, bool isBack, int width, int height, int dpi, string colorMode)
    {
        var pixels = new byte[width * height * 3];

        // Test card: vertical gradient + diagonal hue band + page-number
        // header bar in a per-page color, then a checkerboard footer. Easy
        // for a human to eyeball and confirm "this is page N front/back".
        var headerHeight = Math.Max(8, height / 12);
        var footerHeight = Math.Max(8, height / 12);

        var (pageR, pageG, pageB) = PageColor(sheetNumber);
        var bandColor = isBack ? (byte)200 : (byte)80; // distinguish back

        for (var y = 0; y < height; y++)
        {
            // Vertical gradient white -> light gray
            byte vbg = (byte)(255 - (y * 100 / height));

            for (var x = 0; x < width; x++)
            {
                byte r, g, b;
                if (y < headerHeight)
                {
                    // Header bar: solid per-page color
                    r = pageR; g = pageG; b = pageB;
                }
                else if (y >= height - footerHeight)
                {
                    // Footer: 20-px checkerboard
                    var cell = ((x / 20) + (y / 20)) % 2;
                    r = g = b = (byte)(cell == 0 ? 0 : 255);
                }
                else
                {
                    // Body: gradient + diagonal "front/back" stripe
                    r = g = b = vbg;
                    var diagonal = (x + y) % (width / 8 + 1);
                    if (diagonal < 4) { r = g = b = bandColor; }
                }

                var idx = (y * width + x) * 3;
                pixels[idx + 0] = r;
                pixels[idx + 1] = g;
                pixels[idx + 2] = b;
            }
        }

        // Render a chunky page-number digit in the header (top-right). We
        // use a 5x7 bitmap font for digits 0-9. This gives the test image a
        // human-readable page number instead of relying on the consumer to
        // remember which color = which page.
        DrawPageNumber(pixels, width, height, sheetNumber, isBack);

        // Apply color-mode quantization. Color: leave as-is. Grayscale:
        // average channels. BlackAndWhite: threshold to 0 or 255 with a
        // simple ordered-dither pattern.
        ApplyColorMode(pixels, width, height, colorMode);

        var bmp = BmpWriter.Encode(pixels, width, height, dpi);

        return new EnginePage
        {
            PageNumber = sheetNumber,
            IsBackSide = isBack,
            WidthPixels = width,
            HeightPixels = height,
            Dpi = dpi,
            ColorMode = colorMode,
            Format = "Bmp",
            ImageData = bmp,
        };
    }

    private static (byte R, byte G, byte B) PageColor(int n)
    {
        // Distinct per-page banner color.
        return (n % 7) switch
        {
            1 => ((byte)220, (byte)80, (byte)80),    // red
            2 => ((byte)80, (byte)180, (byte)80),    // green
            3 => ((byte)80, (byte)120, (byte)220),   // blue
            4 => ((byte)220, (byte)180, (byte)60),   // yellow
            5 => ((byte)180, (byte)80, (byte)200),   // purple
            6 => ((byte)80, (byte)200, (byte)200),   // cyan
            _ => ((byte)200, (byte)120, (byte)80),   // orange
        };
    }

    private static void ApplyColorMode(byte[] rgb, int width, int height, string mode)
    {
        switch (mode)
        {
            case "Grayscale":
                for (var i = 0; i < rgb.Length; i += 3)
                {
                    var y = (byte)((rgb[i] * 299 + rgb[i + 1] * 587 + rgb[i + 2] * 114) / 1000);
                    rgb[i] = rgb[i + 1] = rgb[i + 2] = y;
                }
                break;

            case "BlackAndWhite":
                // 4x4 Bayer matrix ordered dither.
                int[] bayer = {
                    0,  8,  2, 10,
                    12, 4, 14, 6,
                    3, 11,  1, 9,
                    15, 7, 13, 5,
                };
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var i = (y * width + x) * 3;
                    var lum = (rgb[i] * 299 + rgb[i + 1] * 587 + rgb[i + 2] * 114) / 1000;
                    var threshold = (bayer[(y % 4) * 4 + (x % 4)] + 1) * 16; // 16..256
                    var bw = (byte)(lum > threshold ? 255 : 0);
                    rgb[i] = rgb[i + 1] = rgb[i + 2] = bw;
                }
                break;

            // "Color" or unknown: no-op.
        }
    }

    // 5x7 pixel font for digits 0-9. Each row is a bitmask of 5 bits.
    private static readonly byte[][] DigitGlyphs = new[]
    {
        new byte[] { 0b01110, 0b10001, 0b10011, 0b10101, 0b11001, 0b10001, 0b01110 }, // 0
        new byte[] { 0b00100, 0b01100, 0b00100, 0b00100, 0b00100, 0b00100, 0b01110 }, // 1
        new byte[] { 0b01110, 0b10001, 0b00001, 0b00010, 0b00100, 0b01000, 0b11111 }, // 2
        new byte[] { 0b11110, 0b00001, 0b00001, 0b01110, 0b00001, 0b00001, 0b11110 }, // 3
        new byte[] { 0b00010, 0b00110, 0b01010, 0b10010, 0b11111, 0b00010, 0b00010 }, // 4
        new byte[] { 0b11111, 0b10000, 0b11110, 0b00001, 0b00001, 0b10001, 0b01110 }, // 5
        new byte[] { 0b00110, 0b01000, 0b10000, 0b11110, 0b10001, 0b10001, 0b01110 }, // 6
        new byte[] { 0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b01000, 0b01000 }, // 7
        new byte[] { 0b01110, 0b10001, 0b10001, 0b01110, 0b10001, 0b10001, 0b01110 }, // 8
        new byte[] { 0b01110, 0b10001, 0b10001, 0b01111, 0b00001, 0b00010, 0b01100 }, // 9
    };

    private static void DrawPageNumber(byte[] rgb, int width, int height, int n, bool isBack)
    {
        // "Pn[B]" -- e.g. "P3" or "P3B" -- centered horizontally in the
        // header band, scaled to ~half the header height.
        var headerHeight = Math.Max(8, height / 12);
        var scale = Math.Max(2, headerHeight / 12);
        var glyphHeight = 7 * scale;
        var glyphSpace = scale;

        var label = "P" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + (isBack ? "B" : "");
        var totalWidth = 0;
        foreach (var c in label)
        {
            if (c == 'P') totalWidth += 5 * scale + glyphSpace;
            else if (c == 'B') totalWidth += 5 * scale + glyphSpace;
            else totalWidth += 5 * scale + glyphSpace;
        }

        var startX = (width - totalWidth) / 2;
        if (startX < 0) startX = 0;
        var startY = (headerHeight - glyphHeight) / 2;
        if (startY < 0) startY = 0;

        var x = startX;
        foreach (var c in label)
        {
            byte[] glyph = c switch
            {
                'P' => new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10000, 0b10000, 0b10000 },
                'B' => new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10001, 0b10001, 0b11110 },
                >= '0' and <= '9' => DigitGlyphs[c - '0'],
                _ => DigitGlyphs[0],
            };
            DrawGlyph(rgb, width, height, x, startY, glyph, scale);
            x += 5 * scale + glyphSpace;
        }
    }

    private static void DrawGlyph(byte[] rgb, int width, int height, int x0, int y0, byte[] glyph, int scale)
    {
        for (var gy = 0; gy < 7; gy++)
        {
            var row = glyph[gy];
            for (var gx = 0; gx < 5; gx++)
            {
                if (((row >> (4 - gx)) & 1) == 0) continue;
                // White pixel block of size scale x scale.
                for (var dy = 0; dy < scale; dy++)
                for (var dx = 0; dx < scale; dx++)
                {
                    var px = x0 + gx * scale + dx;
                    var py = y0 + gy * scale + dy;
                    if (px < 0 || px >= width || py < 0 || py >= height) continue;
                    var idx = (py * width + px) * 3;
                    rgb[idx] = 255; rgb[idx + 1] = 255; rgb[idx + 2] = 255;
                }
            }
        }
    }
}

// SPDX-License-Identifier: MIT
using FluentAssertions;
using SimpleTwain.Native;
using Xunit;

namespace SimpleTwain.Tests;

public class BmpWriterTests
{
    [Fact]
    public void Header_HasBmMagicAndCorrectSize()
    {
        // 100x50 RGB white square -> 100 * 50 * 3 = 15000 bytes pixels,
        // padded to 4-byte rows: 100 * 3 = 300 (already multiple of 4).
        var pixels = new byte[100 * 50 * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 0xFF;

        var bmp = BmpWriter.Encode(pixels, 100, 50, 200);

        bmp[0].Should().Be((byte)'B');
        bmp[1].Should().Be((byte)'M');
        // file size at offset 2
        var fileSize = System.BitConverter.ToInt32(bmp, 2);
        fileSize.Should().Be(bmp.Length);
        // pixel offset at offset 10 should be header size
        var pixOffset = System.BitConverter.ToInt32(bmp, 10);
        pixOffset.Should().Be(54); // 14 + 40
    }

    [Fact]
    public void DibHeader_ReportsRequestedDimensionsAndDpi()
    {
        var pixels = new byte[101 * 30 * 3]; // odd width to test padding
        var bmp = BmpWriter.Encode(pixels, 101, 30, 300);

        System.BitConverter.ToInt32(bmp, 18).Should().Be(101);
        System.BitConverter.ToInt32(bmp, 22).Should().Be(30);
        System.BitConverter.ToInt16(bmp, 28).Should().Be(24);
        // ppm = 300 / 0.0254 ~= 11811
        var xPpm = System.BitConverter.ToInt32(bmp, 38);
        xPpm.Should().BeInRange(11800, 11820);
    }

    [Fact]
    public void RowsArePaddedToFourByteBoundary()
    {
        // 17 px wide => 17*3 = 51 bytes per row. Padded to 52 (next mult of 4).
        var pixels = new byte[17 * 5 * 3];
        var bmp = BmpWriter.Encode(pixels, 17, 5, 200);

        var pixOffset = System.BitConverter.ToInt32(bmp, 10);
        var pixelDataLen = bmp.Length - pixOffset;
        pixelDataLen.Should().Be(52 * 5);
    }

    [Fact]
    public void GdiPlusCanLoadOurBmps()
    {
#if NET6_0_OR_GREATER
#pragma warning disable CA1416 // SystemDrawing on Windows only -- which is exactly our platform
#endif
        // Build a small RGB ramp.
        var w = 64; var h = 48;
        var pixels = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var i = (y * w + x) * 3;
            pixels[i + 0] = (byte)(x * 4);
            pixels[i + 1] = (byte)(y * 5);
            pixels[i + 2] = 128;
        }
        var bmp = BmpWriter.Encode(pixels, w, h, 200);

        using var ms = new System.IO.MemoryStream(bmp);
        using var img = System.Drawing.Image.FromStream(ms);
        img.Width.Should().Be(w);
        img.Height.Should().Be(h);

        // Check a known pixel round-trips.
        using var asBitmap = new System.Drawing.Bitmap(img);
        var p = asBitmap.GetPixel(10, 20);
        p.R.Should().Be(40);
        p.G.Should().Be(100);
        p.B.Should().Be(128);
#if NET6_0_OR_GREATER
#pragma warning restore CA1416
#endif
    }
}

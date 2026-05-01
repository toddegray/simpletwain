// SPDX-License-Identifier: MIT
// Hand-rolled 24-bit Windows BMP encoder. We could pull in
// System.Drawing.Common, but BMP is so simple (~100 LOC) that the
// dependency isn't worth it -- and the SimpleTwain.Native assembly stays
// dependency-free, which matters because it ships inside the embedded
// host. BGR pixel order, bottom-up rows, 4-byte row padding.
using System;
using System.IO;

namespace SimpleTwain.Native;

internal static class BmpWriter
{
    private const int FileHeaderSize = 14;
    private const int InfoHeaderSize = 40;

    /// <summary>Encode a width x height pixel buffer (RGB triples,
    /// row-major, top-down) as a 24-bit BMP byte array. Sets the resolution
    /// fields (XPelsPerMeter / YPelsPerMeter) so consumers reading the BMP
    /// see the original DPI.</summary>
    public static byte[] Encode(byte[] pixelsRgbTopDown, int width, int height, int dpi)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("width and height must be positive");
        var expected = checked(width * height * 3);
        if (pixelsRgbTopDown.Length < expected)
            throw new ArgumentException(
                $"pixel buffer too small: got {pixelsRgbTopDown.Length}, need at least {expected}");

        var rowPad = (4 - (width * 3 % 4)) % 4;
        var paddedRow = width * 3 + rowPad;
        var pixelDataSize = paddedRow * height;
        var fileSize = FileHeaderSize + InfoHeaderSize + pixelDataSize;

        var ppm = (int)Math.Round(dpi / 0.0254); // pixels per meter
        var output = new byte[fileSize];
        var pos = 0;

        // BITMAPFILEHEADER
        output[pos++] = 0x42; // 'B'
        output[pos++] = 0x4D; // 'M'
        WriteInt32LE(output, ref pos, fileSize);
        WriteInt32LE(output, ref pos, 0); // reserved
        WriteInt32LE(output, ref pos, FileHeaderSize + InfoHeaderSize); // pixel data offset

        // BITMAPINFOHEADER
        WriteInt32LE(output, ref pos, InfoHeaderSize);
        WriteInt32LE(output, ref pos, width);
        WriteInt32LE(output, ref pos, height); // positive = bottom-up
        WriteInt16LE(output, ref pos, 1);  // planes
        WriteInt16LE(output, ref pos, 24); // bits per pixel
        WriteInt32LE(output, ref pos, 0);  // compression = BI_RGB
        WriteInt32LE(output, ref pos, pixelDataSize);
        WriteInt32LE(output, ref pos, ppm);
        WriteInt32LE(output, ref pos, ppm);
        WriteInt32LE(output, ref pos, 0); // colors used
        WriteInt32LE(output, ref pos, 0); // important colors

        // Pixel data: write rows bottom-up, RGB -> BGR, with row padding.
        for (var y = height - 1; y >= 0; y--)
        {
            var srcRow = y * width * 3;
            for (var x = 0; x < width; x++)
            {
                var r = pixelsRgbTopDown[srcRow + x * 3 + 0];
                var g = pixelsRgbTopDown[srcRow + x * 3 + 1];
                var b = pixelsRgbTopDown[srcRow + x * 3 + 2];
                output[pos++] = b;
                output[pos++] = g;
                output[pos++] = r;
            }
            for (var p = 0; p < rowPad; p++) output[pos++] = 0;
        }

        return output;
    }

    private static void WriteInt32LE(byte[] buf, ref int pos, int value)
    {
        buf[pos++] = (byte)(value & 0xFF);
        buf[pos++] = (byte)((value >> 8) & 0xFF);
        buf[pos++] = (byte)((value >> 16) & 0xFF);
        buf[pos++] = (byte)((value >> 24) & 0xFF);
    }

    private static void WriteInt16LE(byte[] buf, ref int pos, short value)
    {
        buf[pos++] = (byte)(value & 0xFF);
        buf[pos++] = (byte)((value >> 8) & 0xFF);
    }
}

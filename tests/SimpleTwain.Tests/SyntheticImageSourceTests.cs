// SPDX-License-Identifier: MIT
using System.Linq;
using FluentAssertions;
using SimpleTwain.Native;
using Xunit;

namespace SimpleTwain.Tests;

public class SyntheticImageSourceTests
{
    [Fact]
    public void Generates_RequestedNumberOfPages_NonDuplex()
    {
        var pages = SyntheticImageSource.GeneratePages(new EngineScanRequest
        {
            MaxPages = 4, Duplex = false, Resolution = 100,
        }).ToList();

        pages.Should().HaveCount(4);
        pages.All(p => !p.IsBackSide).Should().BeTrue();
        pages.Select(p => p.PageNumber).Should().BeEquivalentTo(new[] { 1, 2, 3, 4 });
    }

    [Fact]
    public void Generates_FrontAndBack_WhenDuplex()
    {
        var pages = SyntheticImageSource.GeneratePages(new EngineScanRequest
        {
            MaxPages = 4, Duplex = true, Resolution = 100,
        }).ToList();

        pages.Should().HaveCount(4);
        // Sheet 1 front, sheet 1 back, sheet 2 front, sheet 2 back
        pages[0].PageNumber.Should().Be(1); pages[0].IsBackSide.Should().BeFalse();
        pages[1].PageNumber.Should().Be(1); pages[1].IsBackSide.Should().BeTrue();
        pages[2].PageNumber.Should().Be(2); pages[2].IsBackSide.Should().BeFalse();
        pages[3].PageNumber.Should().Be(2); pages[3].IsBackSide.Should().BeTrue();
    }

    [Fact]
    public void HonorsResolutionAndPageSize()
    {
        var pages = SyntheticImageSource.GeneratePages(new EngineScanRequest
        {
            MaxPages = 1,
            Resolution = 150,
            PageWidthInches = 4.0,
            PageHeightInches = 6.0,
        }).ToList();

        var p = pages.Single();
        p.WidthPixels.Should().Be(600);  // 4 * 150
        p.HeightPixels.Should().Be(900); // 6 * 150
        p.Dpi.Should().Be(150);
    }

    [Fact]
    public void EmittedBytesAreValidBmp()
    {
        var pages = SyntheticImageSource.GeneratePages(new EngineScanRequest
        {
            MaxPages = 1, Resolution = 100,
        }).ToList();
        var bytes = pages.Single().ImageData;
        bytes[0].Should().Be((byte)'B');
        bytes[1].Should().Be((byte)'M');
    }

    [Fact]
    public void ColorMode_IsCarriedThrough()
    {
        var p = SyntheticImageSource.GeneratePages(new EngineScanRequest
        {
            MaxPages = 1, Resolution = 100, ColorMode = "Grayscale",
        }).Single();
        p.ColorMode.Should().Be("Grayscale");
    }

    [Fact]
    public void FakeScanner_HasStableIdAndName()
    {
        var s = SyntheticImageSource.FakeScanner();
        s.Id.Should().Be(SyntheticImageSource.SyntheticScannerId);
        s.Name.Should().Be(SyntheticImageSource.SyntheticScannerName);
        s.IsDefault.Should().BeTrue();
    }
}

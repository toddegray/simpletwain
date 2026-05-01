// SPDX-License-Identifier: MIT
using System;
using FluentAssertions;
using SimpleTwain;
using Xunit;

namespace SimpleTwain.Tests;

public class PublicApiTests
{
    [Fact]
    public void ScanRequest_DefaultsAreSane()
    {
        var r = new ScanRequest();
        r.ColorMode.Should().Be(ColorMode.BlackAndWhite);
        r.Resolution.Should().Be(200);
        r.PaperSource.Should().Be(PaperSource.Auto);
        r.Duplex.Should().BeFalse();
        r.ShowScannerUI.Should().BeFalse();
        r.MaxPages.Should().BeNull();
        r.PageSize.Should().BeNull();
    }

    [Fact]
    public void ScanRequest_WithExpressionsBuildsNewInstance()
    {
        var r = new ScanRequest();
        var r2 = r with { Resolution = 300, ColorMode = ColorMode.Color };
        r.Resolution.Should().Be(200);
        r2.Resolution.Should().Be(300);
        r2.ColorMode.Should().Be(ColorMode.Color);
    }

    [Fact]
    public void TwainSessionOptions_DefaultsAreSane()
    {
        var o = new TwainSessionOptions();
        o.HostMode.Should().Be(TwainHostMode.Auto);
        o.HostStartupTimeout.Should().Be(TimeSpan.FromSeconds(10));
        o.ApplicationName.Should().NotBeNullOrEmpty();
        o.Logger.Should().BeNull();
    }

    [Theory]
    [InlineData(8.5, 11.0)]
    [InlineData(8.27, 11.69)]
    public void PageSize_RoundTrip(double w, double h)
    {
        var ps = new PageSize(w, h);
        ps.WidthInches.Should().Be(w);
        ps.HeightInches.Should().Be(h);
    }

    [Fact]
    public void PageSize_Presets_AreCorrect()
    {
        PageSize.Letter.WidthInches.Should().Be(8.5);
        PageSize.A4.WidthInches.Should().BeApproximately(8.27, 0.01);
        PageSize.Legal.HeightInches.Should().Be(14.0);
    }
}

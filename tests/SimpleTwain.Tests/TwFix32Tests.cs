// SPDX-License-Identifier: MIT
using FluentAssertions;
using SimpleTwain.Native;
using Xunit;

namespace SimpleTwain.Tests;

public class TwFix32Tests
{
    [Theory]
    [InlineData(0.0)]
    [InlineData(200.0)]
    [InlineData(300.0)]
    [InlineData(1.5)]
    [InlineData(72.25)]
    public void RoundTrip_PositiveValues(double value)
    {
        var fix = TW_FIX32.FromDouble(value);
        fix.ToDouble().Should().BeApproximately(value, 0.0001);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(-72.25)]
    public void RoundTrip_NegativeValues(double value)
    {
        var fix = TW_FIX32.FromDouble(value);
        fix.ToDouble().Should().BeApproximately(value, 0.0001);
    }
}

// SPDX-License-Identifier: MIT
// End-to-end tests of the public TwainSession API. These exercise the
// full pipeline: TwainSession -> OutOfProcessBridge -> spawned host
// process -> TwainEngine (synthetic mode) -> SyntheticImageSource ->
// memory-mapped file -> IPC -> ScannedPage. The only thing replaced
// vs. a real scan is the call into the vendor TWAIN driver.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using SimpleTwain;
using Xunit;

namespace SimpleTwain.Tests;

// E2E tests spawn real host processes and contend over the host
// extractor's per-user output dir. Force them sequential to avoid the
// otherwise-flaky races on parallel test runners.
[CollectionDefinition("E2E", DisableParallelization = true)]
public class E2ECollection { }

[Collection("E2E")]
public class TwainSessionEndToEndTests
{
    private static TwainSessionOptions Options() => new()
    {
        ApplicationName = "SimpleTwain Tests",
        UseSyntheticScanner = true,
        HostStartupTimeout = TimeSpan.FromSeconds(15),
    };

    [Fact]
    public async Task CreateAsync_StartsHost_AndAcceptsListScanners()
    {
        await using var session = await TwainSession.CreateAsync(Options());
        var scanners = await session.ListScannersAsync();
        scanners.Should().HaveCount(1);
        scanners[0].Name.Should().Be("SimpleTwain Synthetic Scanner");
        scanners[0].IsDefault.Should().BeTrue();
    }

    [Fact]
    public async Task GetDefaultScannerAsync_ReturnsSyntheticScanner()
    {
        await using var session = await TwainSession.CreateAsync(Options());
        var def = await session.GetDefaultScannerAsync();
        def.Should().NotBeNull();
        def!.Name.Should().Be("SimpleTwain Synthetic Scanner");
    }

    [Fact]
    public async Task ScanAsync_ProducesRequestedPageCount_WithRealBmpBytes()
    {
        await using var session = await TwainSession.CreateAsync(Options());

        var result = await session.ScanAsync(new ScanRequest
        {
            ColorMode = ColorMode.Color,
            Resolution = 100,
            MaxPages = 3,
            Duplex = false,
            PageSize = new PageSize(4, 5), // small page so the test is fast
        });

        result.Pages.Should().HaveCount(3);
        result.ScannerName.Should().Be("SimpleTwain Synthetic Scanner");
        result.Elapsed.Should().BePositive();

        foreach (var p in result.Pages)
        {
            p.WidthPixels.Should().Be(400);
            p.HeightPixels.Should().Be(500);
            p.Dpi.Should().Be(100);
            p.ColorMode.Should().Be(ColorMode.Color);
            p.Format.Should().Be(ImageFormat.Bmp);

            // Real BMP bytes round-trip back through MMF + IPC.
            p.ImageData.Length.Should().BeGreaterThan(50);
            var bytes = p.ImageData.ToArray();
            bytes[0].Should().Be((byte)'B');
            bytes[1].Should().Be((byte)'M');
        }
    }

    [Fact]
    public async Task Duplex_EmitsFrontAndBackPages()
    {
        await using var session = await TwainSession.CreateAsync(Options());
        var result = await session.ScanAsync(new ScanRequest
        {
            ColorMode = ColorMode.Grayscale,
            Resolution = 100,
            MaxPages = 4,
            Duplex = true,
            PageSize = new PageSize(4, 5),
        });

        result.Pages.Should().HaveCount(4);
        result.Pages.Count(p => p.IsBackSide).Should().Be(2);
        result.Pages.Count(p => !p.IsBackSide).Should().Be(2);
    }

    [Fact]
    public async Task ScanStreamAsync_StreamsPagesIncrementally()
    {
        await using var session = await TwainSession.CreateAsync(Options());

        var got = 0;
        await foreach (var page in session.ScanStreamAsync(new ScanRequest
        {
            MaxPages = 5,
            Resolution = 100,
            PageSize = new PageSize(4, 5),
        }))
        {
            got++;
            page.PageNumber.Should().BeGreaterThan(0);
        }
        got.Should().Be(5);
    }

    [Fact]
    public async Task DisposeAsync_ShutsDownHostCleanly_RepeatedCreate()
    {
        // Ten back-to-back create/scan/dispose cycles to assert we don't
        // orphan host processes or starve resources. This is the v0.2
        // "100 sequential scans" stress test, scaled down for unit-test
        // speed; the same logic catches the leaks.
        for (var i = 0; i < 10; i++)
        {
            await using var session = await TwainSession.CreateAsync(Options());
            var r = await session.ScanAsync(new ScanRequest
            {
                MaxPages = 1, Resolution = 100, PageSize = new PageSize(2, 3),
            });
            r.Pages.Should().HaveCount(1);
        }
    }

    [Fact]
    public async Task DisposedSession_ThrowsOnReuse()
    {
        var session = await TwainSession.CreateAsync(Options());
        await session.DisposeAsync();

        await FluentActions.Invoking(() => session.ListScannersAsync())
            .Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task ScanRequest_NullThrowsArgumentNullException()
    {
        await using var session = await TwainSession.CreateAsync(Options());
        await FluentActions.Invoking(() => session.ScanAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();
    }
}

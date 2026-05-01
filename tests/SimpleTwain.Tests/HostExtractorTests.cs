// SPDX-License-Identifier: MIT
using System.IO;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using SimpleTwain.Bridge;
using Xunit;

namespace SimpleTwain.Tests;

public class HostExtractorTests
{
    [Fact]
    public void EmbeddedHostExe_IsBundledIntoTheLibrary()
    {
        var files = HostExtractor.ListEmbeddedHostFiles();
        files.Should().Contain(f => f.Equals("SimpleTwain.Host.x86.exe", System.StringComparison.OrdinalIgnoreCase),
            because: "the build target EmbedHostExecutable in SimpleTwain.csproj is supposed to embed the host exe");
    }

    [Fact]
    public void EmbeddedDependencies_AreBundled()
    {
        // We don't pin an exact list (it can shift if we change the host's
        // dependencies). We sanity-check that we got more than just the exe.
        var files = HostExtractor.ListEmbeddedHostFiles();
        files.Count.Should().BeGreaterThan(1, because: "the host has runtime dependencies that travel with it");
    }

    [Fact]
    public void EnsureExtracted_CreatesHostExe()
    {
        var path = HostExtractor.EnsureExtracted();
        File.Exists(path).Should().BeTrue();
        Path.GetFileName(path).Should().Be("SimpleTwain.Host.x86.exe");
    }

    [Fact]
    public void EnsureExtracted_IsIdempotent()
    {
        var p1 = HostExtractor.EnsureExtracted();
        var p2 = HostExtractor.EnsureExtracted();
        p2.Should().Be(p1);
    }
}

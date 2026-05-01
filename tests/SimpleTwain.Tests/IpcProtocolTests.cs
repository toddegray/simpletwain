// SPDX-License-Identifier: MIT
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using SimpleTwain.Ipc;
using Xunit;

namespace SimpleTwain.Tests;

public class IpcProtocolTests
{
    [Fact]
    public async Task RoundTrip_PreservesOpAndPayload()
    {
        using var ms = new MemoryStream();
        var sent = PipeProtocol.New(IpcOp.Hello, new HelloRequest
        {
            ApplicationName = "Test",
            Manufacturer = "TestMfr",
            ApplicationVersion = "1.2.3.4",
        });
        await PipeProtocol.WriteAsync(ms, sent, CancellationToken.None);

        ms.Position = 0;
        var received = await PipeProtocol.ReadAsync(ms, CancellationToken.None);
        received.Should().NotBeNull();
        received!.Op.Should().Be(IpcOp.Hello);

        var payload = received.GetPayload<HelloRequest>();
        payload.Should().NotBeNull();
        payload!.ApplicationName.Should().Be("Test");
        payload.Manufacturer.Should().Be("TestMfr");
        payload.ApplicationVersion.Should().Be("1.2.3.4");
    }

    [Fact]
    public async Task RoundTrip_WithCorrelationId()
    {
        using var ms = new MemoryStream();
        var sent = PipeProtocol.New(IpcOp.HelloAck, new HelloAck
        {
            HostVersion = "0.1.0",
            HostProcessId = 1234,
        }, correlationId: System.Guid.Parse("11111111-1111-1111-1111-111111111111"));
        await PipeProtocol.WriteAsync(ms, sent, CancellationToken.None);

        ms.Position = 0;
        var received = await PipeProtocol.ReadAsync(ms, CancellationToken.None);
        received!.CorrelationId.Should().Be(System.Guid.Parse("11111111-1111-1111-1111-111111111111"));
        received.GetPayload<HelloAck>()!.HostProcessId.Should().Be(1234);
    }

    [Fact]
    public async Task EmptyStream_ReturnsNull()
    {
        using var ms = new MemoryStream();
        var msg = await PipeProtocol.ReadAsync(ms, CancellationToken.None);
        msg.Should().BeNull();
    }
}

// SPDX-License-Identifier: MIT
// Length-prefixed JSON over a named pipe. Both sides use the same code.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SimpleTwain.Ipc;

internal static class PipeProtocol
{
    // Cap each message at 16 MiB. Real images travel via shared memory --
    // the pipe only carries control + small announcements.
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        IncludeFields = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task WriteAsync(Stream stream, IpcEnvelope envelope, CancellationToken ct)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOpts);
        if (json.Length > MaxMessageBytes)
            throw new InvalidOperationException($"IPC message exceeds max size ({json.Length} bytes).");

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, json.Length);
#if NET6_0_OR_GREATER
        await stream.WriteAsync(header.AsMemory(0, 4), ct).ConfigureAwait(false);
        await stream.WriteAsync(json.AsMemory(0, json.Length), ct).ConfigureAwait(false);
#else
        await stream.WriteAsync(header, 0, 4, ct).ConfigureAwait(false);
        await stream.WriteAsync(json, 0, json.Length, ct).ConfigureAwait(false);
#endif
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<IpcEnvelope?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, 0, 4, ct).ConfigureAwait(false))
            return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > MaxMessageBytes)
            throw new InvalidOperationException($"Bogus IPC frame length {length}.");

        var buffer = new byte[length];
        if (!await ReadExactAsync(stream, buffer, 0, length, ct).ConfigureAwait(false))
            throw new EndOfStreamException("Pipe closed mid-message.");

        return JsonSerializer.Deserialize<IpcEnvelope>(buffer, JsonOpts);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
    {
        var read = 0;
        while (read < count)
        {
#if NET6_0_OR_GREATER
            var n = await stream.ReadAsync(buffer.AsMemory(offset + read, count - read), ct).ConfigureAwait(false);
#else
            var n = await stream.ReadAsync(buffer, offset + read, count - read, ct).ConfigureAwait(false);
#endif
            if (n == 0) return read != 0 ? throw new EndOfStreamException("Pipe closed mid-message.") : false;
            read += n;
        }
        return true;
    }

    /// <summary>Re-serialize an <see cref="IpcEnvelope.Payload"/> -- which
    /// arrives as a JsonElement -- into a strongly-typed payload of the
    /// expected message type. Tolerates null.</summary>
    public static T? GetPayload<T>(this IpcEnvelope envelope)
    {
        if (envelope.Payload is null) return default;
        if (envelope.Payload is T already) return already;
        if (envelope.Payload is JsonElement element)
            return JsonSerializer.Deserialize<T>(element.GetRawText(), JsonOpts);
        // Last resort: round-trip through JSON.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope.Payload, JsonOpts);
        return JsonSerializer.Deserialize<T>(bytes, JsonOpts);
    }

    public static IpcEnvelope New(IpcOp op, object? payload, Guid? correlationId = null) =>
        new() { Op = op, Payload = payload, CorrelationId = correlationId };
}

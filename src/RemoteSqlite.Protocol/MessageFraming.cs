using System.Buffers.Binary;
using System.Text.Json;

namespace RemoteSqlite.Protocol;

/// <summary>
/// Four-byte big-endian length prefix followed by a UTF-8 JSON message, in both directions.
/// </summary>
public static class MessageFraming
{
    public static async Task WriteAsync(
        Stream stream,
        ProtocolMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        // Serialize through the abstract base type so the "type" discriminator is written.
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message, typeof(ProtocolMessage), ProtocolJson.Options);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);

        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ProtocolMessage?> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = new byte[4];
        if (!await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > ProtocolConstants.MaxMessageSize)
        {
            throw new ProtocolException($"Invalid message length: {length}.");
        }

        var payload = new byte[length];
        if (!await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false))
        {
            throw new ProtocolException("Stream closed in the middle of a message.");
        }

        try
        {
            return JsonSerializer.Deserialize<ProtocolMessage>(payload, ProtocolJson.Options)
                ?? throw new ProtocolException("Deserialized an empty message.");
        }
        catch (JsonException exception)
        {
            throw new ProtocolException("The message is not valid protocol JSON.", exception);
        }
    }

    private static async Task<bool> ReadExactlyAsync(
        Stream stream,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (offset == 0)
                {
                    return false;
                }

                throw new ProtocolException("Stream closed in the middle of a message header.");
            }

            offset += read;
        }

        return true;
    }
}

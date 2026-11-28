using System.Buffers.Binary;
using RemoteSqlite.Protocol;

namespace RemoteSqlite.Tests;

public class FramingTests
{
    [Fact]
    public async Task RoundTripsVersionedMessageWithTaggedValues()
    {
        using var stream = new MemoryStream();
        var request = new ExecuteRequest
        {
            RequestId = "req-1",
            Sql = "SELECT $blob, $date, $number",
            ExecutionKind = ExecutionKind.Reader,
            Parameters =
            {
                new ParameterData { Name = "$blob", Value = ValueData.Create(new byte[] { 1, 2, 3 }) },
                new ParameterData { Name = "$date", Value = ValueData.Create(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)) },
                new ParameterData { Name = "$number", Value = ValueData.Create(42L) }
            }
        };

        await MessageFraming.WriteAsync(stream, request);
        stream.Position = 0;

        ProtocolMessage? message = await MessageFraming.ReadAsync(stream);
        ExecuteRequest actual = Assert.IsType<ExecuteRequest>(message);
        Assert.Equal(ProtocolConstants.CurrentVersion, actual.Version);
        Assert.Equal("req-1", actual.RequestId);
        Assert.Equal("SELECT $blob, $date, $number", actual.Sql);
        Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])actual.Parameters[0].Value.ToObject());
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), (DateTime)actual.Parameters[1].Value.ToObject());
        Assert.Equal(42L, (long)actual.Parameters[2].Value.ToObject());
    }

    [Fact]
    public async Task ReadsConsecutiveMessagesFromOneStream()
    {
        using var stream = new MemoryStream();
        await MessageFraming.WriteAsync(stream, new OpenSessionRequest { RequestId = "open", Database = "app.db" });
        await MessageFraming.WriteAsync(stream, new CloseSessionRequest { RequestId = "close" });
        stream.Position = 0;

        Assert.IsType<OpenSessionRequest>(await MessageFraming.ReadAsync(stream));
        Assert.IsType<CloseSessionRequest>(await MessageFraming.ReadAsync(stream));
        Assert.Null(await MessageFraming.ReadAsync(stream));
    }

    [Fact]
    public async Task ReturnsNullOnCleanEndOfStream()
    {
        using var stream = new MemoryStream();
        Assert.Null(await MessageFraming.ReadAsync(stream));
    }

    [Fact]
    public async Task RejectsInvalidLengthPrefix()
    {
        using var stream = new MemoryStream();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, ProtocolConstants.MaxMessageSize + 1);
        await stream.WriteAsync(header);
        stream.Position = 0;

        await Assert.ThrowsAsync<ProtocolException>(() => MessageFraming.ReadAsync(stream));
    }

    [Fact]
    public async Task RejectsTruncatedMessage()
    {
        using var stream = new MemoryStream();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, 64);
        await stream.WriteAsync(header);
        await stream.WriteAsync(new byte[10]);
        stream.Position = 0;

        await Assert.ThrowsAsync<ProtocolException>(() => MessageFraming.ReadAsync(stream));
    }
}

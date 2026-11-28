namespace RemoteSqlite.Server;

/// <summary>Destination of the byte counters collected for a single database.</summary>
public interface ITrafficSink
{
    void AddTraffic(long bytesIn, long bytesOut);
}

/// <summary>
/// Counts bytes read from and written to the underlying stream. The sink is bound only after
/// the client declares which database it is opening, so bytes read before that point are
/// reported on binding instead of being lost.
/// </summary>
public sealed class CountingStream : Stream
{
    private readonly Stream _inner;
    private long _bytesIn;
    private long _bytesOut;
    private ITrafficSink? _sink;

    public CountingStream(Stream inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public long BytesIn => Interlocked.Read(ref _bytesIn);

    public long BytesOut => Interlocked.Read(ref _bytesOut);

    public void Bind(ITrafficSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        _sink = sink;
        sink.AddTraffic(Interlocked.Read(ref _bytesIn), Interlocked.Read(ref _bytesOut));
    }

    public void Unbind() => _sink = null;

    private void CountIn(int count)
    {
        if (count <= 0)
        {
            return;
        }

        Interlocked.Add(ref _bytesIn, count);
        Volatile.Read(ref _sink)?.AddTraffic(count, 0);
    }

    private void CountOut(int count)
    {
        if (count <= 0)
        {
            return;
        }

        Interlocked.Add(ref _bytesOut, count);
        Volatile.Read(ref _sink)?.AddTraffic(0, count);
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => _inner.CanWrite;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush() => _inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _inner.Read(buffer, offset, count);
        CountIn(read);
        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        int read = _inner.Read(buffer);
        CountIn(read);
        return read;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        int read = await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        CountIn(read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        CountIn(read);
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => _inner.SetLength(value);

    public override void Write(byte[] buffer, int offset, int count)
    {
        _inner.Write(buffer, offset, count);
        CountOut(count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _inner.Write(buffer);
        CountOut(buffer.Length);
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await _inner.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        CountOut(count);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        CountOut(buffer.Length);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sink = null;
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        _sink = null;
        await _inner.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}

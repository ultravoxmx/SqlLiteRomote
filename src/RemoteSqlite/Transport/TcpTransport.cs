using System.Net.Sockets;

namespace RemoteSqlite.Transport;

public sealed class TcpTransport : IRemoteSqliteTransport
{
    private TcpClient? _client;

    public Stream Stream => _client?.GetStream()
        ?? throw new InvalidOperationException("The TCP transport is not connected.");

    public async Task OpenAsync(RemoteTransportOptions options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Host);
        if (options.Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Port must be between 1 and 65535.");
        }

        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(options.Host, options.Port, cancellationToken).AsTask()
                .WaitAsync(options.Timeout, cancellationToken).ConfigureAwait(false);
            _client = client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _client = null;
        return ValueTask.CompletedTask;
    }
}

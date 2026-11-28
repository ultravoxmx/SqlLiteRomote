namespace RemoteSqlite.Transport;

/// <summary>
/// Minimal byte-stream abstraction. The rest of the provider does not know whether the
/// bytes travel over TCP or a named pipe.
/// </summary>
public interface IRemoteSqliteTransport : IAsyncDisposable
{
    Stream Stream { get; }

    Task OpenAsync(RemoteTransportOptions options, CancellationToken cancellationToken);
}

using System.IO.Pipes;

namespace RemoteSqlite.Transport;

/// <summary>
/// Named pipe transport. On Windows, Server can be a machine name to reach the pipe over SMB;
/// on Linux the pipe is local only (server name is ignored by the implementation).
/// </summary>
public sealed class NamedPipeTransport : IRemoteSqliteTransport
{
    private NamedPipeClientStream? _pipe;

    public Stream Stream => _pipe
        ?? throw new InvalidOperationException("The named pipe transport is not connected.");

    public async Task OpenAsync(RemoteTransportOptions options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PipeName);

        string serverName = string.IsNullOrWhiteSpace(options.Host)
            || options.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || options.Host == "."
                ? "."
                : options.Host;

        var pipe = new NamedPipeClientStream(
            serverName,
            options.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        try
        {
            await pipe.ConnectAsync(cancellationToken).WaitAsync(options.Timeout, cancellationToken)
                .ConfigureAwait(false);
            _pipe = pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_pipe is not null)
        {
            await _pipe.DisposeAsync().ConfigureAwait(false);
            _pipe = null;
        }
    }
}

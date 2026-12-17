using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace RemoteSqlite.Server;

public sealed class RemoteSqliteListener
{
    private readonly ServerOptions _options;
    private readonly WriteQueueRegistry _queues;
    private readonly IAdminUserStore? _tokens;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ConcurrentDictionary<Task, byte> _sessions = new();

    private TcpListener? _listener;

    public RemoteSqliteListener(
        ServerOptions options,
        WriteQueueRegistry queues,
        IAdminUserStore? tokens,
        ILoggerFactory loggerFactory)
    {
        _options = options;
        _queues = queues;
        _tokens = tokens;
        _loggerFactory = loggerFactory;
    }

    /// <summary>Port actually bound; useful when Port = 0 in tests.</summary>
    public int BoundPort { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Parse(_options.BindAddress), _options.Port);
        try
        {
            listener.Start();
        }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            throw new IOException(
                $"TCP port {_options.Port} on {_options.BindAddress} is already in use by another process. "
                + "Close the other RemoteSqlite.Server instance before starting this one.",
                exception);
        }

        _listener = listener;
        BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        _ = Task.Run(() => AcceptLoopAsync(listener, cancellationToken), cancellationToken);

        if (_options.EnableNamedPipes)
        {
            _ = Task.Run(() => AcceptPipesAsync(cancellationToken), cancellationToken);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        TcpListener? listener = _listener;
        _listener = null;
        if (listener is not null)
        {
            listener.Stop();
        }

        try
        {
            await Task.WhenAll(_sessions.Keys).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
            // Client sessions are also cancelled through their linked token.
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                client.NoDelay = true;
                TrackSession(HandleClientAsync(client, cancellationToken));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            _loggerFactory.CreateLogger<RemoteSqliteListener>()
                .LogError(exception, "RemoteSqlite TCP listener stopped unexpectedly");
        }
    }

    private async Task AcceptPipesAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var pipe = new NamedPipeServerStream(
                    _options.PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                try
                {
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    break;
                }

                TrackSession(HandlePipeAsync(pipe, cancellationToken));
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Server shutdown.
        }
        catch (Exception exception)
        {
            _loggerFactory.CreateLogger<RemoteSqliteListener>()
                .LogError(exception, "RemoteSqlite named pipe listener stopped unexpectedly");
        }
    }

    private void TrackSession(Task session)
    {
        _sessions.TryAdd(session, 0);
        _ = session.ContinueWith(
            completed => _sessions.TryRemove(completed, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                await HandleStreamAsync(client.GetStream(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _loggerFactory.CreateLogger<RemoteSqliteListener>()
                    .LogWarning(exception, "TCP session failed");
            }
        }
    }

    private async Task HandlePipeAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            await HandleStreamAsync(pipe, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleStreamAsync(Stream stream, CancellationToken cancellationToken)
    {
        ILogger logger = _loggerFactory.CreateLogger<SessionHandler>();
        try
        {
            var handler = new SessionHandler(stream, _options, _queues, _tokens, logger);
            await handler.RunAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unhandled error in client session");
        }
    }
}

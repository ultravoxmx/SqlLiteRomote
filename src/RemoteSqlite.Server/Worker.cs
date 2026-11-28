using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RemoteSqlite.Server;

public sealed class Worker : BackgroundService
{
    private readonly ServerOptions _options;
    private readonly RemoteSqliteListener _listener;
    private readonly ILogger<Worker> _logger;

    public Worker(ServerOptions options, RemoteSqliteListener listener, ILogger<Worker> logger)
    {
        _options = options;
        _listener = listener;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "RemoteSqlite server listening on {Address}:{Port}",
            _options.BindAddress,
            _options.Port);

        await _listener.StartAsync(stoppingToken).ConfigureAwait(false);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            await _listener.StopAsync(CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation("RemoteSqlite server stopped");
        }
    }
}

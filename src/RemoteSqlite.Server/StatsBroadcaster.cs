using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RemoteSqlite.Server;

/// <summary>Pushes a fresh snapshot of every database to the console once per second.</summary>
public sealed class StatsBroadcaster : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private readonly IHubContext<StatsHub> _hub;
    private readonly DatabaseCatalog _catalog;
    private readonly ISettingsStore _settings;
    private readonly WriteQueueRegistry _queues;
    private readonly ILogger<StatsBroadcaster> _logger;

    public StatsBroadcaster(
        IHubContext<StatsHub> hub,
        DatabaseCatalog catalog,
        ISettingsStore settings,
        WriteQueueRegistry queues,
        ILogger<StatsBroadcaster> logger)
    {
        _hub = hub;
        _catalog = catalog;
        _settings = settings;
        _queues = queues;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                DatabaseStatus[] statuses = BuildStatuses();
                await _hub.Clients.All.SendAsync("Update", statuses, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not broadcast database statistics");
        }
    }

    private DatabaseStatus[] BuildStatuses()
    {
        var statuses = new List<DatabaseStatus>();

        foreach (string path in _catalog.ListPaths())
        {
            DatabaseSetting? setting = _settings.GetDatabase(path);
            long fileSize = 0;
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                {
                    fileSize = info.Length;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            DatabaseStatsSnapshot stats = _queues.TryGet(path, out DatabaseManager? manager)
                ? manager.GetStats()
                : new DatabaseStatsSnapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, true, true, fileSize);

            statuses.Add(new DatabaseStatus(
                path,
                setting?.DisplayName ?? Path.GetFileName(path),
                setting?.IsRunning ?? true,
                setting?.ParallelSelect ?? true,
                fileSize,
                stats));
        }

        return statuses.ToArray();
    }
}

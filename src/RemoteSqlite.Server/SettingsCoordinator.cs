using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RemoteSqlite.Server;

/// <summary>
/// Keeps the live server objects in sync with the system settings database. Startup-only
/// values (bind address, ports, pipe name) are deliberately not touched here.
/// </summary>
public sealed class SettingsCoordinator : BackgroundService
{
    private readonly ISettingsStore _store;
    private readonly ServerOptions _options;
    private readonly WriteQueueRegistry _queues;
    private readonly ILogger<SettingsCoordinator> _logger;

    public SettingsCoordinator(
        ISettingsStore store,
        ServerOptions options,
        WriteQueueRegistry queues,
        ILogger<SettingsCoordinator> logger)
    {
        _store = store;
        _options = options;
        _queues = queues;
        _logger = logger;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        Apply(_store.GetSettings());
        foreach (DatabaseSetting setting in _store.GetDatabases())
        {
            _queues.ApplyDatabaseSetting(setting);
        }

        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _store.SettingsChanged += OnSettingsChanged;
        _store.DatabaseChanged += OnDatabaseChanged;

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
            _store.SettingsChanged -= OnSettingsChanged;
            _store.DatabaseChanged -= OnDatabaseChanged;
        }
    }

    private void OnSettingsChanged(object? sender, RuntimeSettings settings)
    {
        Apply(settings);
        _logger.LogInformation("Runtime settings reloaded from the system database");
    }

    private void OnDatabaseChanged(object? sender, DatabaseSetting setting)
    {
        _queues.ApplyDatabaseSetting(setting);
        _logger.LogInformation(
            "Database settings reloaded for {Database}: parallel={Parallel}, running={Running}",
            setting.Path,
            setting.ParallelSelect,
            setting.IsRunning);
    }

    private void Apply(RuntimeSettings settings)
    {
        settings.ApplyTo(_options);
        _queues.IdleTimeout = TimeSpan.FromSeconds(settings.ManagerIdleTimeoutSeconds);
    }
}

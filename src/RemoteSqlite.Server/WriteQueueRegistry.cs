using System.Collections.Concurrent;

namespace RemoteSqlite.Server;

/// <summary>
/// Creates one <see cref="DatabaseManager"/> per database file on first use and drops it
/// after a period of inactivity. The historical name is kept for compatibility.
/// </summary>
public sealed class WriteQueueRegistry : IDisposable
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMilliseconds(200);

    private readonly ConcurrentDictionary<string, DatabaseManager> _managers =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ISettingsStore? _settings;
    private readonly CancellationTokenSource _sweepCts = new();
    private readonly Task _sweeper;

    public WriteQueueRegistry(TimeSpan? idleTimeout = null, ISettingsStore? settings = null)
    {
        IdleTimeout = idleTimeout ?? TimeSpan.FromMinutes(10);
        _settings = settings;
        _sweeper = Task.Run(SweepLoopAsync);
    }

    /// <summary>Can be changed at runtime by the settings coordinator.</summary>
    public TimeSpan IdleTimeout { get; set; }

    public DatabaseManager Get(string databasePath)
    {
        string key = Path.GetFullPath(databasePath);
        return _managers.GetOrAdd(key, path =>
        {
            var manager = new DatabaseManager(path);
            DatabaseSetting? setting = _settings?.GetDatabase(path);
            if (setting is not null)
            {
                manager.ParallelSelect = setting.ParallelSelect;
                manager.IsRunning = setting.IsRunning;
            }

            return manager;
        });
    }

    public IReadOnlyCollection<DatabaseManager> GetAll() => _managers.Values.ToArray();

    public bool TryGet(string databasePath, out DatabaseManager manager) =>
        _managers.TryGetValue(Path.GetFullPath(databasePath), out manager!);

    /// <summary>Applies a persisted change to a manager that is already alive.</summary>
    public void ApplyDatabaseSetting(DatabaseSetting setting)
    {
        if (_managers.TryGetValue(Path.GetFullPath(setting.Path), out DatabaseManager? manager))
        {
            manager.ParallelSelect = setting.ParallelSelect;
            manager.IsRunning = setting.IsRunning;
        }
    }

    private async Task SweepLoopAsync()
    {
        using var timer = new PeriodicTimer(SweepInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(_sweepCts.Token).ConfigureAwait(false))
            {
                foreach ((string key, DatabaseManager manager) in _managers)
                {
                    if (manager.ActiveSessions != 0 || manager.HasLease)
                    {
                        continue;
                    }

                    if (DateTime.UtcNow - manager.LastActivityUtc < IdleTimeout)
                    {
                        continue;
                    }

                    if (!_managers.TryRemove(new KeyValuePair<string, DatabaseManager>(key, manager)))
                    {
                        continue;
                    }

                    await manager.CloseAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _sweepCts.Cancel();
        _sweepCts.Dispose();
    }
}

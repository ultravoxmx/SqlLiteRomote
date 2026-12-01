using Microsoft.AspNetCore.Components;

namespace RemoteSqlite.Server.Components.Services;

/// <summary>
/// Keeps the last snapshot of the databases and notifies the pages when it changes. Updates are
/// delivered in-process by <see cref="StatsNotifier"/>: no HTTP endpoint is exposed for them.
/// </summary>
public sealed class ConsoleStatsService : IAsyncDisposable
{
    private readonly ISettingsStore _settings;
    private readonly WriteQueueRegistry _queues;
    private readonly DatabaseCatalog _catalog;
    private readonly StatsNotifier _notifier;
    private bool _started;

    public ConsoleStatsService(
        ISettingsStore settings,
        WriteQueueRegistry queues,
        DatabaseCatalog catalog,
        StatsNotifier notifier)
    {
        _settings = settings;
        _queues = queues;
        _catalog = catalog;
        _notifier = notifier;
    }

    public DatabaseStatus[] Statuses { get; private set; } = Array.Empty<DatabaseStatus>();

    public string? ConnectionError { get; private set; }

    public event Action? Updated;

    public Task StartAsync()
    {
        Refresh(notify: false);
        if (_started)
        {
            return Task.CompletedTask;
        }

        _started = true;
        _notifier.Updated += OnStatsUpdated;
        return Task.CompletedTask;
    }

    private void OnStatsUpdated(DatabaseStatus[] statuses)
    {
        Statuses = statuses;
        Updated?.Invoke();
    }

    public void Refresh(bool notify = true)
    {
        Statuses = _catalog.ListPaths().Select(path =>
        {
            DatabaseSetting? setting = _settings.GetDatabase(path);
            long fileSize = AdminFormat.FileSize(path);
            DatabaseStatsSnapshot stats = _queues.TryGet(path, out DatabaseManager? manager)
                ? manager.GetStats()
                : new DatabaseStatsSnapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, true, true, fileSize);

            return new DatabaseStatus(
                path,
                setting?.DisplayName ?? Path.GetFileName(path),
                setting?.IsRunning ?? true,
                setting?.ParallelSelect ?? true,
                fileSize,
                stats);
        }).ToArray();

        if (notify)
        {
            Updated?.Invoke();
        }
    }

    public ValueTask DisposeAsync()
    {
        _notifier.Updated -= OnStatsUpdated;
        return ValueTask.CompletedTask;
    }
}

public static class AdminFormat
{
    public static long FileSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    public static string Bytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024L * 1024)
        {
            return $"{bytes / 1024.0:0.#} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024):0.#} MB";
        }

        return $"{bytes / (1024.0 * 1024 * 1024):0.#} GB";
    }

    public static string Count(long value) => value.ToString("N0");
}

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;

namespace RemoteSqlite.Server.Components.Services;

/// <summary>
/// One SignalR connection per Blazor circuit, shared by all console pages. It keeps the last
/// snapshot of the databases and notifies the pages when it changes.
/// </summary>
public sealed class ConsoleStatsService : IAsyncDisposable
{
    private readonly ISettingsStore _settings;
    private readonly WriteQueueRegistry _queues;
    private readonly DatabaseCatalog _catalog;
    private readonly NavigationManager _navigation;
    private HubConnection? _connection;
    private bool _started;

    public ConsoleStatsService(
        ISettingsStore settings,
        WriteQueueRegistry queues,
        DatabaseCatalog catalog,
        NavigationManager navigation)
    {
        _settings = settings;
        _queues = queues;
        _catalog = catalog;
        _navigation = navigation;
    }

    public DatabaseStatus[] Statuses { get; private set; } = Array.Empty<DatabaseStatus>();

    public string? ConnectionError { get; private set; }

    public event Action? Updated;

    public async Task StartAsync()
    {
        Refresh(notify: false);
        if (_started)
        {
            return;
        }

        _started = true;
        _connection = new HubConnectionBuilder()
            .WithUrl(_navigation.ToAbsoluteUri("/hubs/stats"))
            .Build();
        _connection.On<DatabaseStatus[]>("Update", statuses =>
        {
            Statuses = statuses;
            Updated?.Invoke();
        });

        try
        {
            await _connection.StartAsync();
        }
        catch (Exception exception)
        {
            ConnectionError = exception.Message;
            Updated?.Invoke();
        }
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

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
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

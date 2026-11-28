using Microsoft.Extensions.Logging.Abstractions;
using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class SettingsCoordinatorTests : IDisposable
{
    private readonly string _directory;
    private readonly string _database;

    public SettingsCoordinatorTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "remotesqlite-coordinator-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _database = Path.Combine(_directory, "app.db");
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Initial_and_changed_settings_are_applied_to_live_objects()
    {
        using var store = new SqliteSettingsStore(
            Path.Combine(_directory, "system.db"),
            new RuntimeSettings { QueueTimeoutSeconds = 11, RowBlockSize = 64 });

        var options = new ServerOptions();
        using var queues = new WriteQueueRegistry(TimeSpan.FromSeconds(600), store);
        using var coordinator = new SettingsCoordinator(
            store,
            options,
            queues,
            NullLogger<SettingsCoordinator>.Instance);

        await coordinator.StartAsync(CancellationToken.None);

        Assert.Equal(11, options.QueueTimeoutSeconds);
        Assert.Equal(64, options.RowBlockSize);
        Assert.Equal(TimeSpan.FromSeconds(600), queues.IdleTimeout);

        // A property saved before the manager exists must be applied when it is created.
        store.UpdateDatabase(_database, setting =>
        {
            setting.ParallelSelect = false;
            setting.IsRunning = false;
        });

        DatabaseManager manager = queues.Get(_database);
        Assert.False(manager.ParallelSelect);
        Assert.False(manager.IsRunning);

        // A later change must reach the manager that is already alive.
        store.UpdateDatabase(_database, setting => setting.IsRunning = true);
        Assert.True(manager.IsRunning);

        store.UpdateSettings(settings => settings.ManagerIdleTimeoutSeconds = 42);
        Assert.Equal(42, options.ManagerIdleTimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(42), queues.IdleTimeout);

        await coordinator.StopAsync(CancellationToken.None);
    }
}

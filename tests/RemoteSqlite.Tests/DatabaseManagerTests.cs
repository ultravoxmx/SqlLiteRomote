using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class DatabaseManagerTests : IDisposable
{
    private readonly string _directory;
    private readonly string _path;

    public DatabaseManagerTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "remotesqlite-manager-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "app.db");
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task ExecuteAsync_counts_requests_operations_and_traffic()
    {
        await using var manager = new DatabaseManager(_path);
        manager.AddTraffic(120, 340);

        Assert.Equal(1, await manager.ExecuteAsync(true, () => Task.FromResult(1),
            TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(2, await manager.ExecuteAsync(false, () => Task.FromResult(2),
            TimeSpan.FromSeconds(5), CancellationToken.None));

        DatabaseStatsSnapshot stats = manager.GetStats();
        Assert.Equal(2, stats.RequestsIn);
        Assert.Equal(1, stats.Writes);
        Assert.Equal(1, stats.Reads);
        Assert.Equal(120, stats.BytesIn);
        Assert.Equal(340, stats.BytesOut);
        Assert.Equal(0, stats.Queued);
        Assert.Equal(0, stats.Running);
        Assert.True(stats.FileSizeBytes >= 0);
    }

    [Fact]
    public async Task Stopped_database_rejects_new_work_but_accepts_it_after_again()
    {
        await using var manager = new DatabaseManager(_path);

        manager.IsRunning = false;
        DatabaseStoppedException error = await Assert.ThrowsAsync<DatabaseStoppedException>(() =>
            manager.ExecuteAsync(false, () => Task.FromResult(1),
                TimeSpan.FromSeconds(1), CancellationToken.None));
        Assert.Equal("DATABASE_STOPPED", error.ErrorCode);

        manager.IsRunning = true;
        Assert.Equal(7, await manager.ExecuteAsync(false, () => Task.FromResult(7),
            TimeSpan.FromSeconds(1), CancellationToken.None));
    }

    [Fact]
    public async Task Serialized_mode_runs_every_request_one_at_a_time()
    {
        await using var manager = new DatabaseManager(_path);
        manager.ParallelSelect = false;

        int current = 0;
        int maximum = 0;
        var tasks = Enumerable.Range(0, 6).Select(_ => manager.ExecuteAsync(
            isWrite: false,
            action: async () =>
            {
                int observed = Interlocked.Increment(ref current);
                int seen;
                do
                {
                    seen = Volatile.Read(ref maximum);
                    if (observed <= seen)
                    {
                        break;
                    }
                }
                while (Interlocked.CompareExchange(ref maximum, observed, seen) != seen);

                await Task.Delay(20);
                Interlocked.Decrement(ref current);
                return observed;
            },
            TimeSpan.FromSeconds(5),
            CancellationToken.None));

        await Task.WhenAll(tasks);

        Assert.Equal(1, maximum);
        Assert.Equal(6, manager.GetStats().Reads);
    }

    [Fact]
    public async Task Parallel_mode_allows_concurrent_reads()
    {
        await using var manager = new DatabaseManager(_path);

        int current = 0;
        int maximum = 0;
        var tasks = Enumerable.Range(0, 4).Select(_ => manager.ExecuteAsync(
            isWrite: false,
            action: async () =>
            {
                int observed = Interlocked.Increment(ref current);
                int seen;
                do
                {
                    seen = Volatile.Read(ref maximum);
                    if (observed <= seen)
                    {
                        break;
                    }
                }
                while (Interlocked.CompareExchange(ref maximum, observed, seen) != seen);

                await Task.Delay(80);
                Interlocked.Decrement(ref current);
                return observed;
            },
            TimeSpan.FromSeconds(5),
            CancellationToken.None));

        await Task.WhenAll(tasks);

        Assert.Equal(4, maximum);
        Assert.Equal(0, manager.GetStats().Writes);
    }

    [Fact]
    public async Task Registry_removes_managers_after_inactivity()
    {
        using var registry = new WriteQueueRegistry(TimeSpan.FromMilliseconds(400));
        DatabaseManager manager = registry.Get(_path);

        Assert.Single(registry.GetAll());
        Assert.True(registry.TryGet(_path, out DatabaseManager found));
        Assert.Same(manager, found);

        await Task.Delay(1500);

        Assert.Empty(registry.GetAll());
    }

    [Fact]
    public async Task Registry_keeps_managers_with_an_active_session()
    {
        using var registry = new WriteQueueRegistry(TimeSpan.FromMilliseconds(400));
        DatabaseManager manager = registry.Get(_path);
        manager.BeginSession();

        await Task.Delay(900);

        Assert.Single(registry.GetAll());
        manager.EndSession();
    }
}

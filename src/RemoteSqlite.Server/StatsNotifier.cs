namespace RemoteSqlite.Server;

public sealed record DatabaseStatus(
    string Id,
    string Path,
    string DisplayName,
    bool IsRunning,
    bool ParallelSelect,
    long FileSizeBytes,
    DatabaseStatsSnapshot Stats);

/// <summary>
/// In-process fan-out of database statistics. The Blazor Server console runs in the same process
/// as the broadcaster, so no HTTP/SignalR endpoint is needed and no anonymous endpoint is exposed.
/// </summary>
public sealed class StatsNotifier
{
    public event Action<DatabaseStatus[]>? Updated;

    public void Publish(DatabaseStatus[] statuses) => Updated?.Invoke(statuses);
}

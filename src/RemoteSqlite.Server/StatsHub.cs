using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace RemoteSqlite.Server;

public sealed record DatabaseStatus(
    string Path,
    string DisplayName,
    bool IsRunning,
    bool ParallelSelect,
    long FileSizeBytes,
    DatabaseStatsSnapshot Stats);

/// <summary>
/// Read-only real-time feed for the console. The console itself is authenticated; the hub is
/// anonymous because a server-side Blazor client cannot forward the browser cookie to its own
/// SignalR connection. Bind the admin endpoint to localhost or a private network only.
/// </summary>
[AllowAnonymous]
public sealed class StatsHub : Hub
{
}

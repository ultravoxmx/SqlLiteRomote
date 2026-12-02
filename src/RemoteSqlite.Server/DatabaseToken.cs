namespace RemoteSqlite.Server;

public enum DatabaseTokenPermission
{
    ReadOnly,
    ReadWrite,
    Schema
}

public sealed class DatabaseTokenInfo
{
    public string Id { get; set; } = string.Empty;

    public string DatabasePath { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public DatabaseTokenPermission Permission { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? ExpiresAtUtc { get; set; }

    public DateTimeOffset? RevokedAtUtc { get; set; }
}

public sealed record DatabaseTokenMatch(
    string DatabasePath,
    DatabaseTokenPermission Permission);

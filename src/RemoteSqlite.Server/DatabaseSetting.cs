namespace RemoteSqlite.Server;

/// <summary>Persisted properties of a single database.</summary>
public sealed class DatabaseSetting
{
    /// <summary>Opaque id used in URLs; the full path is never exposed client-side.</summary>
    public string Id { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public bool ParallelSelect { get; set; } = true;

    public bool IsRunning { get; set; } = true;

    public DatabaseSetting Clone() => new()
    {
        Id = Id,
        Path = Path,
        DisplayName = DisplayName,
        ParallelSelect = ParallelSelect,
        IsRunning = IsRunning
    };
}

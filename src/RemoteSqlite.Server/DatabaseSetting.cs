namespace RemoteSqlite.Server;

/// <summary>Persisted properties of a single database.</summary>
public sealed class DatabaseSetting
{
    public string Path { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public bool ParallelSelect { get; set; } = true;

    public bool IsRunning { get; set; } = true;

    public DatabaseSetting Clone() => new()
    {
        Path = Path,
        DisplayName = DisplayName,
        ParallelSelect = ParallelSelect,
        IsRunning = IsRunning
    };
}

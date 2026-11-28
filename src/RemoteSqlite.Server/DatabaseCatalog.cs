namespace RemoteSqlite.Server;

/// <summary>
/// Builds the list of databases shown in the console: files in the configured directory,
/// databases already present in the system database and databases with a live manager.
/// </summary>
public sealed class DatabaseCatalog
{
    private static readonly string[] Extensions = { ".db", ".db3", ".sqlite", ".sqlite3" };

    private readonly ServerOptions _options;
    private readonly ISettingsStore _settings;
    private readonly WriteQueueRegistry _queues;

    public DatabaseCatalog(ServerOptions options, ISettingsStore settings, WriteQueueRegistry queues)
    {
        _options = options;
        _settings = settings;
        _queues = queues;
    }

    public IReadOnlyList<string> ListPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string systemPath = Path.GetFullPath(_options.SystemDatabasePath);

        if (Directory.Exists(_options.DatabaseDirectory))
        {
            foreach (string file in Directory.EnumerateFiles(_options.DatabaseDirectory))
            {
                if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                string full = Path.GetFullPath(file);
                if (!string.Equals(full, systemPath, StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(full);
                }
            }
        }

        foreach (DatabaseSetting setting in _settings.GetDatabases())
        {
            string full = Path.GetFullPath(setting.Path);
            if (!string.Equals(full, systemPath, StringComparison.OrdinalIgnoreCase))
            {
                paths.Add(full);
            }
        }

        foreach (DatabaseManager manager in _queues.GetAll())
        {
            paths.Add(manager.DatabasePath);
        }

        return paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

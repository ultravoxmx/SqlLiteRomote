namespace RemoteSqlite.Server;

public sealed class ServerOptions
{
    public string BindAddress { get; set; } = "0.0.0.0";

    public int Port { get; set; } = 5555;

    public bool EnableNamedPipes { get; set; } = true;

    public string PipeName { get; set; } = "remotesqlite";

    public string DatabaseDirectory { get; set; } = Directory.GetCurrentDirectory();

    public string SystemDatabasePath { get; set; } =
        Path.Combine(AppContext.BaseDirectory, "remotesqlite-system.db");

    public string? Token { get; set; }

    public int QueueTimeoutSeconds { get; set; } = 30;

    public int TransactionTimeoutSeconds { get; set; } = 60;

    public int RowBlockSize { get; set; } = 256;

    public int MaxCachedResponses { get; set; } = 256;

    public int ManagerIdleTimeoutSeconds { get; set; } = 600;

    public static ServerOptions FromConfiguration(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        Microsoft.Extensions.Configuration.IConfigurationSection section = configuration.GetSection("RemoteSqlite");
        var options = new ServerOptions();

        options.BindAddress = section["BindAddress"] ?? options.BindAddress;
        options.DatabaseDirectory = section["DatabaseDirectory"] ?? options.DatabaseDirectory;
        string? systemPath = section["SystemDatabasePath"];
        if (!string.IsNullOrWhiteSpace(systemPath))
        {
            options.SystemDatabasePath = systemPath;
        }

        string? token = section["Token"];
        options.Token = string.IsNullOrEmpty(token) ? null : token;
        options.PipeName = section["PipeName"] ?? options.PipeName;
        ReadInt(section["Port"], value => options.Port = value);
        ReadBool(section["EnableNamedPipes"], value => options.EnableNamedPipes = value);
        ReadInt(section["QueueTimeoutSeconds"], value => options.QueueTimeoutSeconds = value);
        ReadInt(section["TransactionTimeoutSeconds"], value => options.TransactionTimeoutSeconds = value);
        ReadInt(section["RowBlockSize"], value => options.RowBlockSize = value);
        ReadInt(section["MaxCachedResponses"], value => options.MaxCachedResponses = value);
        ReadInt(section["ManagerIdleTimeoutSeconds"], value => options.ManagerIdleTimeoutSeconds = value);

        Validate(options);
        return options;
    }

    public static void Validate(ServerOptions options)
    {
        if (options.Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(options.Port), "Port must be between 1 and 65535.");
        }

        if (options.EnableNamedPipes && string.IsNullOrWhiteSpace(options.PipeName))
        {
            throw new ArgumentException("PipeName is required when named pipes are enabled.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.SystemDatabasePath))
        {
            throw new ArgumentException("SystemDatabasePath is required.", nameof(options));
        }

        if (options.RowBlockSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options.RowBlockSize), "RowBlockSize must be positive.");
        }

        if (options.QueueTimeoutSeconds < 1 || options.TransactionTimeoutSeconds < 1 || options.MaxCachedResponses < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Timeouts must be positive and MaxCachedResponses non-negative.");
        }

        if (options.ManagerIdleTimeoutSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options.ManagerIdleTimeoutSeconds),
                "ManagerIdleTimeoutSeconds must be positive.");
        }
    }

    public string ResolveDatabasePath(string database)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);

        string path = Path.IsPathRooted(database)
            ? database
            : Path.Combine(DatabaseDirectory, database);

        return Path.GetFullPath(path);
    }

    private static void ReadInt(string? text, Action<int> assign)
    {
        if (int.TryParse(text, out int value))
        {
            assign(value);
        }
    }

    private static void ReadBool(string? text, Action<bool> assign)
    {
        if (bool.TryParse(text, out bool value))
        {
            assign(value);
        }
    }
}

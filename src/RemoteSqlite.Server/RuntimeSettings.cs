namespace RemoteSqlite.Server;

/// <summary>Settings that can be changed without restarting the service.</summary>
public sealed class RuntimeSettings
{
    public int QueueTimeoutSeconds { get; set; } = 30;

    public int TransactionTimeoutSeconds { get; set; } = 60;

    public int RowBlockSize { get; set; } = 256;

    public int MaxCachedResponses { get; set; } = 256;

    public int ManagerIdleTimeoutSeconds { get; set; } = 600;

    public static RuntimeSettings FromServerOptions(ServerOptions options) => new()
    {
        QueueTimeoutSeconds = options.QueueTimeoutSeconds,
        TransactionTimeoutSeconds = options.TransactionTimeoutSeconds,
        RowBlockSize = options.RowBlockSize,
        MaxCachedResponses = options.MaxCachedResponses,
        ManagerIdleTimeoutSeconds = options.ManagerIdleTimeoutSeconds
    };

    public void ApplyTo(ServerOptions options)
    {
        options.QueueTimeoutSeconds = QueueTimeoutSeconds;
        options.TransactionTimeoutSeconds = TransactionTimeoutSeconds;
        options.RowBlockSize = RowBlockSize;
        options.MaxCachedResponses = MaxCachedResponses;
        options.ManagerIdleTimeoutSeconds = ManagerIdleTimeoutSeconds;
    }

    public RuntimeSettings Clone() => new()
    {
        QueueTimeoutSeconds = QueueTimeoutSeconds,
        TransactionTimeoutSeconds = TransactionTimeoutSeconds,
        RowBlockSize = RowBlockSize,
        MaxCachedResponses = MaxCachedResponses,
        ManagerIdleTimeoutSeconds = ManagerIdleTimeoutSeconds
    };

    public void Validate()
    {
        if (QueueTimeoutSeconds < 1 || TransactionTimeoutSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(RuntimeSettings), "Timeouts must be positive.");
        }

        if (RowBlockSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(RowBlockSize), "RowBlockSize must be positive.");
        }

        if (MaxCachedResponses < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxCachedResponses),
                "MaxCachedResponses cannot be negative.");
        }

        if (ManagerIdleTimeoutSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(ManagerIdleTimeoutSeconds),
                "ManagerIdleTimeoutSeconds must be positive.");
        }
    }
}

using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace RemoteSqlite;

public sealed class RemoteSqliteCommand : DbCommand
{
    private readonly RemoteSqliteParameterCollection _parameters = new();
    private string _commandText = string.Empty;
    private int _commandTimeout = 30;
    private CommandType _commandType = CommandType.Text;
    private UpdateRowSource _updatedRowSource = UpdateRowSource.Both;
    private RemoteSqliteConnection? _connection;
    private RemoteSqliteTransaction? _transaction;

    public new RemoteSqliteConnection? Connection
    {
        get => _connection;
        set => _connection = value;
    }

    public new RemoteSqliteTransaction? Transaction
    {
        get => _transaction;
        set => _transaction = value;
    }

    public new RemoteSqliteParameterCollection Parameters => _parameters;

    [AllowNull]
    public override string CommandText
    {
        get => _commandText;
        set => _commandText = value ?? string.Empty;
    }

    public override int CommandTimeout
    {
        get => _commandTimeout;
        set => _commandTimeout = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public override CommandType CommandType
    {
        get => _commandType;
        set
        {
            if (value != CommandType.Text)
            {
                throw new NotSupportedException("Only CommandType.Text is supported by RemoteSqlite.");
            }

            _commandType = value;
        }
    }

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource
    {
        get => _updatedRowSource;
        set => _updatedRowSource = value;
    }

    protected override DbConnection? DbConnection
    {
        get => _connection;
        set => _connection = (RemoteSqliteConnection?)value;
    }

    protected override DbParameterCollection DbParameterCollection => _parameters;

    protected override DbTransaction? DbTransaction
    {
        get => _transaction;
        set => _transaction = (RemoteSqliteTransaction?)value;
    }

    protected override DbParameter CreateDbParameter() => new RemoteSqliteParameter();

    public override void Prepare()
    {
        // SQLite prepares statements on execution; nothing to do here.
    }

    public override void Cancel()
    {
        // Server-side cancellation is not part of the minimum protocol version.
    }

    public override int ExecuteNonQuery()
    {
        using CancellationTokenSource timeout = CreateTimeoutSource(CancellationToken.None);
        return GetConnection().ExecuteNonQueryAsync(this, timeout.Token).GetAwaiter().GetResult();
    }

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CreateTimeoutSource(cancellationToken);
        return await GetConnection().ExecuteNonQueryAsync(this, timeout.Token).ConfigureAwait(false);
    }

    public override object? ExecuteScalar()
    {
        using CancellationTokenSource timeout = CreateTimeoutSource(CancellationToken.None);
        return GetConnection().ExecuteScalarAsync(this, timeout.Token).GetAwaiter().GetResult();
    }

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CreateTimeoutSource(cancellationToken);
        return await GetConnection().ExecuteScalarAsync(this, timeout.Token).ConfigureAwait(false);
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        using CancellationTokenSource timeout = CreateTimeoutSource(CancellationToken.None);
        return GetConnection().ExecuteReaderAsync(this, behavior, timeout.Token).GetAwaiter().GetResult();
    }

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(
        CommandBehavior behavior,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CreateTimeoutSource(cancellationToken);
        return await GetConnection().ExecuteReaderAsync(this, behavior, timeout.Token).ConfigureAwait(false);
    }

    private RemoteSqliteConnection GetConnection() => _connection
        ?? throw new InvalidOperationException("The command has no connection.");

    private CancellationTokenSource CreateTimeoutSource(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_commandTimeout > 0)
        {
            source.CancelAfter(TimeSpan.FromSeconds(_commandTimeout));
        }

        return source;
    }
}

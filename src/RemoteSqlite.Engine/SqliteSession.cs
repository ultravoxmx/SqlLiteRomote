using System.Data;
using Microsoft.Data.Sqlite;
using RemoteSqlite.Protocol;

namespace RemoteSqlite.Engine;

/// <summary>
/// Executes commands on a real Microsoft.Data.Sqlite connection. Used by the server for
/// remote sessions and by the provider itself when the local transport is selected.
/// The only difference is where this code runs; the behaviour is identical.
/// </summary>
public sealed class SqliteSession : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private SqliteTransaction? _transaction;
    private bool _disposed;

    private SqliteSession(SqliteConnection connection)
    {
        _connection = connection;
    }

    public bool HasActiveTransaction => _transaction is not null;

    public static async Task<SqliteSession> OpenAsync(
        string sqliteConnectionString,
        int busyTimeoutMilliseconds = 0,
        CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(sqliteConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            if (busyTimeoutMilliseconds > 0)
            {
                await using SqliteCommand pragma = connection.CreateCommand();
                pragma.CommandText = $"PRAGMA busy_timeout={busyTimeoutMilliseconds};";
                await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new SqliteSession(connection);
    }

    /// <summary>
    /// Runs one <see cref="ExecuteRequest"/> and produces exactly the same response messages
    /// that the server sends over the wire for that request.
    /// </summary>
    public async Task<IReadOnlyList<ProtocolMessage>> ExecuteAsync(
        ExecuteRequest request,
        int rowBlockSize,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = request.Sql;
        command.Transaction = _transaction;

        foreach (ParameterData parameterData in request.Parameters)
        {
            SqliteParameter parameter = command.CreateParameter();
            parameter.ParameterName = parameterData.Name;
            parameter.Value = parameterData.Value.ToObject();
            if (TryGetSqliteType(parameterData.Value.Kind, out SqliteType sqliteType))
            {
                parameter.SqliteType = sqliteType;
            }

            command.Parameters.Add(parameter);
        }

        switch (request.ExecutionKind)
        {
            case ExecutionKind.NonQuery:
            {
                int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                return new ProtocolMessage[]
                {
                    new NonQueryResponse { RequestId = request.RequestId, AffectedRows = affected }
                };
            }

            case ExecutionKind.Scalar:
            {
                object? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return new ProtocolMessage[]
                {
                    new ScalarResponse { RequestId = request.RequestId, Value = ValueData.Create(value) }
                };
            }

            case ExecutionKind.Reader:
            {
                await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                var responses = new List<ProtocolMessage>();

                var columns = new List<ColumnInfo>(reader.FieldCount);
                for (int index = 0; index < reader.FieldCount; index++)
                {
                    Type fieldType = reader.GetFieldType(index);
                    columns.Add(new ColumnInfo
                    {
                        Name = reader.GetName(index),
                        DataTypeName = fieldType.Name,
                        ClrTypeName = fieldType.AssemblyQualifiedName ?? fieldType.FullName ?? typeof(object).FullName!
                    });
                }

                responses.Add(new SchemaResponse { RequestId = request.RequestId, Columns = columns });

                int blockSize = rowBlockSize > 0 ? rowBlockSize : 256;
                var rows = new List<List<ValueData>>(blockSize);
                int rowCount = 0;
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var values = new List<ValueData>(reader.FieldCount);
                    for (int index = 0; index < reader.FieldCount; index++)
                    {
                        values.Add(ValueData.Create(reader.IsDBNull(index) ? null : reader.GetValue(index)));
                    }

                    rows.Add(values);
                    rowCount++;

                    if (rows.Count >= blockSize)
                    {
                        responses.Add(new RowBlockResponse { RequestId = request.RequestId, Rows = rows });
                        rows = new List<List<ValueData>>(blockSize);
                    }
                }

                if (rows.Count > 0)
                {
                    responses.Add(new RowBlockResponse { RequestId = request.RequestId, Rows = rows });
                }

                responses.Add(new EndOfDataResponse { RequestId = request.RequestId, RowCount = rowCount });
                return responses;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(request.ExecutionKind), "Unknown execution kind.");
        }
    }

    public void BeginTransaction(IsolationLevel isolationLevel)
    {
        if (_transaction is not null)
        {
            throw new InvalidOperationException("This session already has an active transaction.");
        }

        IsolationLevel level = isolationLevel == IsolationLevel.ReadUncommitted
            ? IsolationLevel.ReadUncommitted
            : IsolationLevel.Serializable;
        _transaction = _connection.BeginTransaction(level);
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        SqliteTransaction transaction = _transaction
            ?? throw new InvalidOperationException("This session has no active transaction.");
        try
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        SqliteTransaction? transaction = _transaction;
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
    }

    private static bool TryGetSqliteType(ValueKind kind, out SqliteType type)
    {
        switch (kind)
        {
            case ValueKind.Integer:
            case ValueKind.Boolean:
                type = SqliteType.Integer;
                return true;
            case ValueKind.Real:
                type = SqliteType.Real;
                return true;
            case ValueKind.Blob:
                type = SqliteType.Blob;
                return true;
            case ValueKind.Text:
            case ValueKind.DateTime:
                type = SqliteType.Text;
                return true;
            default:
                type = SqliteType.Text;
                return false;
        }
    }
}

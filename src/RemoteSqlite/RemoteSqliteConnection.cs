using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.Sqlite;
using RemoteSqlite.Engine;
using RemoteSqlite.Protocol;
using RemoteSqlite.Transport;

namespace RemoteSqlite;

/// <summary>
/// ADO.NET connection to a SQLite file. Depending on the connection string the file is
/// opened directly (local mode) or through a RemoteSqlite server over TCP / named pipe.
/// </summary>
public sealed class RemoteSqliteConnection : DbConnection
{
    private const int LocalRowBlockSize = 256;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _connectionString = string.Empty;
    private ConnectionState _state = ConnectionState.Closed;
    private RemoteSqliteConnectionStringBuilder? _settings;
    private IRemoteSqliteTransport? _transport;
    private SqliteSession? _localSession;
    private readonly Queue<ProtocolMessage> _localResponses = new();
    private RemoteSqliteDataReader? _activeReader;
    private bool _readerGateHeld;
    private RemoteSqliteTransaction? _transaction;
    private bool _disposed;

    [AllowNull]
    public override string ConnectionString
    {
        get => _connectionString;
        set
        {
            if (_state != ConnectionState.Closed)
            {
                throw new InvalidOperationException("The connection string cannot be changed while the connection is open.");
            }

            _connectionString = value ?? string.Empty;
        }
    }

    public override string Database => _settings?.Database ?? string.Empty;

    public override string DataSource
    {
        get
        {
            if (_settings is null)
            {
                return string.Empty;
            }

            if (_settings.IsLocal)
            {
                return _settings.Database;
            }

            return _settings.Kind == RemoteSqliteTransportKind.Pipe
                ? $"\\\\{_settings.Server}\\pipe\\{_settings.PipeName}"
                : $"{_settings.Server}:{_settings.Port}";
        }
    }

    /// <summary>True when the connection opens the SQLite file directly, without a server.</summary>
    public bool IsLocal => RemoteSqliteConnectionStringBuilder.Parse(_connectionString).IsLocal;

    /// <summary>File path used by the local transport; empty for TCP and named pipe.</summary>
    public string LocalDatabasePath =>
        IsLocal ? RemoteSqliteConnectionStringBuilder.Parse(_connectionString).Database : string.Empty;

    public RemoteSqliteTransportKind TransportKind =>
        RemoteSqliteConnectionStringBuilder.Parse(_connectionString).Kind;

    public override string ServerVersion => "1.0";

    public override ConnectionState State => _state;

    public override int ConnectionTimeout => _settings?.ConnectTimeout ?? 5;

    internal RemoteSqliteTransaction? CurrentTransaction => _transaction;

    public override void Open() => OpenAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task OpenAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state == ConnectionState.Open)
        {
            return;
        }

        RemoteSqliteConnectionStringBuilder settings = RemoteSqliteConnectionStringBuilder.Parse(_connectionString);
        if (string.IsNullOrWhiteSpace(settings.Database))
        {
            throw new InvalidOperationException("The connection string must contain a Database value.");
        }

        _settings = settings;
        _state = ConnectionState.Connecting;

        try
        {
            if (settings.IsLocal)
            {
                // No socket, no server: the shared engine opens the file directly.
                _localSession = await SqliteSession.OpenAsync(
                    settings.SqliteConnectionString,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                _state = ConnectionState.Open;
                return;
            }

            IRemoteSqliteTransport transport = settings.Kind == RemoteSqliteTransportKind.Pipe
                ? new NamedPipeTransport()
                : new TcpTransport();

            await transport.OpenAsync(
                new RemoteTransportOptions(
                    settings.Server,
                    settings.Port,
                    settings.PipeName,
                    TimeSpan.FromSeconds(settings.ConnectTimeout)),
                cancellationToken).ConfigureAwait(false);

            _transport = transport;

            var request = new OpenSessionRequest
            {
                RequestId = NewRequestId(),
                Database = settings.Database,
                User = settings.User,
                Password = settings.Password,
                Token = settings.Token
            };

            await SendRequestAsync<OpenSessionResponse>(request, cancellationToken).ConfigureAwait(false);
            _state = ConnectionState.Open;
        }
        catch
        {
            if (_localSession is not null)
            {
                await _localSession.DisposeAsync().ConfigureAwait(false);
                _localSession = null;
            }

            if (_transport is not null)
            {
                await _transport.DisposeAsync().ConfigureAwait(false);
                _transport = null;
            }

            _state = ConnectionState.Closed;
            throw;
        }
    }

    public override void Close() => CloseAsync().GetAwaiter().GetResult();

    public override async Task CloseAsync()
    {
        if (_state == ConnectionState.Closed)
        {
            return;
        }

        if (_activeReader is { IsClosed: false })
        {
            await _activeReader.CloseAsync().ConfigureAwait(false);
        }

        if (_localSession is not null)
        {
            await _localSession.DisposeAsync().ConfigureAwait(false);
            _localSession = null;
            _localResponses.Clear();
            _state = ConnectionState.Closed;
            _transaction = null;
            return;
        }

        if (_transport is null)
        {
            _state = ConnectionState.Closed;
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await SendRequestAsync<OkResponse>(
                new CloseSessionRequest { RequestId = NewRequestId() },
                timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not ObjectDisposedException)
        {
            // Best effort: the server also closes the session when the channel drops.
        }

        await _transport.DisposeAsync().ConfigureAwait(false);
        _transport = null;
        _state = ConnectionState.Closed;
        _transaction = null;
    }

    public override void ChangeDatabase(string databaseName) =>
        throw new NotSupportedException("Changing the database of an open RemoteSqlite connection is not supported.");

    public new RemoteSqliteCommand CreateCommand() => (RemoteSqliteCommand)base.CreateCommand();

    protected override DbCommand CreateDbCommand() => new RemoteSqliteCommand { Connection = this };

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        BeginTransactionAsync(isolationLevel, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public new async ValueTask<DbTransaction> BeginTransactionAsync(
        IsolationLevel isolationLevel,
        CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        EnsureNoActiveReader();
        if (_transaction is not null)
        {
            throw new InvalidOperationException("This connection already has an active transaction.");
        }

        var response = await SendRequestAsync<TransactionStartedResponse>(
            new BeginTransactionRequest { RequestId = NewRequestId(), IsolationLevel = isolationLevel },
            cancellationToken).ConfigureAwait(false);

        _transaction = new RemoteSqliteTransaction(this, response.TransactionId, isolationLevel);
        return _transaction;
    }

    internal async Task CommitTransactionAsync(RemoteSqliteTransaction transaction, CancellationToken cancellationToken)
    {
        EnsureCurrentTransaction(transaction);
        try
        {
            await SendRequestAsync<OkResponse>(
                new CommitTransactionRequest { RequestId = NewRequestId(), TransactionId = transaction.TransactionId },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _transaction = null;
        }
    }

    internal async Task RollbackTransactionAsync(RemoteSqliteTransaction transaction, CancellationToken cancellationToken)
    {
        EnsureCurrentTransaction(transaction);
        try
        {
            await SendRequestAsync<OkResponse>(
                new RollbackTransactionRequest { RequestId = NewRequestId(), TransactionId = transaction.TransactionId },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _transaction = null;
        }
    }

    internal async Task<int> ExecuteNonQueryAsync(RemoteSqliteCommand command, CancellationToken cancellationToken)
    {
        EnsureOpen();
        EnsureNoActiveReader();
        ExecuteRequest request = CreateExecuteRequest(command, ExecutionKind.NonQuery);
        NonQueryResponse response = await SendRequestAsync<NonQueryResponse>(request, cancellationToken).ConfigureAwait(false);
        return response.AffectedRows;
    }

    internal async Task<object?> ExecuteScalarAsync(RemoteSqliteCommand command, CancellationToken cancellationToken)
    {
        EnsureOpen();
        EnsureNoActiveReader();
        ExecuteRequest request = CreateExecuteRequest(command, ExecutionKind.Scalar);
        ScalarResponse response = await SendRequestAsync<ScalarResponse>(request, cancellationToken).ConfigureAwait(false);
        return response.Value.ToObject();
    }

    internal async Task<RemoteSqliteDataReader> ExecuteReaderAsync(
        RemoteSqliteCommand command,
        CommandBehavior behavior,
        CancellationToken cancellationToken)
    {
        EnsureOpen();
        EnsureNoActiveReader();

        if (_localSession is not null)
        {
            SchemaResponse localSchema = await SendRequestAsync<SchemaResponse>(
                CreateExecuteRequest(command, ExecutionKind.Reader),
                cancellationToken).ConfigureAwait(false);

            var localReader = new RemoteSqliteDataReader(
                this, command, localSchema.Columns, command.CommandTimeout, behavior);
            _activeReader = localReader;
            return localReader;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Stream stream = GetStream();
            await MessageFraming.WriteAsync(stream, CreateExecuteRequest(command, ExecutionKind.Reader), cancellationToken)
                .ConfigureAwait(false);

            ProtocolMessage? message = await MessageFraming.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
            SchemaResponse schema = ExtractResponse<SchemaResponse>(message);

            var reader = new RemoteSqliteDataReader(this, command, schema.Columns, command.CommandTimeout, behavior);
            _activeReader = reader;
            _readerGateHeld = true;
            return reader;
        }
        catch
        {
            if (_readerGateHeld)
            {
                _readerGateHeld = false;
            }

            _gate.Release();
            throw;
        }
    }

    internal async Task<ProtocolMessage> ReadForActiveReaderAsync(
        RemoteSqliteDataReader reader,
        CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(_activeReader, reader))
        {
            throw new InvalidOperationException("The reader is not the active reader of this connection.");
        }

        if (_localSession is not null)
        {
            if (_localResponses.Count == 0)
            {
                throw new RemoteSqliteException("No more local result messages are available.");
            }

            ProtocolMessage local = _localResponses.Dequeue();
            EnsureCompatible(local);
            return local;
        }

        ProtocolMessage? message = await MessageFraming.ReadAsync(GetStream(), cancellationToken).ConfigureAwait(false);
        if (message is null)
        {
            throw new RemoteSqliteException("The server closed the connection while reading results.");
        }

        EnsureCompatible(message);
        return message;
    }

    internal void ReleaseReader(RemoteSqliteDataReader reader)
    {
        if (!ReferenceEquals(_activeReader, reader))
        {
            return;
        }

        _activeReader = null;
        if (_localSession is not null)
        {
            _localResponses.Clear();
        }

        if (_readerGateHeld)
        {
            _readerGateHeld = false;
            _gate.Release();
        }
    }

    private ExecuteRequest CreateExecuteRequest(RemoteSqliteCommand command, ExecutionKind executionKind)
    {
        if (string.IsNullOrWhiteSpace(command.CommandText))
        {
            throw new InvalidOperationException("CommandText is empty.");
        }

        if (command.CommandType != CommandType.Text)
        {
            throw new NotSupportedException("Only CommandType.Text is supported by RemoteSqlite.");
        }

        var request = new ExecuteRequest
        {
            RequestId = NewRequestId(),
            Sql = command.CommandText,
            ExecutionKind = executionKind,
            TransactionId = command.Transaction?.TransactionId ?? _transaction?.TransactionId
        };

        foreach (RemoteSqliteParameter parameter in command.Parameters)
        {
            request.Parameters.Add(new ParameterData
            {
                Name = parameter.ParameterName,
                Value = ValueData.Create(parameter.Value),
                DbType = parameter.DbType == DbType.Object ? null : parameter.DbType.ToString()
            });
        }

        return request;
    }

    private async Task<TResponse> SendRequestAsync<TResponse>(ProtocolMessage request, CancellationToken cancellationToken)
        where TResponse : ProtocolMessage
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_localSession is not null)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                IReadOnlyList<ProtocolMessage> responses =
                    await DispatchLocalAsync(request, cancellationToken).ConfigureAwait(false);
                foreach (ProtocolMessage response in responses)
                {
                    _localResponses.Enqueue(response);
                }

                return ExtractResponse<TResponse>(_localResponses.Dequeue());
            }
            finally
            {
                _gate.Release();
            }
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Stream stream = GetStream();
            await MessageFraming.WriteAsync(stream, request, cancellationToken).ConfigureAwait(false);
            ProtocolMessage? message = await MessageFraming.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
            return ExtractResponse<TResponse>(message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Local mode produces the same response messages the server would send, but in-process.
    /// Exceptions are normalized to ErrorResponse so callers see RemoteSqliteException in both modes.
    /// </summary>
    private async Task<IReadOnlyList<ProtocolMessage>> DispatchLocalAsync(
        ProtocolMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            SqliteSession session = _localSession
                ?? throw new InvalidOperationException("The local SQLite session is not open.");

            switch (request)
            {
                case ExecuteRequest execute:
                    return await session.ExecuteAsync(execute, LocalRowBlockSize, cancellationToken).ConfigureAwait(false);

                case BeginTransactionRequest begin:
                    session.BeginTransaction(begin.IsolationLevel);
                    return new ProtocolMessage[]
                    {
                        new TransactionStartedResponse { RequestId = begin.RequestId, TransactionId = NewRequestId() }
                    };

                case CommitTransactionRequest commit:
                    await session.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return Ok(commit.RequestId, "Committed");

                case RollbackTransactionRequest rollback:
                    await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return Ok(rollback.RequestId, "Rolled back");

                case CloseSessionRequest close:
                    return Ok(close.RequestId, "Session closed");

                default:
                    throw new ProtocolException($"Unsupported local message '{request.GetType().Name}'.");
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not ObjectDisposedException)
        {
            var sqliteError = exception as SqliteException;
            return new ProtocolMessage[]
            {
                new ErrorResponse
                {
                    RequestId = request.RequestId,
                    Message = exception.Message,
                    SqliteErrorCode = sqliteError?.SqliteErrorCode.ToString(),
                    NativeErrorCode = sqliteError is null ? 0 : (int)sqliteError.SqliteErrorCode
                }
            };
        }
    }

    private static IReadOnlyList<ProtocolMessage> Ok(string requestId, string message) =>
        new ProtocolMessage[] { new OkResponse { RequestId = requestId, Message = message } };

    private Stream GetStream() => _transport?.Stream
        ?? throw new InvalidOperationException("The RemoteSqlite connection is not open.");

    private void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state != ConnectionState.Open)
        {
            throw new InvalidOperationException("The RemoteSqlite connection is not open.");
        }
    }

    private void EnsureNoActiveReader()
    {
        if (_activeReader is { IsClosed: false })
        {
            throw new InvalidOperationException("Close the active data reader before executing another command.");
        }
    }

    private void EnsureCurrentTransaction(RemoteSqliteTransaction transaction)
    {
        if (!ReferenceEquals(_transaction, transaction))
        {
            throw new InvalidOperationException("The transaction is not active on this connection.");
        }
    }

    private static void EnsureCompatible(ProtocolMessage message)
    {
        if (message.Version != ProtocolConstants.CurrentVersion)
        {
            throw new UnsupportedProtocolVersionException(message.Version);
        }

        if (message is ErrorResponse error)
        {
            throw new RemoteSqliteException(error.Message, error.SqliteErrorCode, error.NativeErrorCode);
        }
    }

    private static TResponse ExtractResponse<TResponse>(ProtocolMessage? message)
        where TResponse : ProtocolMessage
    {
        if (message is null)
        {
            throw new RemoteSqliteException("The server closed the connection before sending a response.");
        }

        EnsureCompatible(message);
        if (message is not TResponse response)
        {
            throw new ProtocolException($"Expected {typeof(TResponse).Name} but received {message.GetType().Name}.");
        }

        return response;
    }

    private static string NewRequestId() => Guid.NewGuid().ToString("N");

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            try
            {
                Close();
            }
            catch (Exception exception) when (exception is not ObjectDisposedException)
            {
                // Dispose must not throw; the server will clean up the session on disconnect.
            }

            _disposed = true;
            _gate.Dispose();
        }

        base.Dispose(disposing);
    }
}

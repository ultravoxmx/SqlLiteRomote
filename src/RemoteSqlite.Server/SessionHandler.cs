using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using RemoteSqlite.Engine;
using RemoteSqlite.Protocol;

namespace RemoteSqlite.Server;

/// <summary>
/// One task per accepted channel. Owns a shared SqliteSession for the lifetime of the
/// client session and handles the server concerns around it (queue, token, cache, timeout).
/// </summary>
public sealed class SessionHandler
{
    private readonly CountingStream _countingStream;
    private readonly Stream _stream;
    private readonly ServerOptions _options;
    private readonly WriteQueueRegistry _queues;
    private readonly IAdminUserStore? _tokens;
    private readonly ILogger _logger;

    private readonly Dictionary<string, CachedResponse> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _cacheOrder = new();

    private SqliteSession? _session;
    private WriterLease? _writerLease;
    private string? _transactionId;
    private string? _databasePath;
    private DatabaseManager? _manager;
    private DatabaseTokenPermission _permission = DatabaseTokenPermission.Schema;
    private CancellationTokenSource? _sessionCts;

    public SessionHandler(
        Stream stream,
        ServerOptions options,
        WriteQueueRegistry queues,
        IAdminUserStore? tokens,
        ILogger logger)
    {
        _countingStream = new CountingStream(stream);
        _stream = _countingStream;
        _options = options;
        _queues = queues;
        _tokens = tokens;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _sessionCts = sessionCts;

        try
        {
            ProtocolMessage? first = await MessageFraming.ReadAsync(_stream, sessionCts.Token).ConfigureAwait(false);
            if (first is not OpenSessionRequest open)
            {
                await SendErrorAsync("Expected an open_session message.", requestId: first?.RequestId ?? string.Empty,
                    sqliteErrorCode: null, nativeErrorCode: 0, sessionCts.Token).ConfigureAwait(false);
                return;
            }

            if (!await OpenSessionAsync(open, sessionCts.Token).ConfigureAwait(false))
            {
                return;
            }

            while (!sessionCts.IsCancellationRequested)
            {
                ProtocolMessage? message;
                try
                {
                    message = await MessageFraming.ReadAsync(_stream, sessionCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (sessionCts.IsCancellationRequested)
                {
                    break;
                }

                if (message is null)
                {
                    break;
                }

                ResetTransactionTimeout();
                await HandleMessageAsync(message, sessionCts.Token).ConfigureAwait(false);

                if (message is CloseSessionRequest)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Server shutdown: finally rolls back any transaction.
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "RemoteSqlite session failed");
            await TrySendErrorAsync(exception, requestId: string.Empty, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await CleanupAsync().ConfigureAwait(false);
            _sessionCts = null;
        }
    }

    private async Task<bool> OpenSessionAsync(OpenSessionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            bool masterToken = _options.Token is not null
                && TokensMatch(request.Token, _options.Token);
            DatabaseTokenMatch? databaseToken = null;

            if (!masterToken && !string.IsNullOrWhiteSpace(request.Token))
            {
                databaseToken = _tokens?.ResolveToken(request.Token);
                if (databaseToken is null)
                {
                    throw new UnauthorizedAccessException("Invalid authentication token.");
                }
            }

            if (!masterToken && _options.Token is not null && databaseToken is null)
            {
                throw new UnauthorizedAccessException("An authentication token is required.");
            }

            string requestedDatabase = databaseToken is not null
                ? databaseToken.DatabasePath
                : request.Database;

            if (databaseToken is not null
                && !string.IsNullOrWhiteSpace(request.Database)
                && !string.Equals(
                    Path.GetFullPath(_options.ResolveDatabasePath(request.Database)),
                    Path.GetFullPath(requestedDatabase),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException(
                    "The token is not valid for the requested database.");
            }

            _permission = databaseToken?.Permission ?? DatabaseTokenPermission.Schema;
            _databasePath = _options.ResolveDatabasePath(requestedDatabase);
            DatabaseManager manager = _queues.Get(_databasePath);
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                ForeignKeys = true,
                Pooling = false
            };

            // WAL is enabled once by the database manager; each session only needs its
            // own busy timeout.
            SqliteSession session = await SqliteSession.OpenAsync(
                builder.ToString(),
                _options.QueueTimeoutSeconds * 1000,
                cancellationToken).ConfigureAwait(false);

            _session = session;
            _manager = manager;
            _manager.BeginSession();
            _countingStream.Bind(_manager);

            await MessageFraming.WriteAsync(_stream, new OpenSessionResponse { RequestId = request.RequestId }, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not open RemoteSqlite session for {Database}", request.Database);
            await TrySendErrorAsync(exception, request.RequestId, CancellationToken.None).ConfigureAwait(false);
            return false;
        }
    }

    private async Task HandleMessageAsync(ProtocolMessage message, CancellationToken cancellationToken)
    {
        switch (message)
        {
            case ExecuteRequest execute:
                await HandleExecuteAsync(execute, cancellationToken).ConfigureAwait(false);
                break;

            case BeginTransactionRequest begin:
                await HandleBeginTransactionAsync(begin, cancellationToken).ConfigureAwait(false);
                break;

            case CommitTransactionRequest commit:
                await HandleCommitAsync(commit, cancellationToken).ConfigureAwait(false);
                break;

            case RollbackTransactionRequest rollback:
                await HandleRollbackAsync(rollback, cancellationToken).ConfigureAwait(false);
                break;

            case CloseSessionRequest close:
                await MessageFraming.WriteAsync(_stream,
                    new OkResponse { RequestId = close.RequestId, Message = "Session closed" }, cancellationToken)
                    .ConfigureAwait(false);
                break;

            default:
                await SendErrorAsync($"Unsupported message type '{message.GetType().Name}'.", message.RequestId,
                    null, 0, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task HandleExecuteAsync(ExecuteRequest request, CancellationToken cancellationToken)
    {
        // A stopped database rejects everything new, including replies served from the cache.
        // Requests already running are left alone. The error must not tear down the session.
        try
        {
            _manager?.EnsureRunning();
            EnsurePermission(SqlClassifier.Classify(request.Sql));
        }
        catch (Exception exception)
        {
            await TrySendErrorAsync(exception, request.RequestId, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_cache.TryGetValue(request.RequestId, out CachedResponse? cached))
        {
            foreach (ProtocolMessage response in cached.Messages)
            {
                await MessageFraming.WriteAsync(_stream, response, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        if (!string.IsNullOrEmpty(request.TransactionId) && request.TransactionId != _transactionId)
        {
            await SendErrorAsync("Unknown transaction id.", request.RequestId, null, 0, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        SqliteSession session = _session
            ?? throw new InvalidOperationException("The session has no open SQLite connection.");

        try
        {
            DatabaseManager manager = _manager
                ?? throw new InvalidOperationException("The session has no database manager.");
            bool isWrite = IsWriteSql(request.Sql);
            Func<Task<IReadOnlyList<ProtocolMessage>>> action =
                () => session.ExecuteAsync(request, _options.RowBlockSize, cancellationToken);

            IReadOnlyList<ProtocolMessage> responses;
            if (session.HasActiveTransaction)
            {
                // The session already owns the serialized slot through its writer lease.
                responses = await manager.ExecuteDirectAsync(isWrite, action).ConfigureAwait(false);
            }
            else
            {
                responses = await manager.ExecuteAsync(
                    isWrite,
                    action,
                    TimeSpan.FromSeconds(_options.QueueTimeoutSeconds),
                    cancellationToken).ConfigureAwait(false);
            }

            foreach (ProtocolMessage response in responses)
            {
                await MessageFraming.WriteAsync(_stream, response, cancellationToken).ConfigureAwait(false);
            }

            Cache(request.RequestId, responses);
        }
        catch (Exception exception)
        {
            await TrySendErrorAsync(exception, request.RequestId, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleBeginTransactionAsync(BeginTransactionRequest request, CancellationToken cancellationToken)
    {
        EnsurePermission(SqlOperation.Write);

        SqliteSession session = _session
            ?? throw new InvalidOperationException("The session has no open SQLite connection.");
        if (session.HasActiveTransaction)
        {
            throw new InvalidOperationException("This session already has an active transaction.");
        }

        DatabaseManager manager = _manager
            ?? throw new InvalidOperationException("The session has no database manager.");
        WriterLease lease = await manager.AcquireLeaseAsync(
            TimeSpan.FromSeconds(_options.QueueTimeoutSeconds), cancellationToken).ConfigureAwait(false);

        try
        {
            session.BeginTransaction(request.IsolationLevel);
            _writerLease = lease;
            _transactionId = Guid.NewGuid().ToString("N");
            ResetTransactionTimeout();

            await MessageFraming.WriteAsync(_stream, new TransactionStartedResponse
            {
                RequestId = request.RequestId,
                TransactionId = _transactionId
            }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private async Task HandleCommitAsync(CommitTransactionRequest request, CancellationToken cancellationToken)
    {
        EnsureTransaction(request.TransactionId);
        await _session!.CommitAsync(cancellationToken).ConfigureAwait(false);
        ReleaseTransaction();

        await MessageFraming.WriteAsync(_stream,
            new OkResponse { RequestId = request.RequestId, Message = "Committed" }, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task HandleRollbackAsync(RollbackTransactionRequest request, CancellationToken cancellationToken)
    {
        EnsureTransaction(request.TransactionId);
        await _session!.RollbackAsync(cancellationToken).ConfigureAwait(false);
        ReleaseTransaction();

        await MessageFraming.WriteAsync(_stream,
            new OkResponse { RequestId = request.RequestId, Message = "Rolled back" }, cancellationToken)
            .ConfigureAwait(false);
    }

    private void EnsureTransaction(string? transactionId)
    {
        if (_session?.HasActiveTransaction != true || transactionId != _transactionId)
        {
            throw new InvalidOperationException("No matching active transaction exists for this session.");
        }
    }

    private void ReleaseTransaction()
    {
        _writerLease?.Dispose();
        _writerLease = null;
        _transactionId = null;
    }

    private void ResetTransactionTimeout()
    {
        if (_session?.HasActiveTransaction == true)
        {
            _sessionCts?.CancelAfter(TimeSpan.FromSeconds(_options.TransactionTimeoutSeconds));
        }
    }

    private void Cache(string requestId, IReadOnlyList<ProtocolMessage> responses)
    {
        if (_options.MaxCachedResponses == 0)
        {
            return;
        }

        if (_cache.TryGetValue(requestId, out CachedResponse? existing))
        {
            _cacheOrder.Remove(existing.Node);
            _cache.Remove(requestId);
        }

        LinkedListNode<string> node = _cacheOrder.AddLast(requestId);
        _cache.Add(requestId, new CachedResponse(responses, node));

        while (_cacheOrder.Count > _options.MaxCachedResponses)
        {
            LinkedListNode<string> oldest = _cacheOrder.First!;
            _cache.Remove(oldest.Value);
            _cacheOrder.RemoveFirst();
        }
    }

    private async Task CleanupAsync()
    {
        _countingStream.Unbind();
        if (_manager is not null)
        {
            _manager.EndSession();
            _manager = null;
        }

        try
        {
            if (_session is not null)
            {
                await _session.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Transaction rollback during cleanup failed");
        }

        ReleaseTransaction();
        _session = null;
    }

    private async Task TrySendErrorAsync(Exception exception, string requestId, CancellationToken cancellationToken)
    {
        string? code = exception switch
        {
            SqliteException sqlite => sqlite.SqliteErrorCode.ToString(),
            DatabaseBusyException => "SQLITE_BUSY",
            DatabaseStoppedException stopped => stopped.ErrorCode,
            UnauthorizedAccessException => null,
            _ => null
        };

        int native = exception is SqliteException sqliteException ? (int)sqliteException.SqliteErrorCode : 0;
        try
        {
            await SendErrorAsync(exception.Message, requestId, code, native, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception sendException)
        {
            _logger.LogDebug(sendException, "Could not send error response to client");
        }
    }

    private async Task SendErrorAsync(
        string message,
        string requestId,
        string? sqliteErrorCode,
        int nativeErrorCode,
        CancellationToken cancellationToken)
    {
        await MessageFraming.WriteAsync(_stream, new ErrorResponse
        {
            RequestId = requestId,
            Message = message,
            SqliteErrorCode = sqliteErrorCode,
            NativeErrorCode = nativeErrorCode
        }, cancellationToken).ConfigureAwait(false);
    }

    private void EnsurePermission(SqlOperation operation)
    {
        bool allowed = _permission switch
        {
            DatabaseTokenPermission.ReadOnly => operation == SqlOperation.Read,
            DatabaseTokenPermission.ReadWrite => operation != SqlOperation.Schema,
            _ => true
        };

        if (!allowed)
        {
            throw new UnauthorizedAccessException(
                $"The token grants {_permission} access; {operation} operations are not allowed.");
        }
    }

    private static bool TokensMatch(string? provided, string expected)
    {
        byte[] providedBytes = Encoding.UTF8.GetBytes(provided ?? string.Empty);
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        return providedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }

    private static bool IsWriteSql(string sql)
    {
        string statement = sql.TrimStart();
        // WITH is treated conservatively as a write: a CTE can contain INSERT/UPDATE/DELETE.
        return !statement.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
            && !statement.StartsWith("EXPLAIN", StringComparison.OrdinalIgnoreCase)
            && !statement.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record CachedResponse(IReadOnlyList<ProtocolMessage> Messages, LinkedListNode<string> Node);
}

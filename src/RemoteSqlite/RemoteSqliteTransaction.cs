using System.Data;
using System.Data.Common;

namespace RemoteSqlite;

public sealed class RemoteSqliteTransaction : DbTransaction
{
    private readonly RemoteSqliteConnection _connection;
    private bool _completed;

    internal RemoteSqliteTransaction(RemoteSqliteConnection connection, string transactionId, IsolationLevel isolationLevel)
    {
        _connection = connection;
        TransactionId = transactionId;
        IsolationLevel = isolationLevel;
    }

    internal string TransactionId { get; }

    public new RemoteSqliteConnection Connection => _connection;

    protected override DbConnection? DbConnection => _connection;

    public override IsolationLevel IsolationLevel { get; }

    public override void Commit() => CommitAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        EnsureActive();
        await _connection.CommitTransactionAsync(this, cancellationToken).ConfigureAwait(false);
        _completed = true;
    }

    public override void Rollback() => RollbackAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_completed)
        {
            return;
        }

        await _connection.RollbackTransactionAsync(this, cancellationToken).ConfigureAwait(false);
        _completed = true;
    }

    private void EnsureActive()
    {
        if (_completed)
        {
            throw new InvalidOperationException("This transaction has already been committed.");
        }
    }
}

using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace RemoteSqlite.Server;

public sealed record DatabaseStatsSnapshot(
    long RequestsIn,
    long BytesIn,
    long BytesOut,
    int Queued,
    int Running,
    long Reads,
    long Writes,
    double AverageWaitMs,
    int ActiveSessions,
    bool IsRunning,
    bool ParallelSelect,
    long FileSizeBytes);

/// <summary>
/// Per-database gate. It owns the serialized work queue, the runtime flags and the counters.
/// Connections still belong to the client sessions; a transaction holds a lease on the gate.
/// </summary>
public sealed class DatabaseManager : ITrafficSink, IAsyncDisposable
{
    private readonly Channel<IQueueItem> _channel = Channel.CreateUnbounded<IQueueItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Task _worker;
    private TaskCompletionSource? _leaseReleased;

    private long _requestsIn;
    private long _bytesIn;
    private long _bytesOut;
    private int _queued;
    private int _running;
    private long _reads;
    private long _writes;
    private long _waitTotalMs;
    private long _waitSamples;
    private int _activeSessions;
    private int _leaseHeld;
    private long _lastActivityTicks = DateTime.UtcNow.Ticks;
    private volatile bool _parallelSelect = true;
    private volatile bool _isRunning = true;

    public DatabaseManager(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        Name = Path.GetFileName(DatabasePath);
        EnableWal(DatabasePath);
        _worker = Task.Run(WorkerLoopAsync);
    }

    public string DatabasePath { get; }

    public string Name { get; }

    public bool ParallelSelect
    {
        get => _parallelSelect;
        set
        {
            _parallelSelect = value;
            Touch();
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            _isRunning = value;
            Touch();
        }
    }

    public int ActiveSessions => Volatile.Read(ref _activeSessions);

    public bool HasLease => Volatile.Read(ref _leaseHeld) != 0;

    public DateTime LastActivityUtc => new(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc);

    public Task Completion => _worker;

    public void BeginSession()
    {
        Interlocked.Increment(ref _activeSessions);
        Touch();
    }

    public void EndSession()
    {
        Interlocked.Decrement(ref _activeSessions);
        Touch();
    }

    public void Touch() => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    public void AddTraffic(long bytesIn, long bytesOut)
    {
        if (bytesIn > 0)
        {
            Interlocked.Add(ref _bytesIn, bytesIn);
        }

        if (bytesOut > 0)
        {
            Interlocked.Add(ref _bytesOut, bytesOut);
        }

        Touch();
    }

    public void EnsureRunning()
    {
        if (!_isRunning)
        {
            throw new DatabaseStoppedException($"Database '{Name}' is stopped.");
        }
    }

    /// <summary>
    /// Executes a command, routing it through the queue when it is a write or when the
    /// database is in serialized mode. The parallel-select flag is sampled here, once, so
    /// changing it never interferes with requests already in flight.
    /// </summary>
    public async Task<TResult> ExecuteAsync<TResult>(
        bool isWrite,
        Func<Task<TResult>> action,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        EnsureRunning();
        Interlocked.Increment(ref _requestsIn);
        Touch();

        bool serialize = isWrite || !_parallelSelect;
        return serialize
            ? await EnqueueAsync(isWrite, action, timeout, cancellationToken).ConfigureAwait(false)
            : await ExecuteDirectCoreAsync(isWrite, action).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes without entering the queue. Used for commands that belong to a transaction:
    /// the session already owns the serialized slot through its writer lease.
    /// </summary>
    public async Task<TResult> ExecuteDirectAsync<TResult>(bool isWrite, Func<Task<TResult>> action)
    {
        EnsureRunning();
        Interlocked.Increment(ref _requestsIn);
        Touch();
        return await ExecuteDirectCoreAsync(isWrite, action).ConfigureAwait(false);
    }

    public async Task<WriterLease> AcquireLeaseAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        EnsureRunning();
        var item = new LeaseItem(this);
        if (!_channel.Writer.TryWrite(item))
        {
            EnsureRunning();
            throw new InvalidOperationException("The database manager has been closed.");
        }

        Interlocked.Increment(ref _queued);
        Touch();
        return await WaitAsync(item, timeout, cancellationToken).ConfigureAwait(false);
    }

    internal void ReleaseLease()
    {
        Interlocked.Exchange(ref _leaseHeld, 0);
        Touch();
        _leaseReleased?.TrySetResult();
    }

    internal void RecordWait(double milliseconds)
    {
        if (milliseconds < 0)
        {
            return;
        }

        Interlocked.Add(ref _waitTotalMs, (long)milliseconds);
        Interlocked.Increment(ref _waitSamples);
    }

    internal void CountOperation(bool isWrite)
    {
        if (isWrite)
        {
            Interlocked.Increment(ref _writes);
        }
        else
        {
            Interlocked.Increment(ref _reads);
        }
    }

    public DatabaseStatsSnapshot GetStats()
    {
        long fileSize = 0;
        try
        {
            var info = new FileInfo(DatabasePath);
            if (info.Exists)
            {
                fileSize = info.Length;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The file may disappear while the console is refreshing.
        }

        long samples = Interlocked.Read(ref _waitSamples);
        double average = samples == 0
            ? 0
            : (double)Interlocked.Read(ref _waitTotalMs) / samples;

        return new DatabaseStatsSnapshot(
            RequestsIn: Interlocked.Read(ref _requestsIn),
            BytesIn: Interlocked.Read(ref _bytesIn),
            BytesOut: Interlocked.Read(ref _bytesOut),
            Queued: Volatile.Read(ref _queued),
            Running: Volatile.Read(ref _running),
            Reads: Interlocked.Read(ref _reads),
            Writes: Interlocked.Read(ref _writes),
            AverageWaitMs: average,
            ActiveSessions: Volatile.Read(ref _activeSessions),
            IsRunning: _isRunning,
            ParallelSelect: _parallelSelect,
            FileSizeBytes: fileSize);
    }

    public async Task CloseAsync()
    {
        _channel.Writer.TryComplete();
        try
        {
            await _worker.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            // A lease may still be held by a session that is shutting down.
        }
    }

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    private async Task<TResult> ExecuteDirectCoreAsync<TResult>(bool isWrite, Func<Task<TResult>> action)
    {
        Interlocked.Increment(ref _running);
        CountOperation(isWrite);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
            Touch();
        }
    }

    private async Task<TResult> EnqueueAsync<TResult>(
        bool isWrite,
        Func<Task<TResult>> action,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var item = new WorkItem<TResult>(this, action, isWrite);
        if (!_channel.Writer.TryWrite(item))
        {
            EnsureRunning();
            throw new InvalidOperationException("The database manager has been closed.");
        }

        Interlocked.Increment(ref _queued);
        Touch();
        return await WaitAsync(item, timeout, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<TResult> WaitAsync<TResult>(
        QueueItem<TResult> item,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        try
        {
            return await item.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            item.Cancel();
            if (item.Task.IsCompletedSuccessfully)
            {
                return item.Task.Result;
            }

            throw new DatabaseBusyException("Database is busy: the request timed out while waiting for the write queue.");
        }
    }

    private async Task WorkerLoopAsync()
    {
        await foreach (IQueueItem item in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            Interlocked.Decrement(ref _queued);

            if (item.IsCancelled)
            {
                continue;
            }

            if (item is LeaseItem lease)
            {
                var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _leaseReleased = released;
                Interlocked.Exchange(ref _leaseHeld, 1);
                lease.RecordWait();
                lease.Complete(new WriterLease(this));
                await released.Task.ConfigureAwait(false);
                Interlocked.Exchange(ref _leaseHeld, 0);
                _leaseReleased = null;
                Touch();
                continue;
            }

            item.RecordWait();
            Interlocked.Increment(ref _running);
            item.CountOperation();
            try
            {
                await item.ExecuteAsync().ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
                Touch();
            }
        }
    }

    private static void EnableWal(string databasePath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        };

        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        command.ExecuteNonQuery();
    }

    private interface IQueueItem
    {
        bool IsCancelled { get; }

        void Cancel();

        void RecordWait();

        void CountOperation();

        Task ExecuteAsync();
    }

    private abstract class QueueItem<TResult> : IQueueItem
    {
        private readonly DatabaseManager _owner;
        private readonly long _enqueuedAt = Stopwatch.GetTimestamp();
        private readonly TaskCompletionSource<TResult> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected QueueItem(DatabaseManager owner)
        {
            _owner = owner;
        }

        public Task<TResult> Task => _completion.Task;

        public bool IsCancelled { get; private set; }

        public void Cancel() => IsCancelled = true;

        public void Complete(TResult result) => _completion.TrySetResult(result);

        public void Fail(Exception exception) => _completion.TrySetException(exception);

        public void RecordWait()
        {
            double elapsed = (Stopwatch.GetTimestamp() - _enqueuedAt) * 1000.0 / Stopwatch.Frequency;
            _owner.RecordWait(elapsed);
        }

        public abstract void CountOperation();

        public abstract Task ExecuteAsync();
    }

    private sealed class WorkItem<TResult> : QueueItem<TResult>
    {
        private readonly DatabaseManager _owner;
        private readonly Func<Task<TResult>> _action;
        private readonly bool _isWrite;

        public WorkItem(DatabaseManager owner, Func<Task<TResult>> action, bool isWrite) : base(owner)
        {
            _owner = owner;
            _action = action;
            _isWrite = isWrite;
        }

        public override void CountOperation() => _owner.CountOperation(_isWrite);

        public override async Task ExecuteAsync()
        {
            try
            {
                Complete(await _action().ConfigureAwait(false));
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }
    }

    private sealed class LeaseItem : QueueItem<WriterLease>
    {
        public LeaseItem(DatabaseManager owner) : base(owner)
        {
        }

        public override void CountOperation()
        {
        }

        public override Task ExecuteAsync() => System.Threading.Tasks.Task.CompletedTask;
    }
}

/// <summary>Owns the reserved writer slot until disposed.</summary>
public sealed class WriterLease : IDisposable
{
    private DatabaseManager? _owner;

    internal WriterLease(DatabaseManager owner)
    {
        _owner = owner;
    }

    public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleaseLease();
}

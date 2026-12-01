using System.Data;
using System.Data.Common;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteSqlite.Protocol;
using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class EndToEndTests : IAsyncLifetime
{
    private readonly string _directory;
    private readonly string _database;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ServerOptions _options;
    private readonly SqliteSettingsStore _settings;
    private readonly WriteQueueRegistry _queues;
    private readonly SettingsCoordinator _coordinator;
    private readonly RemoteSqliteListener _listener;

    public EndToEndTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "remotesqlite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _database = Path.Combine(_directory, "app.db");

        _options = new ServerOptions
        {
            BindAddress = "127.0.0.1",
            Port = 0,
            DatabaseDirectory = _directory
        };

        _settings = new SqliteSettingsStore(
            Path.Combine(_directory, "system.db"),
            RuntimeSettings.FromServerOptions(_options));
        _queues = new WriteQueueRegistry(
            TimeSpan.FromSeconds(_options.ManagerIdleTimeoutSeconds),
            _settings);
        _coordinator = new SettingsCoordinator(
            _settings,
            _options,
            _queues,
            NullLogger<SettingsCoordinator>.Instance);
        _listener = new RemoteSqliteListener(_options, _queues, null!, NullLoggerFactory.Instance);
    }

    private string ConnectionString =>
        $"Transport=tcp;Server=127.0.0.1;Port={_listener.BoundPort};Database={_database};ConnectTimeout=5";

    public async Task InitializeAsync()
    {
        await _coordinator.StartAsync(_shutdown.Token);
        await _listener.StartAsync(_shutdown.Token);
    }

    public async Task DisposeAsync()
    {
        await _shutdown.CancelAsync();
        await _listener.StopAsync(CancellationToken.None);
        await _coordinator.StopAsync(CancellationToken.None);
        _shutdown.Dispose();
        _queues.Dispose();
        _settings.Dispose();
        _coordinator.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task ExecutesNonQueryScalarAndReaderWithParametersAsync()
    {
        await using var connection = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await connection.OpenAsync();
        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.Equal(_database, connection.Database);

        await using (RemoteSqliteCommand create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE Items (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Payload BLOB, Score REAL);";
            Assert.Equal(0, await create.ExecuteNonQueryAsync());
        }

        await using (RemoteSqliteCommand insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO Items (Name, Payload, Score) VALUES ($name, $payload, $score);";
            insert.Parameters.AddWithValue("$name", "ciao");
            insert.Parameters.AddWithValue("$payload", new byte[] { 1, 2, 3 });
            insert.Parameters.AddWithValue("$score", 1.5d);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }

        await using (RemoteSqliteCommand count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM Items;";
            Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
        }

        await using (RemoteSqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT Id, Name, Payload, Score, NULL AS Missing FROM Items;";
            await using DbDataReader reader = await select.ExecuteReaderAsync();

            Assert.Equal(5, reader.FieldCount);
            Assert.Equal("Name", reader.GetName(1));
            Assert.True(await reader.ReadAsync());
            Assert.Equal("ciao", reader.GetString(1));
            Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])reader.GetValue(2));
            Assert.Equal(1.5d, reader.GetDouble(3));
            Assert.True(reader.IsDBNull(4));
            Assert.False(await reader.ReadAsync());
        }

        await connection.CloseAsync();
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public async Task TransactionRollbackIsSeenByAnotherConnectionAsync()
    {
        await using (var setup = new RemoteSqliteConnection { ConnectionString = ConnectionString })
        {
            await setup.OpenAsync();
            await using RemoteSqliteCommand create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE Logs (Message TEXT);";
            await create.ExecuteNonQueryAsync();
        }

        await using var writer = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await writer.OpenAsync();

        DbTransaction transaction = await writer.BeginTransactionAsync();
        await using (RemoteSqliteCommand insert = writer.CreateCommand())
        {
            insert.Transaction = (RemoteSqliteTransaction)transaction;
            insert.CommandText = "INSERT INTO Logs (Message) VALUES ('inside transaction');";
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }

        await using (var observer = new RemoteSqliteConnection { ConnectionString = ConnectionString })
        {
            await observer.OpenAsync();
            await using RemoteSqliteCommand count = observer.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM Logs;";
            Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
        }

        await transaction.RollbackAsync();

        await using (var observer = new RemoteSqliteConnection { ConnectionString = ConnectionString })
        {
            await observer.OpenAsync();
            await using RemoteSqliteCommand count = observer.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM Logs;";
            Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task TransactionCommitPersistsRowsAsync()
    {
        await using (var setup = new RemoteSqliteConnection { ConnectionString = ConnectionString })
        {
            await setup.OpenAsync();
            await using RemoteSqliteCommand create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE Logs (Message TEXT);";
            await create.ExecuteNonQueryAsync();
        }

        await using var connection = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await connection.OpenAsync();

        DbTransaction transaction = await connection.BeginTransactionAsync();
        await using (RemoteSqliteCommand insert = connection.CreateCommand())
        {
            insert.Transaction = (RemoteSqliteTransaction)transaction;
            insert.CommandText = "INSERT INTO Logs (Message) VALUES ('committed');";
            await insert.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();

        await using RemoteSqliteCommand count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM Logs;";
        Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task ServerDoesNotExecuteTheSameRequestIdTwiceAsync()
    {
        await using (var setup = new RemoteSqliteConnection { ConnectionString = ConnectionString })
        {
            await setup.OpenAsync();
            await using RemoteSqliteCommand create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE Counters (Value INTEGER);";
            await create.ExecuteNonQueryAsync();
        }

        using var client = new TcpClient("127.0.0.1", _listener.BoundPort);
        NetworkStream stream = client.GetStream();

        await MessageFraming.WriteAsync(stream, new OpenSessionRequest
        {
            RequestId = "open-dedup",
            Database = _database
        });
        Assert.IsType<OpenSessionResponse>(await MessageFraming.ReadAsync(stream));

        var insert = new ExecuteRequest
        {
            RequestId = "same-request-id",
            Sql = "INSERT INTO Counters (Value) VALUES (1);",
            ExecutionKind = ExecutionKind.NonQuery
        };

        await MessageFraming.WriteAsync(stream, insert);
        Assert.Equal(1, Assert.IsType<NonQueryResponse>(await MessageFraming.ReadAsync(stream)).AffectedRows);

        await MessageFraming.WriteAsync(stream, insert);
        Assert.Equal(1, Assert.IsType<NonQueryResponse>(await MessageFraming.ReadAsync(stream)).AffectedRows);

        await MessageFraming.WriteAsync(stream, new CloseSessionRequest { RequestId = "close-dedup" });
        Assert.IsType<OkResponse>(await MessageFraming.ReadAsync(stream));

        await using var observer = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await observer.OpenAsync();
        await using RemoteSqliteCommand count = observer.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM Counters;";
        Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task InvalidSqlReturnsRemoteSqliteExceptionAsync()
    {
        await using var connection = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await connection.OpenAsync();

        await using RemoteSqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM MissingTable;";

        RemoteSqliteException exception = await Assert.ThrowsAsync<RemoteSqliteException>(
            () => command.ExecuteReaderAsync());
        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
    }

    [Fact]
    public async Task StoppedDatabaseRejectsNewRequestsAndResumesAsync()
    {
        await using (var setup = new RemoteSqliteConnection { ConnectionString = ConnectionString })
        {
            await setup.OpenAsync();
            await using RemoteSqliteCommand create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE Items (Name TEXT);";
            await create.ExecuteNonQueryAsync();
        }

        DatabaseManager manager = _queues.Get(_database);
        manager.IsRunning = false;

        await using var connection = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await connection.OpenAsync();
        await using RemoteSqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Items;";

        RemoteSqliteException error = await Assert.ThrowsAsync<RemoteSqliteException>(
            () => command.ExecuteScalarAsync());
        Assert.Equal("DATABASE_STOPPED", error.SqliteErrorCode);

        manager.IsRunning = true;
        Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task SettingsFromSystemDatabaseChangeLiveBehaviourAsync()
    {
        _settings.UpdateSettings(settings => settings.RowBlockSize = 3);
        Assert.Equal(3, _options.RowBlockSize);

        _settings.UpdateDatabase(_database, setting => setting.ParallelSelect = false);
        DatabaseManager manager = _queues.Get(_database);
        Assert.False(manager.ParallelSelect);

        await using var connection = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await connection.OpenAsync();

        await using (RemoteSqliteCommand create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE Hot (Id INTEGER);";
            await create.ExecuteNonQueryAsync();
        }

        for (int index = 0; index < 7; index++)
        {
            await using RemoteSqliteCommand insert = connection.CreateCommand();
            insert.CommandText = $"INSERT INTO Hot (Id) VALUES ({index});";
            await insert.ExecuteNonQueryAsync();
        }

        await using (RemoteSqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT Id FROM Hot ORDER BY Id;";

            await using DbDataReader reader = await select.ExecuteReaderAsync();
            int rows = 0;
            while (await reader.ReadAsync())
            {
                Assert.Equal(rows, reader.GetInt32(0));
                rows++;
            }

            Assert.Equal(7, rows);
        }

        DatabaseStatsSnapshot stats = manager.GetStats();
        Assert.True(stats.Writes >= 8);
        Assert.True(stats.Reads >= 1);
    }

    [Fact]
    public async Task WorksOverNamedPipeAsync()
    {
        string pipeName = "rs-test-" + Guid.NewGuid().ToString("N");
        var options = new ServerOptions
        {
            BindAddress = "127.0.0.1",
            Port = 0,
            PipeName = pipeName,
            EnableNamedPipes = true,
            DatabaseDirectory = _directory
        };

        using var queues = new WriteQueueRegistry();
        var listener = new RemoteSqliteListener(options, queues, null!, NullLoggerFactory.Instance);
        using var shutdown = new CancellationTokenSource();
        await listener.StartAsync(shutdown.Token);

        try
        {
            string connectionString =
                $"Transport=pipe;Server=.;PipeName={pipeName};Database={_database};ConnectTimeout=5";

            await using var connection = new RemoteSqliteConnection { ConnectionString = connectionString };
            await connection.OpenAsync();

            await using (RemoteSqliteCommand create = connection.CreateCommand())
            {
                create.CommandText = "CREATE TABLE PipeData (Id INTEGER PRIMARY KEY, Value TEXT);";
                await create.ExecuteNonQueryAsync();
            }

            await using (RemoteSqliteCommand insert = connection.CreateCommand())
            {
                insert.CommandText = "INSERT INTO PipeData (Value) VALUES ($value);";
                insert.Parameters.AddWithValue("$value", "via named pipe");
                Assert.Equal(1, await insert.ExecuteNonQueryAsync());
            }

            await using (RemoteSqliteCommand select = connection.CreateCommand())
            {
                select.CommandText = "SELECT Value FROM PipeData;";
                await using DbDataReader reader = await select.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal("via named pipe", reader.GetString(0));
                Assert.False(await reader.ReadAsync());
            }

            await connection.CloseAsync();
        }
        finally
        {
            await shutdown.CancelAsync();
            await listener.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ReadsIsoDateStringAsDateTimeAsync()
    {
        var expected = new DateTime(2026, 11, 27, 12, 34, 56, DateTimeKind.Utc);

        await using var connection = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await connection.OpenAsync();

        await using (RemoteSqliteCommand create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE Dates (Id INTEGER PRIMARY KEY, WhenUtc TEXT);";
            await create.ExecuteNonQueryAsync();
        }

        await using (RemoteSqliteCommand insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO Dates (WhenUtc) VALUES ($when);";
            insert.Parameters.AddWithValue("$when", expected);
            await insert.ExecuteNonQueryAsync();
        }

        await using (RemoteSqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT WhenUtc FROM Dates;";
            await using DbDataReader reader = await select.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(expected, reader.GetFieldValue<DateTime>(0));
            Assert.Equal(expected, reader.GetDateTime(0));
        }
    }

    [Fact]
    public async Task ReaderCanBeClosedBeforeConsumingAllRowsAsync()
    {
        await using (var setup = new RemoteSqliteConnection { ConnectionString = ConnectionString })
        {
            await setup.OpenAsync();
            await using RemoteSqliteCommand create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE Numbers (Value INTEGER);";
            await create.ExecuteNonQueryAsync();

            await using RemoteSqliteCommand insert = setup.CreateCommand();
            insert.CommandText = "WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM n WHERE x < 1000) INSERT INTO Numbers SELECT x FROM n;";
            await insert.ExecuteNonQueryAsync();
        }

        await using var connection = new RemoteSqliteConnection { ConnectionString = ConnectionString };
        await connection.OpenAsync();

        await using (RemoteSqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT Value FROM Numbers;";
            await using DbDataReader reader = await select.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
        }

        await using RemoteSqliteCommand count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM Numbers;";
        Assert.Equal(1000L, Convert.ToInt64(await count.ExecuteScalarAsync()));
    }
}

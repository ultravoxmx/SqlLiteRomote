using System.Data;
using System.Data.Common;
using RemoteSqlite;

namespace RemoteSqlite.Tests;

public sealed class LocalModeTests : IDisposable
{
    private readonly string _directory;
    private readonly string _database;

    public LocalModeTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "remotesqlite-local-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _database = Path.Combine(_directory, "app.db");
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task BareFilePathOpensTheFileDirectlyAsync()
    {
        await using var connection = new RemoteSqliteConnection { ConnectionString = _database };
        await connection.OpenAsync();

        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.True(connection.IsLocal);
        Assert.Equal(RemoteSqliteTransportKind.Local, connection.TransportKind);
        Assert.Equal(_database, connection.DataSource);
        Assert.Equal(_database, connection.Database);
        Assert.True(File.Exists(_database));

        await using (RemoteSqliteCommand create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE Items (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL);";
            Assert.Equal(0, await create.ExecuteNonQueryAsync());
        }

        await using (RemoteSqliteCommand insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO Items (Name) VALUES ($name);";
            insert.Parameters.AddWithValue("$name", "locale");
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }

        await using (RemoteSqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT Id, Name FROM Items;";
            await using DbDataReader reader = await select.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1L, reader.GetInt64(0));
            Assert.Equal("locale", reader.GetString(1));
            Assert.False(await reader.ReadAsync());
        }

        await connection.CloseAsync();
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public async Task ExplicitLocalTransportIgnoresUnreachableServerAddressAsync()
    {
        string connectionString =
            $"Transport=Local;Server=host.invalid;Port=1;Data Source={_database}";
        await using var connection = new RemoteSqliteConnection { ConnectionString = connectionString };
        await connection.OpenAsync();

        await using RemoteSqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 42;";
        Assert.Equal(42L, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task ParametersAndTypesRoundTripAsync()
    {
        await using var connection = new RemoteSqliteConnection { ConnectionString = _database };
        await connection.OpenAsync();

        await using (RemoteSqliteCommand create = connection.CreateCommand())
        {
            create.CommandText =
                "CREATE TABLE Types (Id INTEGER PRIMARY KEY, Name TEXT, Payload BLOB, Score REAL, Flag INTEGER, Note TEXT, WhenUtc TEXT);";
            await create.ExecuteNonQueryAsync();
        }

        var expectedDate = new DateTime(2026, 11, 28, 10, 30, 0, DateTimeKind.Utc);
        await using (RemoteSqliteCommand insert = connection.CreateCommand())
        {
            insert.CommandText =
                "INSERT INTO Types (Name, Payload, Score, Flag, Note, WhenUtc) VALUES ($name, $payload, $score, $flag, $note, $when);";
            insert.Parameters.AddWithValue("$name", "tipi");
            insert.Parameters.AddWithValue("$payload", new byte[] { 4, 5, 6 });
            insert.Parameters.AddWithValue("$score", 2.75d);
            insert.Parameters.AddWithValue("$flag", true);
            insert.Parameters.AddWithValue("$note", DBNull.Value);
            insert.Parameters.AddWithValue("$when", expectedDate);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }

        await using (RemoteSqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT Name, Payload, Score, Flag, Note, WhenUtc FROM Types;";
            await using DbDataReader reader = await select.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("tipi", reader.GetString(0));
            Assert.Equal(new byte[] { 4, 5, 6 }, (byte[])reader.GetValue(1));
            Assert.Equal(2.75d, reader.GetDouble(2));
            Assert.True(reader.GetFieldValue<bool>(3));
            Assert.True(reader.IsDBNull(4));
            Assert.Equal(expectedDate, reader.GetFieldValue<DateTime>(5));
            Assert.False(await reader.ReadAsync());
        }
    }

    [Fact]
    public async Task TransactionsCommitAndRollbackAsync()
    {
        await using (var setup = new RemoteSqliteConnection { ConnectionString = _database })
        {
            await setup.OpenAsync();
            await using RemoteSqliteCommand create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE Logs (Message TEXT);";
            await create.ExecuteNonQueryAsync();
        }

        async Task<long> CountAsync()
        {
            await using var observer = new RemoteSqliteConnection { ConnectionString = _database };
            await observer.OpenAsync();
            await using RemoteSqliteCommand count = observer.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM Logs;";
            return Convert.ToInt64(await count.ExecuteScalarAsync());
        }

        await using var connection = new RemoteSqliteConnection { ConnectionString = _database };
        await connection.OpenAsync();

        await using (DbTransaction transaction = await connection.BeginTransactionAsync())
        {
            await using RemoteSqliteCommand insert = connection.CreateCommand();
            insert.Transaction = (RemoteSqliteTransaction)transaction;
            insert.CommandText = "INSERT INTO Logs (Message) VALUES ('annullato');";
            await insert.ExecuteNonQueryAsync();
            Assert.Equal(0L, await CountAsync());
            await transaction.RollbackAsync();
        }

        Assert.Equal(0L, await CountAsync());

        await using (DbTransaction transaction = await connection.BeginTransactionAsync())
        {
            await using RemoteSqliteCommand insert = connection.CreateCommand();
            insert.Transaction = (RemoteSqliteTransaction)transaction;
            insert.CommandText = "INSERT INTO Logs (Message) VALUES ('confermato');";
            await insert.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }

        Assert.Equal(1L, await CountAsync());
    }

    [Fact]
    public async Task ClosingReaderEarlyLeavesConnectionUsableAsync()
    {
        await using (var setup = new RemoteSqliteConnection { ConnectionString = _database })
        {
            await setup.OpenAsync();
            await using RemoteSqliteCommand create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE Numbers (Value INTEGER);";
            await create.ExecuteNonQueryAsync();
            create.CommandText =
                "WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM n WHERE x < 100) INSERT INTO Numbers SELECT x FROM n;";
            await create.ExecuteNonQueryAsync();
        }

        await using var connection = new RemoteSqliteConnection { ConnectionString = _database };
        await connection.OpenAsync();

        await using (RemoteSqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT Value FROM Numbers;";
            await using DbDataReader reader = await select.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
        }

        await using RemoteSqliteCommand count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM Numbers;";
        Assert.Equal(100L, Convert.ToInt64(await count.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task CanceledTokenAndSqlErrorsBehaveLikeRemoteModeAsync()
    {
        await using var connection = new RemoteSqliteConnection { ConnectionString = _database };
        await connection.OpenAsync();

        await using (RemoteSqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 1;";
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => command.ExecuteScalarAsync(cancellation.Token));
        }

        await using (RemoteSqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT * FROM MissingTable;";
            RemoteSqliteException error = await Assert.ThrowsAsync<RemoteSqliteException>(
                () => command.ExecuteScalarAsync());
            Assert.False(string.IsNullOrWhiteSpace(error.Message));
        }
    }
}

using System.Data;
using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteSqlite;
using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class DatabaseTokenIntegrationTests
{
    [Fact]
    public async Task SchemaTokenWithoutDatabaseNameCanCreateAndReadAsync()
    {
        await using var fixture = new TokenFixture();
        await fixture.StartAsync();
        string token = fixture.Store.CreateToken(fixture.DatabasePath, "schema", DatabaseTokenPermission.Schema);
        await using var connection = fixture.CreateConnection(token);

        await connection.OpenAsync();
        Assert.Equal(ConnectionState.Open, connection.State);

        await using (RemoteSqliteCommand create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE Items (Id INTEGER PRIMARY KEY, Name TEXT);";
            Assert.Equal(0, await create.ExecuteNonQueryAsync());
        }

        await using (RemoteSqliteCommand insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO Items (Name) VALUES ($name);";
            insert.Parameters.AddWithValue("$name", "token");
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }

        await using (RemoteSqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT Name FROM Items;";
            object? value = await select.ExecuteScalarAsync();
            Assert.Equal("token", value);
        }
    }

    [Fact]
    public async Task ReadOnlyTokenRejectsWritesAndTransactionsAsync()
    {
        await using var fixture = new TokenFixture();
        await fixture.StartAsync();
        string writeToken = fixture.Store.CreateToken(fixture.DatabasePath, "writer", DatabaseTokenPermission.Schema);
        string readToken = fixture.Store.CreateToken(fixture.DatabasePath, "reader", DatabaseTokenPermission.ReadOnly);

        await using (var setup = fixture.CreateConnection(writeToken))
        {
            await setup.OpenAsync();
            await using RemoteSqliteCommand create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE Items (Id INTEGER PRIMARY KEY, Name TEXT);";
            await create.ExecuteNonQueryAsync();
        }

        await using var connection = fixture.CreateConnection(readToken);
        await connection.OpenAsync();

        await using (RemoteSqliteCommand insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO Items (Name) VALUES ('nope');";
            RemoteSqliteException error = await Assert.ThrowsAsync<RemoteSqliteException>(
                () => insert.ExecuteNonQueryAsync());
            Assert.Contains("ReadOnly", error.Message, StringComparison.Ordinal);
        }

        RemoteSqliteException transactionError = await Assert.ThrowsAsync<RemoteSqliteException>(
            async () => { await connection.BeginTransactionAsync(); });
        Assert.Contains("ReadOnly", transactionError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExpiredAndRevokedTokensAreRejectedAsync()
    {
        await using var fixture = new TokenFixture();
        await fixture.StartAsync();
        string expired = fixture.Store.CreateToken(
            fixture.DatabasePath, "expired", DatabaseTokenPermission.ReadOnly,
            DateTimeOffset.UtcNow.AddMinutes(-1));
        string revoked = fixture.Store.CreateToken(fixture.DatabasePath, "revoked", DatabaseTokenPermission.ReadOnly);
        fixture.Store.RevokeToken(Assert.Single(fixture.Store.ListTokens(fixture.DatabasePath),
            token => token.Name == "revoked").Id);

        await using var expiredConnection = fixture.CreateConnection(expired);
        RemoteSqliteException expiredError = await Assert.ThrowsAsync<RemoteSqliteException>(
            () => expiredConnection.OpenAsync());
        Assert.Contains("Invalid authentication token", expiredError.Message, StringComparison.Ordinal);

        await using var revokedConnection = fixture.CreateConnection(revoked);
        RemoteSqliteException revokedError = await Assert.ThrowsAsync<RemoteSqliteException>(
            () => revokedConnection.OpenAsync());
        Assert.Contains("Invalid authentication token", revokedError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TokenRejectsADifferentDatabaseNameAsync()
    {
        await using var fixture = new TokenFixture();
        await fixture.StartAsync();
        string token = fixture.Store.CreateToken(fixture.DatabasePath, "schema", DatabaseTokenPermission.Schema);
        string connectionString =
            $"Transport=tcp;Server=127.0.0.1;Port={fixture.Listener.BoundPort};"
            + $"Database=other.db;Token={token};ConnectTimeout=5";

        await using var connection = new RemoteSqliteConnection { ConnectionString = connectionString };
        RemoteSqliteException error = await Assert.ThrowsAsync<RemoteSqliteException>(
            () => connection.OpenAsync());
        Assert.Contains("not valid for the requested database", error.Message, StringComparison.Ordinal);
    }

    private sealed class TokenFixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _shutdown = new();

        public TokenFixture()
        {
            Directory = Path.Combine(Path.GetTempPath(), "rs-token-integration-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            DatabasePath = Path.Combine(Directory, "app.db");
            File.WriteAllBytes(DatabasePath, Array.Empty<byte>());

            Options = new ServerOptions
            {
                BindAddress = "127.0.0.1",
                Port = 0,
                DatabaseDirectory = Directory
            };

            Store = new SqliteSettingsStore(Path.Combine(Directory, "system.db"), new RuntimeSettings());
            Queues = new WriteQueueRegistry(TimeSpan.FromSeconds(30));
            Listener = new RemoteSqliteListener(Options, Queues, Store, NullLoggerFactory.Instance);
        }

        public string Directory { get; }

        public string DatabasePath { get; }

        public ServerOptions Options { get; }

        public SqliteSettingsStore Store { get; }

        public WriteQueueRegistry Queues { get; }

        public RemoteSqliteListener Listener { get; }

        public Task StartAsync() => Listener.StartAsync(_shutdown.Token);

        public RemoteSqliteConnection CreateConnection(string token, string? database = null)
        {
            string databasePart = database is null ? string.Empty : $"Database={database};";
            return new RemoteSqliteConnection
            {
                ConnectionString =
                    $"Transport=tcp;Server=127.0.0.1;Port={Listener.BoundPort};"
                    + $"{databasePart}Token={token};ConnectTimeout=5"
            };
        }

        public async ValueTask DisposeAsync()
        {
            await _shutdown.CancelAsync();
            await Listener.StopAsync(CancellationToken.None);
            Queues.Dispose();
            Store.Dispose();
            _shutdown.Dispose();
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
    }
}

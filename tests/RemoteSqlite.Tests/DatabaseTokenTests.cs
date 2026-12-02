using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class DatabaseTokenTests : IDisposable
{
    private readonly string _directory;

    public DatabaseTokenTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "rs-tokens-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void TokenResolvesToDatabaseAndPermission()
    {
        string system = Path.Combine(_directory, "system.db");
        string database = Path.Combine(_directory, "app.db");

        using var store = new SqliteSettingsStore(system, new RuntimeSettings());
        string token = store.CreateToken(database, "client", DatabaseTokenPermission.ReadOnly);

        Assert.StartsWith("rs_", token, StringComparison.Ordinal);
        DatabaseTokenMatch? match = store.ResolveToken(token);
        Assert.NotNull(match);
        Assert.Equal(Path.GetFullPath(database), match.DatabasePath);
        Assert.Equal(DatabaseTokenPermission.ReadOnly, match.Permission);

        Assert.Null(store.ResolveToken("rs_invalid"));
    }

    [Fact]
    public void TokenIsStoredOnlyAsHash()
    {
        string system = Path.Combine(_directory, "system.db");
        string database = Path.Combine(_directory, "app.db");

        string token;
        using (var store = new SqliteSettingsStore(system, new RuntimeSettings()))
        {
            token = store.CreateToken(database, "client", DatabaseTokenPermission.ReadWrite);
        }

        string raw = File.ReadAllText(system);
        Assert.DoesNotContain(token, raw);
    }

    [Fact]
    public void RevokedTokenNoLongerResolves()
    {
        string system = Path.Combine(_directory, "system.db");
        string database = Path.Combine(_directory, "app.db");

        using var store = new SqliteSettingsStore(system, new RuntimeSettings());
        string token = store.CreateToken(database, "client", DatabaseTokenPermission.Schema);
        DatabaseTokenInfo info = Assert.Single(store.ListTokens(database));

        store.RevokeToken(info.Id);

        Assert.Null(store.ResolveToken(token));
        Assert.NotNull(Assert.Single(store.ListTokens(database)).RevokedAtUtc);
    }

    [Fact]
    public void ExpiredTokenNoLongerResolves()
    {
        string system = Path.Combine(_directory, "system.db");
        string database = Path.Combine(_directory, "app.db");

        using var store = new SqliteSettingsStore(system, new RuntimeSettings());
        string expired = store.CreateToken(
            database, "expired", DatabaseTokenPermission.ReadOnly, DateTimeOffset.UtcNow.AddMinutes(-1));
        string valid = store.CreateToken(
            database, "valid", DatabaseTokenPermission.ReadWrite, DateTimeOffset.UtcNow.AddDays(1));

        Assert.Null(store.ResolveToken(expired));
        Assert.NotNull(store.ResolveToken(valid));
        DatabaseTokenInfo expiredInfo = Assert.Single(
            store.ListTokens(database), token => token.Name == "expired");
        Assert.NotNull(expiredInfo.ExpiresAtUtc);
    }

    [Theory]
    [InlineData("SELECT * FROM Items", SqlOperation.Read)]
    [InlineData("  explain select * from Items", SqlOperation.Read)]
    [InlineData("PRAGMA table_info(Items)", SqlOperation.Read)]
    [InlineData("INSERT INTO Items VALUES (1)", SqlOperation.Write)]
    [InlineData("UPDATE Items SET Value = 2", SqlOperation.Write)]
    [InlineData("DELETE FROM Items", SqlOperation.Write)]
    [InlineData("CREATE TABLE Items (Id INTEGER)", SqlOperation.Schema)]
    [InlineData("ALTER TABLE Items ADD COLUMN Name TEXT", SqlOperation.Schema)]
    [InlineData("DROP TABLE Items", SqlOperation.Schema)]
    [InlineData("WITH n(x) AS (SELECT 1) INSERT INTO Items SELECT x FROM n", SqlOperation.Write)]
    [InlineData("WITH n(x) AS (SELECT 1) SELECT * FROM n", SqlOperation.Read)]
    public void ClassifiesSqlStatements(string sql, SqlOperation expected)
    {
        Assert.Equal(expected, SqlClassifier.Classify(sql));
    }
}

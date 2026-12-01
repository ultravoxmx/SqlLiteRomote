using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class DatabaseCatalogTests : IDisposable
{
    private readonly string _directory;

    public DatabaseCatalogTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "remotesqlite-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Catalog_lists_database_files_and_stored_paths_without_the_system_database()
    {
        string local = Path.Combine(_directory, "app.db");
        string other = Path.Combine(_directory, "notes.sqlite");
        File.WriteAllText(local, string.Empty);
        File.WriteAllText(other, string.Empty);

        string systemPath = Path.Combine(_directory, "remotesqlite-system.db");
        File.WriteAllText(systemPath, string.Empty);
        File.WriteAllText(Path.Combine(_directory, "readme.txt"), string.Empty);

        using var store = new SqliteSettingsStore(systemPath, new RuntimeSettings());
        string external = Path.Combine(_directory, "external.db");
        store.GetOrCreateDatabase(external);

        var options = new ServerOptions
        {
            DatabaseDirectory = _directory,
            SystemDatabasePath = systemPath
        };

        using var queues = new WriteQueueRegistry();
        var catalog = new DatabaseCatalog(options, store, store, queues);

        IReadOnlyList<string> paths = catalog.ListPaths();

        Assert.Equal(3, paths.Count);
        Assert.Contains(local, paths);
        Assert.Contains(other, paths);
        Assert.Contains(external, paths);
        Assert.DoesNotContain(systemPath, paths);
    }
}

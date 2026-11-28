using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class SqliteSettingsStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _path;

    public SqliteSettingsStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "remotesqlite-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "system.db");
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Settings_are_persisted_and_notifications_raised()
    {
        using var store = new SqliteSettingsStore(_path, new RuntimeSettings { QueueTimeoutSeconds = 30 });
        RuntimeSettings? notified = null;
        store.SettingsChanged += (_, settings) => notified = settings;

        Assert.Equal(30, store.GetSettings().QueueTimeoutSeconds);

        store.UpdateSettings(settings => settings.QueueTimeoutSeconds = 7);

        Assert.Equal(7, store.GetSettings().QueueTimeoutSeconds);
        Assert.Equal(7, notified?.QueueTimeoutSeconds);

        using var reopened = new SqliteSettingsStore(_path, new RuntimeSettings());
        Assert.Equal(7, reopened.GetSettings().QueueTimeoutSeconds);
    }

    [Fact]
    public void Database_properties_are_persisted()
    {
        string database = Path.Combine(_directory, "app.db");
        using var store = new SqliteSettingsStore(_path, new RuntimeSettings());
        DatabaseSetting? notified = null;
        store.DatabaseChanged += (_, setting) => notified = setting;

        DatabaseSetting created = store.GetOrCreateDatabase(database, "Applicazione");
        Assert.Equal("Applicazione", created.DisplayName);
        Assert.True(created.ParallelSelect);
        Assert.True(created.IsRunning);

        store.UpdateDatabase(database, setting =>
        {
            setting.ParallelSelect = false;
            setting.IsRunning = false;
        });

        Assert.False(notified?.ParallelSelect);
        Assert.False(notified?.IsRunning);

        using var reopened = new SqliteSettingsStore(_path, new RuntimeSettings());
        DatabaseSetting? persisted = reopened.GetDatabase(database);
        Assert.NotNull(persisted);
        Assert.Equal("Applicazione", persisted.DisplayName);
        Assert.False(persisted.ParallelSelect);
        Assert.False(persisted.IsRunning);
        Assert.Single(reopened.GetDatabases());
    }

    [Fact]
    public void Admin_credentials_are_hashed_and_seeded_only_once()
    {
        var store = new SqliteSettingsStore(_path, new RuntimeSettings());

        Assert.False(store.ValidateCredentials("admin", "wrong"));

        store.EnsureSeeded("admin", "Secret123!");
        Assert.True(store.ValidateCredentials("admin", "Secret123!"));
        Assert.True(store.ValidateCredentials("ADMIN", "Secret123!"));
        Assert.False(store.ValidateCredentials("admin", "another"));

        store.EnsureSeeded("admin", "Different123!");
        Assert.True(store.ValidateCredentials("admin", "Secret123!"));
        Assert.False(store.ValidateCredentials("admin", "Different123!"));

        var reopened = new SqliteSettingsStore(_path, new RuntimeSettings());
        Assert.True(reopened.ValidateCredentials("admin", "Secret123!"));
        reopened.Dispose();
        store.Dispose();

        string raw = File.ReadAllText(_path);
        Assert.DoesNotContain("Secret123!", raw);
    }

    [Fact]
    public void Invalid_settings_are_rejected_without_changing_the_stored_values()
    {
        using var store = new SqliteSettingsStore(_path, new RuntimeSettings { RowBlockSize = 256 });

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            store.UpdateSettings(settings => settings.RowBlockSize = 0));

        Assert.Equal(256, store.GetSettings().RowBlockSize);
    }
}

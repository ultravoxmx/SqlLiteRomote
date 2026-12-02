namespace RemoteSqlite.Server;

public interface ISettingsStore
{
    event EventHandler<RuntimeSettings>? SettingsChanged;

    event EventHandler<DatabaseSetting>? DatabaseChanged;

    RuntimeSettings GetSettings();

    void UpdateSettings(Action<RuntimeSettings> update);

    IReadOnlyList<DatabaseSetting> GetDatabases();

    DatabaseSetting? GetDatabase(string path);

    DatabaseSetting? GetDatabaseById(string id);

    DatabaseSetting GetOrCreateDatabase(string path, string? displayName = null);

    void UpdateDatabase(string path, Action<DatabaseSetting> update);
}

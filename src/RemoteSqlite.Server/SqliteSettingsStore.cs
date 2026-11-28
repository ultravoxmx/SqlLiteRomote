using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace RemoteSqlite.Server;

/// <summary>
/// Small SQLite database holding the runtime settings and the per-database properties.
/// All access is serialized because a single SqliteConnection is kept open for the process.
/// </summary>
public sealed class SqliteSettingsStore : ISettingsStore, IAdminUserStore, IDisposable
{
    private readonly object _gate = new();
    private readonly PasswordHasher<AdminUser> _hasher =
        new(Options.Create(new PasswordHasherOptions()));
    private readonly SqliteConnection _connection;
    private RuntimeSettings _settings;

    public SqliteSettingsStore(string path, RuntimeSettings defaults)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(defaults);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        _connection.Open();

        EnsureSchema();
        _settings = LoadSettings() ?? defaults.Clone();
        _settings.Validate();
        SaveSettings(_settings);
    }

    public event EventHandler<RuntimeSettings>? SettingsChanged;

    public event EventHandler<DatabaseSetting>? DatabaseChanged;

    public RuntimeSettings GetSettings()
    {
        lock (_gate)
        {
            return _settings.Clone();
        }
    }

    public void UpdateSettings(Action<RuntimeSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        RuntimeSettings changed;
        lock (_gate)
        {
            changed = _settings.Clone();
            update(changed);
            changed.Validate();
            SaveSettings(changed);
            _settings = changed;
        }

        SettingsChanged?.Invoke(this, changed.Clone());
    }

    public IReadOnlyList<DatabaseSetting> GetDatabases()
    {
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "SELECT path, display_name, parallel_select, is_running FROM databases ORDER BY path;";

            using SqliteDataReader reader = command.ExecuteReader();
            var result = new List<DatabaseSetting>();
            while (reader.Read())
            {
                result.Add(ReadSetting(reader));
            }

            return result;
        }
    }

    public DatabaseSetting? GetDatabase(string path)
    {
        string key = Normalize(path);
        lock (_gate)
        {
            return Find(key);
        }
    }

    public DatabaseSetting GetOrCreateDatabase(string path, string? displayName = null)
    {
        string key = Normalize(path);
        lock (_gate)
        {
            DatabaseSetting? existing = Find(key);
            if (existing is not null)
            {
                return existing;
            }

            var created = new DatabaseSetting
            {
                Path = key,
                DisplayName = displayName ?? Path.GetFileName(key)
            };
            SaveDatabase(created);
            return created;
        }
    }

    public void UpdateDatabase(string path, Action<DatabaseSetting> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        string key = Normalize(path);

        DatabaseSetting changed;
        lock (_gate)
        {
            DatabaseSetting current = Find(key)
                ?? new DatabaseSetting { Path = key, DisplayName = Path.GetFileName(key) };
            changed = current.Clone();
            update(changed);
            changed.Path = key;
            SaveDatabase(changed);
        }

        DatabaseChanged?.Invoke(this, changed);
    }

    public bool ValidateCredentials(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            return false;
        }

        string name = username.Trim();
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT password_hash FROM admin_users WHERE username = $username;";
            command.Parameters.AddWithValue("$username", name);

            string? hash = command.ExecuteScalar() as string;
            if (hash is null)
            {
                return false;
            }

            var user = new AdminUser { UserName = name, PasswordHash = hash };
            PasswordVerificationResult result = _hasher.VerifyHashedPassword(user, hash, password);
            return result != PasswordVerificationResult.Failed;
        }
    }

    public void EnsureSeeded(string username, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrEmpty(password);

        string name = username.Trim();
        lock (_gate)
        {
            using (SqliteCommand count = _connection.CreateCommand())
            {
                count.CommandText = "SELECT COUNT(*) FROM admin_users;";
                if (Convert.ToInt64(count.ExecuteScalar()) > 0)
                {
                    return;
                }
            }

            var user = new AdminUser { UserName = name };
            string hash = _hasher.HashPassword(user, password);

            using SqliteCommand insert = _connection.CreateCommand();
            insert.CommandText =
                "INSERT INTO admin_users (username, password_hash) VALUES ($username, $hash);";
            insert.Parameters.AddWithValue("$username", name);
            insert.Parameters.AddWithValue("$hash", hash);
            insert.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        _connection.Dispose();
    }

    private void EnsureSchema()
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = @"
CREATE TABLE IF NOT EXISTS settings (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS databases (
    path TEXT PRIMARY KEY COLLATE NOCASE,
    display_name TEXT NOT NULL DEFAULT '',
    parallel_select INTEGER NOT NULL DEFAULT 1,
    is_running INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE IF NOT EXISTS admin_users (
    username TEXT PRIMARY KEY COLLATE NOCASE,
    password_hash TEXT NOT NULL
);";
        command.ExecuteNonQuery();
    }

    private RuntimeSettings? LoadSettings()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (SqliteCommand command = _connection.CreateCommand())
        {
            command.CommandText = "SELECT key, value FROM settings;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                values[reader.GetString(0)] = reader.GetString(1);
            }
        }

        if (values.Count == 0)
        {
            return null;
        }

        var settings = new RuntimeSettings();
        ReadInt(values, nameof(RuntimeSettings.QueueTimeoutSeconds), value => settings.QueueTimeoutSeconds = value);
        ReadInt(values, nameof(RuntimeSettings.TransactionTimeoutSeconds), value => settings.TransactionTimeoutSeconds = value);
        ReadInt(values, nameof(RuntimeSettings.RowBlockSize), value => settings.RowBlockSize = value);
        ReadInt(values, nameof(RuntimeSettings.MaxCachedResponses), value => settings.MaxCachedResponses = value);
        ReadInt(values, nameof(RuntimeSettings.ManagerIdleTimeoutSeconds), value => settings.ManagerIdleTimeoutSeconds = value);
        return settings;
    }

    private void SaveSettings(RuntimeSettings settings)
    {
        WriteSetting(nameof(RuntimeSettings.QueueTimeoutSeconds), settings.QueueTimeoutSeconds);
        WriteSetting(nameof(RuntimeSettings.TransactionTimeoutSeconds), settings.TransactionTimeoutSeconds);
        WriteSetting(nameof(RuntimeSettings.RowBlockSize), settings.RowBlockSize);
        WriteSetting(nameof(RuntimeSettings.MaxCachedResponses), settings.MaxCachedResponses);
        WriteSetting(nameof(RuntimeSettings.ManagerIdleTimeoutSeconds), settings.ManagerIdleTimeoutSeconds);
    }

    private void WriteSetting(string key, int value)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = @"
INSERT INTO settings (key, value) VALUES ($key, $value)
ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value.ToString(CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private DatabaseSetting? Find(string key)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "SELECT path, display_name, parallel_select, is_running FROM databases WHERE path = $path;";
        command.Parameters.AddWithValue("$path", key);

        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadSetting(reader) : null;
    }

    private void SaveDatabase(DatabaseSetting setting)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = @"
INSERT INTO databases (path, display_name, parallel_select, is_running)
VALUES ($path, $name, $parallel, $running)
ON CONFLICT(path) DO UPDATE SET
    display_name = excluded.display_name,
    parallel_select = excluded.parallel_select,
    is_running = excluded.is_running;";
        command.Parameters.AddWithValue("$path", setting.Path);
        command.Parameters.AddWithValue("$name", setting.DisplayName);
        command.Parameters.AddWithValue("$parallel", setting.ParallelSelect ? 1 : 0);
        command.Parameters.AddWithValue("$running", setting.IsRunning ? 1 : 0);
        command.ExecuteNonQuery();
    }

    private static DatabaseSetting ReadSetting(SqliteDataReader reader) => new()
    {
        Path = reader.GetString(0),
        DisplayName = reader.GetString(1),
        ParallelSelect = reader.GetInt32(2) != 0,
        IsRunning = reader.GetInt32(3) != 0
    };

    private static void ReadInt(
        Dictionary<string, string> values,
        string key,
        Action<int> assign)
    {
        if (values.TryGetValue(key, out string? text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            assign(value);
        }
    }

    private static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.GetFullPath(path);
    }
}

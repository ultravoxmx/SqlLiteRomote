using System.Globalization;
using System.Security.Cryptography;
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
    private readonly PasswordHasher<ConsoleUser> _hasher =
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
                "SELECT id, path, display_name, parallel_select, is_running FROM databases ORDER BY path;";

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

    public DatabaseSetting? GetDatabaseById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = @"
SELECT id, path, display_name, parallel_select, is_running
FROM databases WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);

            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() ? ReadSetting(reader) : null;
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
                Id = Guid.NewGuid().ToString("N"),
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
                ?? new DatabaseSetting
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Path = key,
                    DisplayName = Path.GetFileName(key)
                };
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

        ConsoleUser? user = GetUser(username);
        if (user is null || !user.IsActive)
        {
            return false;
        }

        PasswordVerificationResult result =
            _hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        return result != PasswordVerificationResult.Failed;
    }

    public ConsoleUser? GetUser(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = @"
SELECT username, password_hash, is_admin, is_active, max_databases
FROM admin_users WHERE username = $username;";
            command.Parameters.AddWithValue("$username", username.Trim());

            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() ? ReadUser(reader) : null;
        }
    }

    public IReadOnlyList<ConsoleUser> ListUsers()
    {
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = @"
SELECT username, password_hash, is_admin, is_active, max_databases
FROM admin_users ORDER BY username;";
            using SqliteDataReader reader = command.ExecuteReader();
            var users = new List<ConsoleUser>();
            while (reader.Read())
            {
                users.Add(ReadUser(reader));
            }

            return users;
        }
    }

    public void EnsureSeeded(string username, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrEmpty(password);

        string name = username.Trim();
        lock (_gate)
        {
            ConsoleUser? existing = GetUserCore(name);
            if (existing is null)
            {
                string hash = _hasher.HashPassword(new ConsoleUser { UserName = name }, password);
                using SqliteCommand insert = _connection.CreateCommand();
                insert.CommandText = @"
INSERT INTO admin_users (username, password_hash, is_admin, is_active, max_databases)
VALUES ($username, $hash, 1, 1, 3);";
                insert.Parameters.AddWithValue("$username", name);
                insert.Parameters.AddWithValue("$hash", hash);
                insert.ExecuteNonQuery();
                return;
            }

            if (!existing.IsAdmin)
            {
                using SqliteCommand update = _connection.CreateCommand();
                update.CommandText = "UPDATE admin_users SET is_admin = 1, is_active = 1 WHERE username = $username;";
                update.Parameters.AddWithValue("$username", name);
                update.ExecuteNonQuery();
            }
        }
    }

    public void CreateUser(string username, string password, int maxDatabases, bool isAdmin = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (maxDatabases < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDatabases));
        }

        string name = username.Trim();
        lock (_gate)
        {
            if (GetUserCore(name) is not null)
            {
                throw new InvalidOperationException($"User '{name}' already exists.");
            }

            string hash = _hasher.HashPassword(new ConsoleUser { UserName = name }, password);
            using SqliteCommand insert = _connection.CreateCommand();
            insert.CommandText = @"
INSERT INTO admin_users (username, password_hash, is_admin, is_active, max_databases)
VALUES ($username, $hash, $admin, 1, $max);";
            insert.Parameters.AddWithValue("$username", name);
            insert.Parameters.AddWithValue("$hash", hash);
            insert.Parameters.AddWithValue("$admin", isAdmin ? 1 : 0);
            insert.Parameters.AddWithValue("$max", maxDatabases);
            insert.ExecuteNonQuery();
        }
    }

    public void SetPassword(string username, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        lock (_gate)
        {
            ConsoleUser user = RequireUser(username);
            string hash = _hasher.HashPassword(user, password);
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "UPDATE admin_users SET password_hash = $hash WHERE username = $username;";
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$username", user.UserName);
            command.ExecuteNonQuery();
        }
    }

    public void SetActive(string username, bool active) =>
        UpdateUserFlag(username, "is_active", active);

    public void SetAdmin(string username, bool isAdmin) =>
        UpdateUserFlag(username, "is_admin", isAdmin);

    public void DeleteUser(string username)
    {
        lock (_gate)
        {
            ConsoleUser user = RequireUser(username);
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = @"
DELETE FROM user_databases WHERE username = $username;
DELETE FROM admin_users WHERE username = $username;";
            command.Parameters.AddWithValue("$username", user.UserName);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<string> GetDatabasePaths(string username)
    {
        lock (_gate)
        {
            string name = RequireUser(username).UserName;
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT path FROM user_databases WHERE username = $username ORDER BY path;";
            command.Parameters.AddWithValue("$username", name);

            using SqliteDataReader reader = command.ExecuteReader();
            var paths = new List<string>();
            while (reader.Read())
            {
                paths.Add(reader.GetString(0));
            }

            return paths;
        }
    }

    public void AssignDatabase(string username, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);

        lock (_gate)
        {
            ConsoleUser user = RequireUser(username);
            if (CountDatabasesCore(user.UserName) >= user.MaxDatabases)
            {
                throw new InvalidOperationException(
                    $"User '{user.UserName}' already has the maximum of {user.MaxDatabases} databases.");
            }

            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "INSERT OR IGNORE INTO user_databases (username, path) VALUES ($username, $path);";
            command.Parameters.AddWithValue("$username", user.UserName);
            command.Parameters.AddWithValue("$path", full);
            command.ExecuteNonQuery();
        }
    }

    public void UnassignDatabase(string username, string path)
    {
        lock (_gate)
        {
            string name = RequireUser(username).UserName;
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM user_databases WHERE username = $username AND path = $path;";
            command.Parameters.AddWithValue("$username", name);
            command.Parameters.AddWithValue("$path", Path.GetFullPath(path));
            command.ExecuteNonQuery();
        }
    }

    public int CountDatabases(string username)
    {
        lock (_gate)
        {
            return CountDatabasesCore(RequireUser(username).UserName);
        }
    }

    public IReadOnlyList<DatabaseTokenInfo> ListTokens(string databasePath)
    {
        string full = Path.GetFullPath(databasePath);
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = @"
SELECT id, path, name, permission, created_at, expires_at, revoked_at
FROM database_tokens WHERE path = $path ORDER BY created_at;";
            command.Parameters.AddWithValue("$path", full);

            using SqliteDataReader reader = command.ExecuteReader();
            var tokens = new List<DatabaseTokenInfo>();
            while (reader.Read())
            {
                tokens.Add(new DatabaseTokenInfo
                {
                    Id = reader.GetString(0),
                    DatabasePath = reader.GetString(1),
                    Name = reader.GetString(2),
                    Permission = Enum.Parse<DatabaseTokenPermission>(reader.GetString(3)),
                    CreatedAtUtc = DateTimeOffset.Parse(
                        reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    ExpiresAtUtc = reader.IsDBNull(5)
                        ? null
                        : DateTimeOffset.Parse(
                            reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    RevokedAtUtc = reader.IsDBNull(6)
                        ? null
                        : DateTimeOffset.Parse(
                            reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                });
            }

            return tokens;
        }
    }

    public string CreateToken(
        string databasePath,
        string name,
        DatabaseTokenPermission permission,
        DateTimeOffset? expiresAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        string full = Path.GetFullPath(databasePath);
        string plain = "rs_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        string hash = HashToken(plain);

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = @"
INSERT INTO database_tokens (id, path, name, token_hash, permission, created_at, expires_at, revoked_at)
VALUES ($id, $path, $name, $hash, $permission, $created, $expires, NULL);";
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            command.Parameters.AddWithValue("$path", full);
            command.Parameters.AddWithValue("$name", name.Trim());
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$permission", permission.ToString());
            command.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$expires", expiresAtUtc is null
                ? DBNull.Value
                : expiresAtUtc.Value.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }

        return plain;
    }

    public void RevokeToken(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "UPDATE database_tokens SET revoked_at = $revoked WHERE id = $id AND revoked_at IS NULL;";
            command.Parameters.AddWithValue("$revoked", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
    }

    public DatabaseTokenMatch? ResolveToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        string hash = HashToken(token);
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = @"
SELECT path, permission, expires_at FROM database_tokens
WHERE token_hash = $hash AND revoked_at IS NULL;";
            command.Parameters.AddWithValue("$hash", hash);

            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            if (!reader.IsDBNull(2))
            {
                DateTimeOffset expires = DateTimeOffset.Parse(
                    reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                if (expires <= DateTimeOffset.UtcNow)
                {
                    return null;
                }
            }

            return new DatabaseTokenMatch(
                reader.GetString(0),
                Enum.Parse<DatabaseTokenPermission>(reader.GetString(1)));
        }
    }

    private static string HashToken(string token)
    {
        byte[] bytes = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private int CountDatabasesCore(string username)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM user_databases WHERE username = $username;";
        command.Parameters.AddWithValue("$username", username);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private void UpdateUserFlag(string username, string column, bool value)
    {
        lock (_gate)
        {
            ConsoleUser user = RequireUser(username);
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = $"UPDATE admin_users SET {column} = $value WHERE username = $username;";
            command.Parameters.AddWithValue("$value", value ? 1 : 0);
            command.Parameters.AddWithValue("$username", user.UserName);
            command.ExecuteNonQuery();
        }
    }

    private ConsoleUser RequireUser(string username) =>
        GetUserCore(username)
        ?? throw new InvalidOperationException($"User '{username}' does not exist.");

    private ConsoleUser? GetUserCore(string username)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = @"
SELECT username, password_hash, is_admin, is_active, max_databases
FROM admin_users WHERE username = $username;";
        command.Parameters.AddWithValue("$username", username.Trim());

        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadUser(reader) : null;
    }

    private static ConsoleUser ReadUser(SqliteDataReader reader) => new()
    {
        UserName = reader.GetString(0),
        PasswordHash = reader.GetString(1),
        IsAdmin = reader.GetInt32(2) != 0,
        IsActive = reader.GetInt32(3) != 0,
        MaxDatabases = reader.GetInt32(4)
    };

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
    id TEXT NOT NULL DEFAULT '',
    path TEXT PRIMARY KEY COLLATE NOCASE,
    display_name TEXT NOT NULL DEFAULT '',
    parallel_select INTEGER NOT NULL DEFAULT 1,
    is_running INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE IF NOT EXISTS admin_users (
    username TEXT PRIMARY KEY COLLATE NOCASE,
    password_hash TEXT NOT NULL,
    is_admin INTEGER NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    max_databases INTEGER NOT NULL DEFAULT 3
);
CREATE TABLE IF NOT EXISTS user_databases (
    username TEXT NOT NULL COLLATE NOCASE,
    path TEXT NOT NULL COLLATE NOCASE,
    PRIMARY KEY (username, path)
);
CREATE TABLE IF NOT EXISTS database_tokens (
    id TEXT PRIMARY KEY,
    path TEXT NOT NULL COLLATE NOCASE,
    name TEXT NOT NULL,
    token_hash TEXT NOT NULL UNIQUE,
    permission TEXT NOT NULL,
    created_at TEXT NOT NULL,
    expires_at TEXT,
    revoked_at TEXT
);";
        command.ExecuteNonQuery();

        EnsureColumn("database_tokens", "expires_at", "TEXT");
        EnsureColumn("databases", "id", "TEXT NOT NULL DEFAULT ''");
        BackfillDatabaseIds();

        EnsureColumn("admin_users", "is_admin", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("admin_users", "is_active", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumn("admin_users", "max_databases", "INTEGER NOT NULL DEFAULT 3");
    }

    private void BackfillDatabaseIds()
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT path FROM databases WHERE id IS NULL OR id = '';";

        var paths = new List<string>();
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                paths.Add(reader.GetString(0));
            }
        }

        foreach (string path in paths)
        {
            using SqliteCommand update = _connection.CreateCommand();
            update.CommandText = "UPDATE databases SET id = $id WHERE path = $path;";
            update.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            update.Parameters.AddWithValue("$path", path);
            update.ExecuteNonQuery();
        }
    }

    private void EnsureColumn(string table, string column, string definition)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        using SqliteCommand alter = _connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alter.ExecuteNonQuery();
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
        command.CommandText = @"
SELECT id, path, display_name, parallel_select, is_running
FROM databases WHERE path = $path;";
        command.Parameters.AddWithValue("$path", key);

        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadSetting(reader) : null;
    }

    private void SaveDatabase(DatabaseSetting setting)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = @"
INSERT INTO databases (id, path, display_name, parallel_select, is_running)
VALUES ($id, $path, $name, $parallel, $running)
ON CONFLICT(path) DO UPDATE SET
    display_name = excluded.display_name,
    parallel_select = excluded.parallel_select,
    is_running = excluded.is_running;";
        command.Parameters.AddWithValue("$id", string.IsNullOrWhiteSpace(setting.Id)
            ? Guid.NewGuid().ToString("N")
            : setting.Id);
        command.Parameters.AddWithValue("$path", setting.Path);
        command.Parameters.AddWithValue("$name", setting.DisplayName);
        command.Parameters.AddWithValue("$parallel", setting.ParallelSelect ? 1 : 0);
        command.Parameters.AddWithValue("$running", setting.IsRunning ? 1 : 0);
        command.ExecuteNonQuery();
    }

    private static DatabaseSetting ReadSetting(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        Path = reader.GetString(1),
        DisplayName = reader.GetString(2),
        ParallelSelect = reader.GetInt32(3) != 0,
        IsRunning = reader.GetInt32(4) != 0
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

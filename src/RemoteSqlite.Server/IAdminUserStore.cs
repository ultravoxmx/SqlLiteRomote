namespace RemoteSqlite.Server;

public sealed class ConsoleUser
{
    public string UserName { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    public bool IsAdmin { get; set; }

    public bool IsActive { get; set; } = true;

    public int MaxDatabases { get; set; } = 3;
}

public interface IAdminUserStore
{
    bool ValidateCredentials(string username, string password);

    ConsoleUser? GetUser(string username);

    IReadOnlyList<ConsoleUser> ListUsers();

    void EnsureSeeded(string username, string password);

    void CreateUser(string username, string password, int maxDatabases, bool isAdmin = false);

    void SetPassword(string username, string password);

    void SetActive(string username, bool active);

    void SetAdmin(string username, bool isAdmin);

    void DeleteUser(string username);

    IReadOnlyList<string> GetDatabasePaths(string username);

    void AssignDatabase(string username, string path);

    void UnassignDatabase(string username, string path);

    int CountDatabases(string username);

    IReadOnlyList<DatabaseTokenInfo> ListTokens(string databasePath);

    string CreateToken(
        string databasePath,
        string name,
        DatabaseTokenPermission permission,
        DateTimeOffset? expiresAtUtc = null);

    void RevokeToken(string id);

    DatabaseTokenMatch? ResolveToken(string token);
}

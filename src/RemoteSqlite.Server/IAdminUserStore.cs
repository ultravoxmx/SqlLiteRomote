namespace RemoteSqlite.Server;

public sealed class AdminUser
{
    public string UserName { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;
}

public interface IAdminUserStore
{
    bool ValidateCredentials(string username, string password);

    void EnsureSeeded(string username, string password);
}

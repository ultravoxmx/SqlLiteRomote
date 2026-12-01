using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class UserManagementTests : IDisposable
{
    private readonly string _directory;

    public UserManagementTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "rs-users-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private SqliteSettingsStore CreateStore() =>
        new(Path.Combine(_directory, "system.db"), new RuntimeSettings());

    [Fact]
    public void SeedCreatesAdminUser()
    {
        using var store = CreateStore();
        store.EnsureSeeded("admin", "Admin123!");

        ConsoleUser? admin = store.GetUser("admin");
        Assert.NotNull(admin);
        Assert.True(admin.IsAdmin);
        Assert.True(admin.IsActive);
        Assert.Equal(3, admin.MaxDatabases);
        Assert.True(store.ValidateCredentials("admin", "Admin123!"));
        Assert.DoesNotContain("Admin123!", admin.PasswordHash);
    }

    [Fact]
    public void CreatedUserIsNotAdminAndHasOwnDatabases()
    {
        using var store = CreateStore();
        store.EnsureSeeded("admin", "Admin123!");
        store.CreateUser("mario", "Mario123!", 3);

        ConsoleUser user = store.GetUser("mario")!;
        Assert.False(user.IsAdmin);
        Assert.True(user.IsActive);
        Assert.Equal(3, user.MaxDatabases);
        Assert.True(store.ValidateCredentials("mario", "Mario123!"));
        Assert.False(store.ValidateCredentials("mario", "wrong"));

        string first = Path.Combine(_directory, "mario_1.db");
        string second = Path.Combine(_directory, "mario_2.db");
        store.AssignDatabase("mario", first);
        store.AssignDatabase("mario", second);

        Assert.Equal(2, store.CountDatabases("mario"));
        Assert.Equal(new[] { first, second }, store.GetDatabasePaths("mario"));

        store.UnassignDatabase("mario", first);
        Assert.Single(store.GetDatabasePaths("mario"));
    }

    [Fact]
    public void DatabaseQuotaIsEnforced()
    {
        using var store = CreateStore();
        store.CreateUser("mario", "Mario123!", 2);

        store.AssignDatabase("mario", Path.Combine(_directory, "a.db"));
        store.AssignDatabase("mario", Path.Combine(_directory, "b.db"));

        Assert.Throws<InvalidOperationException>(() =>
            store.AssignDatabase("mario", Path.Combine(_directory, "c.db")));
    }

    [Fact]
    public void InactiveUserCannotLogInAndAdminFlagCanChange()
    {
        using var store = CreateStore();
        store.CreateUser("mario", "Mario123!", 3);

        store.SetActive("mario", false);
        Assert.False(store.ValidateCredentials("mario", "Mario123!"));

        store.SetActive("mario", true);
        Assert.True(store.ValidateCredentials("mario", "Mario123!"));

        store.SetAdmin("mario", true);
        Assert.True(store.GetUser("mario")!.IsAdmin);
        store.SetPassword("mario", "Nuova123!");
        Assert.True(store.ValidateCredentials("mario", "Nuova123!"));
        Assert.False(store.ValidateCredentials("mario", "Mario123!"));
    }

    [Fact]
    public void DeleteUserRemovesOwnership()
    {
        using var store = CreateStore();
        store.CreateUser("mario", "Mario123!", 3);
        store.AssignDatabase("mario", Path.Combine(_directory, "a.db"));

        store.DeleteUser("mario");

        Assert.Null(store.GetUser("mario"));
        Assert.DoesNotContain(store.ListUsers(), user => user.UserName == "mario");
    }
}

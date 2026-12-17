using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class WindowsServiceCommandTests
{
    private const string Executable = @"C:\Program Files (x86)\RemoteSqlite Server\RemoteSqlite.Server.exe";

    [Fact]
    public void CreateCommandUsesRawAutoStartArgument()
    {
        string command = ServiceCommandLine.Create(Executable);

        Assert.Equal(
            "create \"RemoteSqlite Server\" binPath= \"C:\\Program Files (x86)\\RemoteSqlite Server\\RemoteSqlite.Server.exe\" "
            + "start= auto DisplayName= \"RemoteSqlite Server\"",
            command);
        Assert.Contains("start= auto", command);
        Assert.DoesNotContain("\"start= auto\"", command);
    }

    [Fact]
    public void ConfigureCommandKeepsAutoStart()
    {
        string command = ServiceCommandLine.Configure(Executable);

        Assert.StartsWith("config \"RemoteSqlite Server\" binPath= \"", command);
        Assert.EndsWith("start= auto DisplayName= \"RemoteSqlite Server\"", command);
    }

    [Fact]
    public void DeleteAndDescriptionCommandsUseTheServiceName()
    {
        Assert.Equal("delete \"RemoteSqlite Server\"", ServiceCommandLine.Delete());
        Assert.Equal(
            "description \"RemoteSqlite Server\" \"RemoteSqlite server with HTTPS admin console\"",
            ServiceCommandLine.SetDescription());
    }
}

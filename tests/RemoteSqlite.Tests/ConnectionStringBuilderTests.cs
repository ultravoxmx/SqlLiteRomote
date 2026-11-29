using RemoteSqlite;

namespace RemoteSqlite.Tests;

public class ConnectionStringBuilderTests
{
    [Fact]
    public void ParsesAllDocumentedParameters()
    {
        RemoteSqliteConnectionStringBuilder settings = RemoteSqliteConnectionStringBuilder.Parse(
            "Transport=tcp;Server=miohost;Port=5555;Database=app.db;Token=xxxx;ConnectTimeout=7");

        Assert.Equal("tcp", settings.Transport);
        Assert.Equal("miohost", settings.Server);
        Assert.Equal(5555, settings.Port);
        Assert.Equal("app.db", settings.Database);
        Assert.Equal("xxxx", settings.Token);
        Assert.Equal(7, settings.ConnectTimeout);
    }

    [Fact]
    public void ParsesSpaceContainingKeysCaseInsensitively()
    {
        RemoteSqliteConnectionStringBuilder settings = RemoteSqliteConnectionStringBuilder.Parse(
            "transport=TCP; server =localhost; PORT=1234; database=C:\\data\\app.db; user=svc; password=secret");

        Assert.Equal("localhost", settings.Server);
        Assert.Equal(1234, settings.Port);
        Assert.Equal(@"C:\data\app.db", settings.Database);
        Assert.Equal("svc", settings.User);
        Assert.Equal("secret", settings.Password);
    }

    [Fact]
    public void RejectsUnknownKeysForRemoteAndInvalidPorts()
    {
        Assert.Throws<ArgumentException>(
            () => RemoteSqliteConnectionStringBuilder.Parse("Transport=tcp;Foo=bar"));
        Assert.Throws<ArgumentException>(() => RemoteSqliteConnectionStringBuilder.Parse("Port=99999"));
    }

    [Fact]
    public void QuerySplittingIsClientOnlyAndRoundTrips()
    {
        RemoteSqliteConnectionStringBuilder settings =
            RemoteSqliteConnectionStringBuilder.Parse("Data Source=app.db;QuerySplitting=Split");

        Assert.True(settings.IsLocal);
        Assert.Equal(RemoteSqliteQuerySplitting.Split, settings.QuerySplitting);
        Assert.DoesNotContain("QuerySplitting", settings.SqliteConnectionString, StringComparison.Ordinal);
        Assert.Contains("QuerySplitting=Split", settings.ToString(), StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() =>
            RemoteSqliteConnectionStringBuilder.Parse("Data Source=app.db;QuerySplitting=Wrong"));
    }

    [Fact]
    public void ParsesNamedPipeTransport()
    {
        RemoteSqliteConnectionStringBuilder settings = RemoteSqliteConnectionStringBuilder.Parse(
            "Transport=pipe;Server=miohost;PipeName=canale;Database=app.db");

        Assert.Equal("pipe", settings.Transport);
        Assert.Equal("miohost", settings.Server);
        Assert.Equal("canale", settings.PipeName);
        Assert.Contains("PipeName=canale", settings.ToString());
    }

    [Fact]
    public void NamedPipeRequiresPipeName()
    {
        Assert.Throws<ArgumentException>(
            () => RemoteSqliteConnectionStringBuilder.Parse("Transport=pipe;PipeName=;Database=app.db"));
    }

    [Fact]
    public void UnknownTransportIsRejected()
    {
        NotSupportedException exception = Assert.Throws<NotSupportedException>(
            () => RemoteSqliteConnectionStringBuilder.Parse("Transport=udp;Database=app.db"));

        Assert.Contains("tcp", exception.Message);
        Assert.Contains("pipe", exception.Message);
    }

    [Fact]
    public void BareFilePathDefaultsToLocal()
    {
        RemoteSqliteConnectionStringBuilder settings =
            RemoteSqliteConnectionStringBuilder.Parse(@"C:\data\app.db");

        Assert.True(settings.IsLocal);
        Assert.Equal(RemoteSqliteTransportKind.Local, settings.Kind);
        Assert.Equal(@"C:\data\app.db", settings.Database);
        Assert.Equal(@"Data Source=C:\data\app.db", settings.SqliteConnectionString);
    }

    [Fact]
    public void DataSourceWithoutTransportDefaultsToLocalAndForwardsSqliteOptions()
    {
        RemoteSqliteConnectionStringBuilder settings = RemoteSqliteConnectionStringBuilder.Parse(
            "Data Source=app.db;Mode=ReadWrite;Cache=Shared");

        Assert.True(settings.IsLocal);
        Assert.Equal("app.db", settings.Database);
        Assert.Contains("Data Source=app.db", settings.SqliteConnectionString, StringComparison.Ordinal);
        Assert.Contains("Mode=ReadWrite", settings.SqliteConnectionString, StringComparison.Ordinal);
        Assert.Contains("Cache=Shared", settings.SqliteConnectionString, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitLocalTransportIsAccepted()
    {
        RemoteSqliteConnectionStringBuilder settings =
            RemoteSqliteConnectionStringBuilder.Parse("Transport=Local;Data Source=app.db");

        Assert.True(settings.IsLocal);
        Assert.Equal("app.db", settings.Database);
        Assert.Contains("Transport=Local", settings.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void RemoteKeywordsWithoutTransportKeepTcpDefault()
    {
        RemoteSqliteConnectionStringBuilder settings =
            RemoteSqliteConnectionStringBuilder.Parse("Server=host;Port=1234;Database=app.db");

        Assert.Equal(RemoteSqliteTransportKind.Tcp, settings.Kind);
        Assert.False(settings.IsLocal);
    }

    [Fact]
    public void ToStringProducesParseableConnectionString()
    {
        const string value = "Transport=tcp;Server=host;Port=42;Database=app.db;Token=abc";
        RemoteSqliteConnectionStringBuilder settings = RemoteSqliteConnectionStringBuilder.Parse(value);
        RemoteSqliteConnectionStringBuilder reparsed = RemoteSqliteConnectionStringBuilder.Parse(settings.ToString());

        Assert.Equal(settings.Database, reparsed.Database);
        Assert.Equal(settings.Port, reparsed.Port);
        Assert.Equal(settings.Token, reparsed.Token);
    }
}

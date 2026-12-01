using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteSqlite;
using RemoteSqlite.EntityFrameworkCore;
using RemoteSqlite.Protocol;
using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class QuerySplittingTests : IAsyncLifetime, IDisposable
{
    private readonly string _directory;
    private readonly string _localDatabase;
    private readonly string _remoteDatabase;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly WriteQueueRegistry _queues = new();
    private readonly RemoteSqliteListener _listener;

    public QuerySplittingTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "remotesqlite-split-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _localDatabase = Path.Combine(_directory, "local.db");
        _remoteDatabase = Path.Combine(_directory, "remote.db");

        var options = new ServerOptions
        {
            BindAddress = "127.0.0.1",
            Port = 0,
            DatabaseDirectory = _directory
        };
        _listener = new RemoteSqliteListener(options, _queues, null!, NullLoggerFactory.Instance);
    }

    public Task InitializeAsync() => _listener.StartAsync(_shutdown.Token);

    public async Task DisposeAsync()
    {
        await _shutdown.CancelAsync();
        await _listener.StopAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        _shutdown.Dispose();
        _queues.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task SplitQueryWorksInLocalModeAsync()
    {
        await using var db = new SplitContext($"Data Source={_localDatabase};QuerySplitting=Split");
        await SeedAsync(db);

        List<Blog> results = await db.Blogs
            .AsSplitQuery()
            .ToListAsync();

        Blog result = Assert.Single(results);
        Assert.Equal(2, result.Posts.Count);
        Assert.Equal(2, result.Tags.Count);
    }

    [Fact]
    public async Task SplitQueryWorksOverTcpAsync()
    {
        string connectionString =
            $"Transport=tcp;Server=127.0.0.1;Port={_listener.BoundPort};Database={_remoteDatabase};ConnectTimeout=5;QuerySplitting=Split";

        await using var db = new SplitContext(connectionString);
        await SeedAsync(db);

        List<Blog> results = await db.Blogs
            .AsSplitQuery()
            .ToListAsync();

        Blog result = Assert.Single(results);
        Assert.Equal(2, result.Posts.Count);
        Assert.Equal(2, result.Tags.Count);
    }

    private static async Task SeedAsync(SplitContext db)
    {
        await db.Database.EnsureCreatedAsync();
        if (await db.Blogs.AnyAsync())
        {
            return;
        }

        db.Blogs.Add(new Blog
        {
            Title = "Split test",
            Posts = new List<Post>
            {
                new() { Title = "Primo" },
                new() { Title = "Secondo" }
            },
            Tags = new List<Tag>
            {
                new() { Name = "efcore" },
                new() { Name = "sqlite" }
            }
        });
        await db.SaveChangesAsync();
    }

    private sealed class SplitContext : DbContext
    {
        private readonly string _connectionString;

        public SplitContext(string connectionString) => _connectionString = connectionString;

        public DbSet<Blog> Blogs => Set<Blog>();

        protected override void OnConfiguring(DbContextOptionsBuilder options)
        {
            options.UseRemoteSqlite(_connectionString);
        }
    }

    private sealed class Blog
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public List<Post> Posts { get; set; } = new();
        public List<Tag> Tags { get; set; } = new();
    }

    private sealed class Post
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public int BlogId { get; set; }
    }

    private sealed class Tag
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int BlogId { get; set; }
    }
}

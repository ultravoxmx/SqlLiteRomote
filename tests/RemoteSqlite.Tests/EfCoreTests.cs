using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteSqlite.EntityFrameworkCore;
using RemoteSqlite.Server;

namespace RemoteSqlite.Tests;

public sealed class EfCoreTests : IAsyncLifetime
{
    private readonly string _directory;
    private readonly string _database;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly RemoteSqliteListener _listener;

    public EfCoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "remotesqlite-ef-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _database = Path.Combine(_directory, "ef.db");

        var options = new ServerOptions
        {
            BindAddress = "127.0.0.1",
            Port = 0,
            DatabaseDirectory = _directory
        };

        _listener = new RemoteSqliteListener(options, new WriteQueueRegistry(), null!, NullLoggerFactory.Instance);
    }

    private string ConnectionString =>
        $"Transport=tcp;Server=127.0.0.1;Port={_listener.BoundPort};Database={_database}";

    public Task InitializeAsync() => _listener.StartAsync(_shutdown.Token);

    public async Task DisposeAsync()
    {
        await _shutdown.CancelAsync();
        await _listener.StopAsync(CancellationToken.None);
        _shutdown.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task EnsureCreatedAndCrudWorkOverRemoteConnectionAsync()
    {
        await using (var db = new TestContext(ConnectionString))
        {
            await db.Database.EnsureCreatedAsync();
            db.Items.Add(new Item { Name = "primo", CreatedAt = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc) });
            Assert.Equal(1, await db.SaveChangesAsync());
        }

        await using (var db = new TestContext(ConnectionString))
        {
            // La seconda istanza materializza la colonna ISO da leggere come DateTime.
            List<Item> items = await db.Items.OrderBy(i => i.Id).ToListAsync();
            Assert.Single(items);
            Assert.Equal("primo", items[0].Name);
            Assert.Equal(new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc), items[0].CreatedAt);
        }
    }

    [Fact]
    public async Task LocalConnectionSupportsLinqQueriesAsync()
    {
        string path = Path.Combine(_directory, "linq.db");
        await using (var db = new LinqContext(path))
        {
            await db.Database.EnsureCreatedAsync();
            var alpha = new Author { Name = "Alpha" };
            var beta = new Author { Name = "Beta" };
            db.Authors.AddRange(alpha, beta);
            await db.SaveChangesAsync();

            db.Books.AddRange(
                new Book { Title = "Zeta", Year = 2001, AuthorId = alpha.Id },
                new Book { Title = "Beta", Year = 2005, AuthorId = alpha.Id },
                new Book { Title = "Gamma", Year = 2010, AuthorId = beta.Id },
                new Book { Title = "Old", Year = 1999, AuthorId = beta.Id });
            Assert.Equal(4, await db.SaveChangesAsync());
        }

        await using (var db = new LinqContext(path))
        {
            var page = await (from author in db.Authors
                              join book in db.Books on author.Id equals book.AuthorId
                              where book.Year >= 2000
                              orderby book.Title
                              select new { author.Name, book.Title, book.Year })
                             .Skip(1)
                             .Take(2)
                             .ToListAsync();

            Assert.Equal(2, page.Count);
            Assert.Equal("Gamma", page[0].Title);
            Assert.Equal("Beta", page[0].Name);
            Assert.Equal("Zeta", page[1].Title);
            Assert.Equal("Alpha", page[1].Name);
        }
    }

    [Fact]
    public async Task MigrationsWorkOnLocalConnectionAsync()
    {
        string path = Path.Combine(_directory, "migrations.db");
        await using var db = new MigrationContext(path);
        await db.Database.MigrateAsync();

        db.Items.Add(new MigrationItem { Name = "da migrazione" });
        Assert.Equal(1, await db.SaveChangesAsync());
        Assert.Single(await db.Items.ToListAsync());
    }

    [Fact]
    public async Task EnsureDeletedRemovesTheLocalFileAsync()
    {
        string path = Path.Combine(_directory, "delete.db");
        await using (var db = new TestContext(path))
        {
            await db.Database.EnsureCreatedAsync();
        }

        Assert.True(File.Exists(path));

        await using (var db = new TestContext(path))
        {
            await db.Database.EnsureDeletedAsync();
        }

        Assert.False(File.Exists(path));
    }

    private sealed class TestContext : DbContext
    {
        private readonly string _connectionString;

        public TestContext(string connectionString)
        {
            _connectionString = connectionString;
        }

        public DbSet<Item> Items => Set<Item>();

        protected override void OnConfiguring(DbContextOptionsBuilder options) =>
            options.UseRemoteSqlite(_connectionString);
    }

    private sealed class Item
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }

    private sealed class LinqContext : DbContext
    {
        private readonly string _connectionString;

        public LinqContext(string connectionString)
        {
            _connectionString = connectionString;
        }

        public DbSet<Author> Authors => Set<Author>();
        public DbSet<Book> Books => Set<Book>();

        protected override void OnConfiguring(DbContextOptionsBuilder options) =>
            options.UseRemoteSqlite(_connectionString);
    }

    private sealed class Author
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    private sealed class Book
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public int Year { get; set; }
        public int AuthorId { get; set; }
    }
}

public sealed class MigrationContext : DbContext
{
    private readonly string _connectionString;

    public MigrationContext(string connectionString)
    {
        _connectionString = connectionString;
    }

    public DbSet<MigrationItem> Items => Set<MigrationItem>();

    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.UseRemoteSqlite(_connectionString);
}

public sealed class MigrationItem
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

[DbContext(typeof(MigrationContext))]
[Migration("20261128000000_Initial")]
public sealed class InitialMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Items",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Name = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Items", x => x.Id));
    }

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.15");
        modelBuilder.Entity("RemoteSqlite.Tests.MigrationItem", entity =>
        {
            entity.Property<int>("Id").ValueGeneratedOnAdd().HasColumnType("INTEGER");
            entity.Property<string>("Name").IsRequired().HasColumnType("TEXT");
            entity.HasKey("Id");
            entity.ToTable("Items");
        });
    }
}

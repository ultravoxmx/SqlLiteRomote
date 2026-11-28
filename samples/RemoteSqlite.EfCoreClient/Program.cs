using Microsoft.EntityFrameworkCore;
using RemoteSqlite;

string transport = GetArg(args, "--transport") ?? "tcp";
string server = GetArg(args, "--server") ?? "127.0.0.1";
int port = int.TryParse(GetArg(args, "--port"), out int parsedPort) ? parsedPort : 5555;
string pipeName = GetArg(args, "--pipe") ?? "remotesqlite";
string database = GetArg(args, "--database") ?? "efcore.db";
string token = GetArg(args, "--token") ?? string.Empty;

string connectionString = $"Transport={transport};Server={server};Port={port};Database={database};ConnectTimeout=5";
if (transport.Equals("pipe", StringComparison.OrdinalIgnoreCase))
{
    connectionString += $";PipeName={pipeName}";
}

if (token.Length > 0)
{
    connectionString += $";Token={token}";
}

try
{
    // Il provider EF per SQLite fa cast a SqliteConnection in EnsureCreated/Migrations:
    // creiamo quindi lo schema con ADO.NET e lasciamo a EF solo le operazioni CRUD.
    await using (var raw = new RemoteSqliteConnection { ConnectionString = connectionString })
    {
        await raw.OpenAsync();
        await using RemoteSqliteCommand create = raw.CreateCommand();
        create.CommandText = """
            CREATE TABLE IF NOT EXISTS Articoli (
                Id       INTEGER PRIMARY KEY AUTOINCREMENT,
                Nome     TEXT NOT NULL,
                Prezzo   REAL NOT NULL,
                CreatoIl TEXT NOT NULL,
                Immagine BLOB
            );
            """;
        await create.ExecuteNonQueryAsync();
    }

    await using var db = new DemoContext(connectionString);

    var articolo = new Articolo
    {
        Nome = "Articolo da EF Core",
        Prezzo = 19.90,
        CreatoIl = DateTime.UtcNow,
        Immagine = new byte[] { 1, 2, 3, 4, 5 }
    };

    db.Articoli.Add(articolo);
    int scritti = await db.SaveChangesAsync();
    Console.WriteLine($"SaveChanges: {scritti} riga/e scritta/e, Id generato: {articolo.Id}");

    articolo.Prezzo = 17.50;
    await db.SaveChangesAsync();
    Console.WriteLine("Prezzo aggiornato");

    List<Articolo> articoli = await db.Articoli
        .Where(a => a.Prezzo > 10)
        .OrderBy(a => a.Id)
        .ToListAsync();

    foreach (Articolo item in articoli)
    {
        Console.WriteLine($"  {item.Id}: {item.Nome}, prezzo {item.Prezzo:F2}, immagine {item.Immagine?.Length ?? 0} byte");
    }

    Console.WriteLine("EF CORE OK");
}
catch (Exception exception)
{
    Console.Error.WriteLine($"EF CORE FALLITO: {exception}");
    Environment.ExitCode = 1;
}

static string? GetArg(string[] args, string name)
{
    for (int index = 0; index < args.Length; index++)
    {
        if (args[index].Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            return index + 1 < args.Length ? args[index + 1] : null;
        }

        if (args[index].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
        {
            return args[index][(name.Length + 1)..];
        }
    }

    return null;
}

public sealed class Articolo
{
    public int Id { get; set; }
    public string Nome { get; set; } = string.Empty;
    public double Prezzo { get; set; }
    public DateTime CreatoIl { get; set; }
    public byte[]? Immagine { get; set; }
}

public sealed class DemoContext : DbContext
{
    private readonly string _connectionString;

    public DemoContext(string connectionString)
    {
        _connectionString = connectionString;
    }

    public DbSet<Articolo> Articoli => Set<Articolo>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        options.UseSqlite(new RemoteSqliteConnection { ConnectionString = _connectionString });
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Articolo>(entity =>
        {
            entity.ToTable("Articoli");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Nome).IsRequired();
        });
    }
}

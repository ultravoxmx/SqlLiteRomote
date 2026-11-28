using System.Text;
using Microsoft.EntityFrameworkCore;
using RemoteSqlite.EntityFrameworkCore;

string transport = GetArg(args, "--transport") ?? "tcp";
string server = GetArg(args, "--server") ?? "127.0.0.1";
int port = int.TryParse(GetArg(args, "--port"), out int parsedPort) ? parsedPort : 5555;
string pipeName = GetArg(args, "--pipe") ?? "remotesqlite";
string database = GetArg(args, "--database") ?? "efcore-demo.db";
string token = GetArg(args, "--token") ?? string.Empty;

string connectionString = BuildConnectionString(transport, server, port, pipeName, database, token);
string target = DescribeTarget(transport, server, port, pipeName, database);

try
{
    Console.WriteLine($"Trasporto : {transport}");
    Console.WriteLine($"Destinazione: {target}");
    Console.WriteLine($"Connection: {connectionString}");
    Console.WriteLine();

    await using var db = new DemoContext(connectionString);

    // EnsureCreated è eseguito dal provider RemoteSqlite: nessun cast a SqliteConnection.
    await db.Database.EnsureCreatedAsync();
    Console.WriteLine("Schema pronto (EnsureCreatedAsync)");

    var prodotto = new Prodotto
    {
        Nome = "Tastiera meccanica",
        Prezzo = 89.90,
        CreatoIl = DateTime.UtcNow
    };

    db.Prodotti.Add(prodotto);
    await db.SaveChangesAsync();                       // INSERT remoto
    Console.WriteLine($"Inserito Id={prodotto.Id}");

    prodotto.Prezzo = 79.90;
    await db.SaveChangesAsync();                       // UPDATE remoto
    Console.WriteLine("Prezzo aggiornato");

    List<Prodotto> prodotti = await db.Prodotti
        .Where(p => p.Prezzo < 100)
        .OrderBy(p => p.Id)
        .Take(5)
        .ToListAsync();                                // SELECT remota con LINQ

    foreach (Prodotto item in prodotti)
    {
        Console.WriteLine($"  {item.Id}: {item.Nome} — {item.Prezzo:F2} € — {item.CreatoIl:u}");
    }

    long totale = await db.Prodotti.LongCountAsync();
    Console.WriteLine($"Righe totali: {totale}");
    Console.WriteLine();
    Console.WriteLine("EF CORE + REMOTESQLITE OK");
}
catch (Exception exception)
{
    Console.Error.WriteLine($"FALLITO: {exception}");
    Environment.ExitCode = 1;
}

static string BuildConnectionString(
    string transport,
    string server,
    int port,
    string pipeName,
    string database,
    string token)
{
    if (transport.Equals("local", StringComparison.OrdinalIgnoreCase))
    {
        return $"Transport=Local;Data Source={database}";
    }

    bool isPipe = transport.Equals("pipe", StringComparison.OrdinalIgnoreCase);
    var text = new StringBuilder();
    text.Append(isPipe ? "Transport=pipe;" : "Transport=tcp;");
    text.Append($"Server={server};");
    text.Append(isPipe ? $"PipeName={pipeName};" : $"Port={port};");
    text.Append($"Database={database};ConnectTimeout=5");

    if (!string.IsNullOrEmpty(token))
    {
        text.Append($";Token={token}");
    }

    return text.ToString();
}

static string DescribeTarget(string transport, string server, int port, string pipeName, string database) =>
    transport.Equals("local", StringComparison.OrdinalIgnoreCase)
        ? database
        : transport.Equals("pipe", StringComparison.OrdinalIgnoreCase)
            ? $@"\\.\pipe\{pipeName} su {server}"
            : $"{server}:{port}";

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

public sealed class Prodotto
{
    public int Id { get; set; }

    public string Nome { get; set; } = string.Empty;

    public double Prezzo { get; set; }

    public DateTime CreatoIl { get; set; }
}

public sealed class DemoContext : DbContext
{
    private readonly string _connectionString;

    public DemoContext(string connectionString)
    {
        _connectionString = connectionString;
    }

    public DbSet<Prodotto> Prodotti => Set<Prodotto>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        // Il provider EF di RemoteSqlite usa RemoteSqliteConnection/DbCommand per tutto,
        // inclusa la creazione dello schema.
        options.UseRemoteSqlite(_connectionString);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Prodotto>(entity =>
        {
            entity.ToTable("Prodotti");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Nome).IsRequired();
        });
    }
}

using Microsoft.EntityFrameworkCore;
using RemoteSqlite;
using SqlTest;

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
    string target = transport.Equals("pipe", StringComparison.OrdinalIgnoreCase)
        ? $"pipe '{pipeName}' su {server}"
        : $"{server}:{port}";
    Console.WriteLine($"Server: {target}, database: {database}");

    // DbContext con il provider RemoteSqlite: lo schema viene creato da EnsureCreated
    // senza cast a SqliteConnection.
    await using var db = new DemoContext(connectionString);
    await db.Database.EnsureCreatedAsync();

    var articolo = new Articolo
    {
        Nome = "Articolo da EF Core",
        Prezzo = 19.90,
        CreatoIl = DateTime.UtcNow,
        Immagine = new byte[] { 1, 2, 3, 4, 5 }
    };

    db.Articoli.Add(articolo);
    await db.SaveChangesAsync();               // INSERT remoto
    Console.WriteLine($"Inserito Id={articolo.Id}");

    articolo.Prezzo = 17.50;
    await db.SaveChangesAsync();               // UPDATE remoto
    Console.WriteLine("Prezzo aggiornato");

    var righe = await db.Articoli
        .Where(a => a.Prezzo > 10)
        .OrderBy(a => a.Id)
        .ToListAsync();                        // SELECT remota

    foreach (Articolo item in righe)
    {
        Console.WriteLine($"  {item.Id}: {item.Nome}, prezzo {item.Prezzo:F2}, immagine {item.Immagine?.Length ?? 0} byte");
    }

    Console.WriteLine("EF CORE OK");
}
catch (Exception exception)
{
    Console.Error.WriteLine($"FALLITO: {exception}");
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

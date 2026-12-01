using Microsoft.Extensions.Logging.Abstractions;
using RemoteSqlite;
using RemoteSqlite.Server;
using System.Data.Common;
using static System.Runtime.InteropServices.JavaScript.JSType;

bool external = args.Contains("--external", StringComparer.OrdinalIgnoreCase);
int port = external ? ParseInt(GetArg(args, "--port"), 5555) : 0;
string database = GetArg(args, "--database") ?? "demo.db";

string? workDirectory = null;
RemoteSqliteListener? listener = null;
using var shutdown = new CancellationTokenSource();

try
{
    if (!external)
    {
        workDirectory = Path.Combine(Path.GetTempPath(), "remotesqlite-demo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);

        var options = new ServerOptions
        {
            BindAddress = "127.0.0.1",
            Port = 0,
            DatabaseDirectory = workDirectory
        };

        listener = new RemoteSqliteListener(options, new WriteQueueRegistry(), null!, NullLoggerFactory.Instance);
        await listener.StartAsync(shutdown.Token);
        port = listener.BoundPort;
        Console.WriteLine($"Server in-process avviato su 127.0.0.1:{port}");
        Console.WriteLine($"Database: {Path.Combine(workDirectory, database)}");
    }
    else
    {
        Console.WriteLine($"Modalità client: server esterno 127.0.0.1:{port}, database '{database}'");
    }

    string connectionString = $"Transport=tcp;Server=127.0.0.1;Port={port};Database={database};ConnectTimeout=5";

    await using var connection = new RemoteSqliteConnection { ConnectionString = connectionString };
    await connection.OpenAsync();
    Console.WriteLine("Connessione aperta");

    await using (RemoteSqliteCommand create = connection.CreateCommand())
    {
        create.CommandText = "CREATE TABLE IF NOT EXISTS Demo (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Payload BLOB, Score REAL);";
        await create.ExecuteNonQueryAsync();
    }

    await using (RemoteSqliteCommand insert = connection.CreateCommand())
    {
        insert.CommandText = "INSERT INTO Demo (Name, Payload, Score) VALUES ($name, $payload, $score);";
        insert.Parameters.AddWithValue("$name", "ciao dal client remoto");
        insert.Parameters.AddWithValue("$payload", new byte[] { 1, 2, 3, 4 });
        insert.Parameters.AddWithValue("$score", 12.5d);
        Console.WriteLine($"Righe inserite: {await insert.ExecuteNonQueryAsync()}");
    }

    await using (RemoteSqliteCommand count = connection.CreateCommand())
    {
        count.CommandText = "SELECT COUNT(*) FROM Demo;";
        Console.WriteLine($"Scalar COUNT(*): {await count.ExecuteScalarAsync()}");
    }

    await using (RemoteSqliteCommand select = connection.CreateCommand())
    {
        select.CommandText = "SELECT Id, Name, Payload, Score, NULL AS Missing FROM Demo;";
        await using DbDataReader reader = await select.ExecuteReaderAsync();
        Console.WriteLine($"Colonne: {reader.FieldCount}");
        while (await reader.ReadAsync())
        {
            string payload = Convert.ToHexString((byte[])reader.GetValue(2));
            string missing = reader.IsDBNull(4) ? "NULL" : reader.GetValue(4).ToString()!;
            Console.WriteLine($"  Id={reader.GetInt64(0)}, Name={reader.GetString(1)}, Payload={payload}, Score={reader.GetDouble(3)}, Missing={missing}");
        }
    }


    await using (RemoteSqliteCommand test = connection.CreateCommand())
    {
        test.CommandText = "SELECT Count(*) FROM Demo;";
        object? value = await test.ExecuteScalarAsync();
    }


    DbTransaction transaction = await connection.BeginTransactionAsync();
    await using (RemoteSqliteCommand insertInTx = connection.CreateCommand())
    {
        insertInTx.Transaction = (RemoteSqliteTransaction)transaction;
        insertInTx.CommandText = "INSERT INTO Demo (Name, Score) VALUES ('verrà annullata', 0);";
        await insertInTx.ExecuteNonQueryAsync();
    }

    await transaction.RollbackAsync();

    await using (RemoteSqliteCommand finalCount = connection.CreateCommand())
    {
        finalCount.CommandText = "SELECT COUNT(*) FROM Demo;";
        object? value = await finalCount.ExecuteScalarAsync();
        Console.WriteLine($"Dopo rollback: {value}");
        if (Convert.ToInt64(value) != 1L)
        {
            throw new InvalidOperationException("Il rollback non ha ripristinato il numero di righe atteso.");
        }
    }

    await connection.CloseAsync();
    Console.WriteLine("TEST OK");
}
catch (Exception exception)
{
    Console.Error.WriteLine($"TEST FALLITO: {exception}");
    Environment.ExitCode = 1;
}
finally
{
    if (listener is not null)
    {
        await shutdown.CancelAsync();
        await listener.StopAsync(CancellationToken.None);
    }

    if (workDirectory is not null)
    {
        try
        {
            Directory.Delete(workDirectory, recursive: true);
        }
        catch (IOException)
        {
            // File ancora aperto dal sistema operativo: nessuna azione richiesta.
        }
    }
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

static int ParseInt(string? value, int fallback) =>
    int.TryParse(value, out int result) ? result : fallback;

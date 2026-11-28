using RemoteSqlite;

string transport = GetArg(args, "--transport") ?? "tcp";
string host = GetArg(args, "--server") ?? "127.0.0.1";
int port = int.TryParse(GetArg(args, "--port"), out int parsedPort) ? parsedPort : 5555;
string pipeName = GetArg(args, "--pipe") ?? "remotesqlite";
string database = GetArg(args, "--database") ?? "app.db";
string token = GetArg(args, "--token") ?? string.Empty;
string name = GetArg(args, "--name") ?? "prova-" + DateTime.Now.ToString("HHmmss");

string connectionString = $"Transport={transport};Server={host};Port={port};Database={database};ConnectTimeout=5";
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
    await using var connection = new RemoteSqliteConnection { ConnectionString = connectionString };
    await connection.OpenAsync();
    string target = transport.Equals("pipe", StringComparison.OrdinalIgnoreCase)
        ? $"pipe '{pipeName}' su {host}"
        : $"{host}:{port}";
    Console.WriteLine($"Connesso a {target}, database '{database}'");

    await using (RemoteSqliteCommand create = connection.CreateCommand())
    {
        create.CommandText = """
            CREATE TABLE IF NOT EXISTS Messaggi (
                Id       INTEGER PRIMARY KEY AUTOINCREMENT,
                Nome     TEXT NOT NULL,
                Note     TEXT,
                Quantita INTEGER,
                CreatoIl TEXT,
                Payload  BLOB
            );
            """;
        await create.ExecuteNonQueryAsync();
    }

    await using (RemoteSqliteCommand insert = connection.CreateCommand())
    {
        insert.CommandText = """
            INSERT INTO Messaggi (Nome, Note, Quantita, CreatoIl, Payload)
            VALUES ($nome, $note, $qta, $data, $payload);
            """;
        insert.Parameters.AddWithValue("$nome", name);
        insert.Parameters.AddWithValue("$note", "riga scritta tramite RemoteSqlite");
        insert.Parameters.AddWithValue("$qta", 7L);
        insert.Parameters.AddWithValue("$data", DateTime.UtcNow);
        insert.Parameters.AddWithValue("$payload", new byte[] { 0xCA, 0xFE, 0xBA, 0xBE });

        int affected = await insert.ExecuteNonQueryAsync();
        Console.WriteLine($"Righe inserite: {affected}");
        if (affected != 1)
        {
            throw new InvalidOperationException("L'INSERT non ha scritto la riga attesa.");
        }
    }

    await using (RemoteSqliteCommand lastId = connection.CreateCommand())
    {
        lastId.CommandText = "SELECT last_insert_rowid();";
        long id = Convert.ToInt64(await lastId.ExecuteScalarAsync());
        Console.WriteLine($"Id della riga inserita: {id}");
    }

    await using (RemoteSqliteCommand count = connection.CreateCommand())
    {
        count.CommandText = "SELECT COUNT(*) FROM Messaggi;";
        Console.WriteLine($"Righe totali in Messaggi: {await count.ExecuteScalarAsync()}");
    }

    await connection.CloseAsync();
    Console.WriteLine("SCRITTURA OK");
}
catch (Exception exception)
{
    Console.Error.WriteLine($"SCRITTURA FALLITA: {exception.Message}");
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

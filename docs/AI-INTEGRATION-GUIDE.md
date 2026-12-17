# RemoteSQLite integration guide for an AI agent

This guide tells an AI agent how to add RemoteSQLite to an existing .NET application. Follow it
in order. Do not invent APIs or project names: everything below refers to the code in this
repository.

The wire protocol is specified in [`PROTOCOL.md`](PROTOCOL.md). Read it before implementing a
custom client; do not guess framing, message types or value encoding.

## 0. What RemoteSQLite is

RemoteSQLite is an ADO.NET provider that lets an application use a SQLite file without changing
SQLite itself. Three transports are supported and selected only by the connection string:

| Transport | Connection string | Where the file is opened |
| --- | --- | --- |
| `Tcp` | `Transport=tcp;Server=host;Port=5555;Token=rs_xxx...` | On the RemoteSQLite server |
| `Pipe` | `Transport=pipe;Server=.;PipeName=remotesqlite;Token=rs_xxx...` | On the RemoteSQLite server |
| `Local` | `Data Source=app.db` or `Transport=Local;Data Source=app.db` | Directly in the client process |

A plain SQLite connection string (only a file path) defaults to `Local`. A string containing
remote keywords (`Server`, `Port`, `PipeName`, `Token`, `User`, `ConnectTimeout`) and no explicit
`Transport` defaults to `Tcp`.

With a per-database token, `Database` is optional: the token identifies both the database and the
permission. If `Database` is present it must match the token's database. With the global master
token, or without any token, `Database` is required. Since `Token` is a remote keyword,
`Transport=tcp` can be omitted in TCP strings that contain it.

## 1. Decide what the target project needs

Ask the user which mode they want:

- **EF Core application**: add `RemoteSqlite.EntityFrameworkCore`.
- **Raw ADO.NET application**: add `RemoteSqlite` only.
- **Local file only**: no server needed; use a plain SQLite connection string.

Do not add the server, the protocol or the security package to a client project.

## 2. Add the packages

The repository contains a `NuGet.Config` that registers the local `packages/` folder as source
`LocalPackages`. The samples are not packable. The five published packages are:

- `RemoteSqlite` — ADO.NET provider.
- `RemoteSqlite.EntityFrameworkCore` — `UseRemoteSqlite()` and the custom database creator.
- `RemoteSqlite.Engine` — shared SQLite execution engine (indirect dependency).
- `RemoteSqlite.Protocol` — wire messages (indirect dependency).
- `RemoteSqlite.Server` — .NET global tool, not a client dependency.

Generate the packages if they are missing:

```bash
dotnet pack SqlLiteRomote.sln -c Release -o packages
```

In Visual Studio: **Tools → NuGet Package Manager → Manage NuGet Packages for Solution**, source
`LocalPackages`, then install `RemoteSqlite` and/or `RemoteSqlite.EntityFrameworkCore`.

## 3. Change the code

### EF Core

Namespaces:

```csharp
using Microsoft.EntityFrameworkCore;
using RemoteSqlite.EntityFrameworkCore;
```

Replace `UseSqlite(...)` with:

```csharp
protected override void OnConfiguring(DbContextOptionsBuilder options)
{
    options.UseRemoteSqlite(connectionString);
}
```

There is an optional second argument for SQLite-specific options:

```csharp
options.UseRemoteSqlite(connectionString, sqlite => sqlite.UseQuerySplittingBehavior(...));
```

### Raw ADO.NET

Namespaces:

```csharp
using System.Data.Common;
using RemoteSqlite;
```

```csharp
await using var connection = new RemoteSqliteConnection { ConnectionString = connectionString };
await connection.OpenAsync();
await using var command = connection.CreateCommand();
command.CommandText = "INSERT INTO Items (Name) VALUES ($name);";
command.Parameters.AddWithValue("$name", "ciao");
await command.ExecuteNonQueryAsync();
```

Supported types: `RemoteSqliteConnection`, `RemoteSqliteCommand`, `RemoteSqliteDataReader`,
`RemoteSqliteParameter`, `RemoteSqliteTransaction`, `RemoteSqliteException`.

## 4. Configure query splitting only from the connection string

`UseQuerySplittingBehavior` is an EF Core client concern. The server cannot switch it on. You do
not need to write it in the `DbContext`: put this in the connection string instead.

```
Data Source=app.db;QuerySplitting=Split
Transport=tcp;Server=127.0.0.1;Port=5555;Token=rs_xxx...;QuerySplitting=Split
```

Values: `Auto` (default), `Single`, `Split`. The key is not forwarded to SQLite or to the server.
`.AsSplitQuery()` still works for a single query.

### Connection string rules to follow

| Key | Rule |
| --- | --- |
| `Transport` | `tcp`, `pipe` or `local`. Omitted with `Token` → `tcp`; omitted with only a file path → `local`. |
| `Database` | Required for local mode and for the global master token. Optional with a per-database token; if present it must match the token's database. |
| `Token` | `rs_...` per-database token, or the configured global master token. Never log it. |
| `Server` / `Port` | TCP host and port (default `5555`). |
| `PipeName` | Named pipe name (default `remotesqlite`, Windows only). |
| `ConnectTimeout` | Client connect timeout in seconds (default `5`). |
| `QuerySplitting` | `Auto`, `Single` or `Split`; client-side only. |

Valid examples:

```
Data Source=app.db
Transport=Local;Data Source=C:\data\app.db;QuerySplitting=Split
Transport=tcp;Server=127.0.0.1;Port=5555;Token=rs_xxx...
Server=127.0.0.1;Token=rs_xxx...
Transport=pipe;Server=.;PipeName=remotesqlite;Token=rs_xxx...
```

## 5. Run the server when using TCP or named pipe

The server listens on two independent endpoints:

- Data listener: `0.0.0.0:5555` (configurable, `RemoteSqlite:Port`).
- Admin console: `127.0.0.1:5599`, HTTPS only (`Admin:Port`).

Start it from source or install it as a global tool:

```bash
dotnet run --project src/RemoteSqlite.Server
```

```bash
dotnet tool install --global --add-source <packages-folder> RemoteSqlite.Server
remotesqlite-server
```

The admin console is at `https://127.0.0.1:5599`. On first start, if `Admin:Username` and
`Admin:Password` are empty, a random password is printed in the log. Change it in the system
database (table `admin_users`) or set those values before starting.

The system database (`remotesqlite-system.db` by default) stores runtime settings and per-database
flags. Changes are applied without restarting the service. Bind address, ports, pipe name and
token require a restart.

## 6. HTTPS certificate

For **development**, `appsettings.Development.json` sets `Admin:UseDevelopmentCertificate = true`.
Generate the dev certificate with:

```bash
dotnet dev-certs https
```

For **production**, leave that flag `false` and configure one of:

```json
"Admin": {
  "CertificateThumbprint": "<thumbprint in LocalMachine\\My>",
  "CertificatePath": ""
}
```

or an externally issued PFX in `CertificatePath`. Set the PFX password only in the environment
variable `REMOTESQLITE_CERTIFICATE_PASSWORD`; never put it in `appsettings.json`, command-line
arguments or logs. The managed certificate is created by the elevated command:

```powershell
remotesqlite-server --setup-certificate
```

Use `--endpoint <dns-or-ip>` for a certificate covering remote clients, and `--no-trust` when the
trust is distributed by your own CA process. The server refuses to start if no valid certificate
is configured. Never disable TLS validation.

## 7. Verify the integration

Run these checks before declaring the work done:

1. `dotnet build` and `dotnet test` on the solution pass.
2. Open a connection in `Local` mode and create/read a row.
3. Start the server, create a token for that database in the console detail page, then repeat
   the same code with a `Tcp` connection string containing `Token=<value>` and no `Database`.
4. Repeat with `Transport=pipe` on Windows using the same token.
5. With EF Core: `EnsureCreatedAsync()`, `SaveChangesAsync()`, a LINQ query with `Where`,
   `OrderBy` and `Include`, and `MigrateAsync()` if migrations are used.
6. Add two collection `Include`s and `QuerySplitting=Split`; confirm no "active data reader"
   error occurs.
7. Open `https://127.0.0.1:5599`, log in, and check that the dashboard shows the database and
   updated counters.
8. Confirm the data listener is still reachable on port 5555 while the console is open.

## 8. Known limitations — report them, do not work around them by changing the protocol

- `EnsureDeletedAsync()` deletes the file only in `Local` mode. In remote mode the file belongs
  to the server and deletion is not supported.
- EF Core's SQLite provider may cast the connection to `SqliteConnection` for user-defined
  functions and extensions. Disable those features.
- Console statistics are delivered in-process through `StatsNotifier`. Do not add a SignalR hub
  or a second port: no anonymous statistics endpoint is exposed.
- Each database can have authorization tokens with `ReadOnly`, `ReadWrite` or `Schema`
  permissions. Pass the token as `Token=<value>` in the connection string; `Database` can be
  omitted because the token identifies the database. If present, it must match. Never log or
  persist the plaintext token.
- The console has two roles (`Admin` and `User`). Non-admin users only see databases assigned in
  `user_databases` and can manage those; global settings and user management are Admin-only.
  The default quota is three databases per user. Do not bypass these checks in client code.
- Results are materialized in the client before the reader is returned, so EF Core split queries
  can keep a parent reader open while running child queries. Do not restore a single-reader gate.
- The same `RemoteSqlite.Server.exe` runs as a console or as a Windows service (`UseWindowsService`).
  Besides the WiX installer, an elevated `remotesqlite-server --install-service` registers the
  service without the MSI; see the README. Do not add a second service project.

## 9. Minimal working example to copy

```csharp
using Microsoft.EntityFrameworkCore;
using RemoteSqlite.EntityFrameworkCore;

var cs = "Transport=tcp;Server=127.0.0.1;Port=5555;Token=rs_xxx...;QuerySplitting=Split";

await using var db = new AppContext(cs);
await db.Database.EnsureCreatedAsync();

db.Items.Add(new Item { Name = "ciao" });
await db.SaveChangesAsync();

var items = await db.Items.Where(i => i.Name == "ciao").ToListAsync();

public sealed class Item
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class AppContext : DbContext
{
    private readonly string _cs;
    public AppContext(string cs) => _cs = cs;
    public DbSet<Item> Items => Set<Item>();
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseRemoteSqlite(_cs);
}
```

## 10. If something fails

- "HTTPS certificate error" → start the server with `DOTNET_ENVIRONMENT=Development`, or
  configure a valid certificate as described in section 6.
- "Unable to connect" → the server is not running or the port/name in the connection string is
  wrong. The named pipe name must match `RemoteSqlite:PipeName`.
- "Close the active data reader" → you are using an old package version. Rebuild with 1.0.2 or
  later.
- "Unknown connection string key" → only in remote mode; remove the stray key.

# RemoteSqlite

A C# / .NET 10 ADO.NET provider for using a remote SQLite file without modifying SQLite.
The application only changes the package reference and the connection string; the server is
the only process that opens the SQLite file.

## Requirements

- .NET SDK 10.0 (verified with 10.0.402): `dotnet build`, `dotnet test` and `dotnet pack` work
  from the command line.
- To open and build the solution **inside Visual Studio** you need Visual Studio 18.0 or later:
  Visual Studio 2022 (MSBuild 17.14) does not support the `net10.0` target and reports `NETSDK1209`.
  There is no `global.json` pinning the SDK, so the CLI always uses the installed SDK 10.

## Projects

| Project | Type | Contents |
| --- | --- | --- |
| `RemoteSqlite.Protocol` | library, NuGet package | versioned JSON messages, 4-byte framing, value encoding |
| `RemoteSqlite.Engine` | library, NuGet package | execution on Microsoft.Data.Sqlite shared between the server and the provider in local mode |
| `RemoteSqlite` | library, NuGet package | `RemoteSqliteConnection`, `Command`, `DataReader`, `Parameter`, `Transaction`, TCP, named pipe and local transports |
| `RemoteSqlite.EntityFrameworkCore` | library, NuGet package | `UseRemoteSqlite()` and a custom database creator for `EnsureCreated`/migrations |
| `RemoteSqlite.Security` | internal library | HTTPS certificate creation, validation and export |
| `RemoteSqlite.Server` | ASP.NET Core app / .NET tool | TCP and named pipe listeners, sessions, per-database manager, WAL, Blazor Server admin console |
| `RemoteSqlite.Tests` | xUnit | framing, connection string and end-to-end client/server tests |

## Architecture

The diagrams are vector SVG files in the `docs/` folder and are rendered directly by GitHub.

To integrate RemoteSQLite into an existing project with the help of an AI, follow
[`docs/AI-INTEGRATION-GUIDE.md`](docs/AI-INTEGRATION-GUIDE.md).

The network protocol is documented in [`docs/PROTOCOL.md`](docs/PROTOCOL.md): framing, envelope,
messages, transactions, value encoding and authorization tokens.

The HTTP/JSON API for non-.NET clients (Python, JavaScript/TypeScript, Go, Java, PHP, ...) is
documented in [`docs/API.md`](docs/API.md).

**Your application's path: EF Core → RemoteSqlite → Server → ADO.NET → SQLite**

![Application integration](docs/application-integration.svg)

**Component overview and the three transports**

![Architecture overview](docs/architecture-overview.svg)

**Flow of a request, from transport selection to responses**

![Request flow](docs/request-flow.svg)

**Internal structure of a database manager**

![DatabaseManager](docs/database-manager.svg)

**Admin console and hot-reload settings**

![Admin console](docs/admin-console.svg)

**Admin console — Overview dashboard**

![Admin console dashboard](docs/admin-dashboard.png)

## What is implemented (minimum version of the specifications)

- 4-byte big-endian framing + JSON with `version`, `requestId` and `type`;
- TCP, named pipe and local transport, one session for the lifetime of the connection;
  locally the file is opened directly, with no socket or server;
- session open, `ExecuteNonQuery`, `ExecuteScalar`, `ExecuteReader` with parameters;
- SELECT results sent as schema + row blocks + end of data;
- `begin` / `commit` / `rollback` transactions with a writer lease for the whole transaction;
- per-database manager (`DatabaseManager`) with a FIFO queue, WAL enabled on open,
  `ParallelSelect` and `IsRunning` flags, request/byte/wait counters and closure after inactivity;
- parallel reads (or serialized, if the checkbox is off) and always serial writes;
- request deduplication: the server stores the last executed ids and their responses,
  so a repeated id does not re-execute the write;
- session closure and automatic rollback if the channel drops or the transaction expires;
- Blazor Server admin console on Kestrel, HTTPS, cookie login with hashed passwords;
- per-database statistics updated live in-process, with no dedicated HTTP endpoint;
- a system SQLite database for runtime settings and database properties, reloaded hot;
- simple authentication token (optional, server side);
- the server runs from the console, as a Windows service (`UseWindowsService`) and as a NuGet tool.

Deferred to later phases: TLS, binary format, advanced error handling and automatic reconnection.
`EnsureDeleted()` is not supported (the file lives on the server).

## Build and test

```bash
dotnet build SqlLiteRomote.sln
dotnet test SqlLiteRomote.sln
```

### Quick end-to-end test (single command)

`samples/RemoteSqlite.Sample` starts an in-process server on a free port, uses the real client over
TCP and verifies parameterized INSERTs, blobs, `ExecuteScalar`, block reads and a transaction
rollback. It prints `TEST OK` at the end.

```bash
dotnet run --project samples/RemoteSqlite.Sample/RemoteSqlite.Sample.csproj
```

### Test with server and client in two separate processes

1. Start the server (default port 5555, database in the folder configured in
   `appsettings.json`):

   ```bash
   dotnet run --project src/RemoteSqlite.Server/RemoteSqlite.Server.csproj
   ```

2. In another terminal start the sample in client mode:

   ```bash
   dotnet run --project samples/RemoteSqlite.Sample/RemoteSqlite.Sample.csproj -- --external --port 5555 --database app.db
   ```

   The sample will use the connection string
   `Transport=tcp;Server=127.0.0.1;Port=5555;Database=app.db;ConnectTimeout=5`.

### Test on a named pipe

Start the server as above (the pipe is enabled by default), then:

```bash
dotnet run --project samples/RemoteSqlite.WriteClient/RemoteSqlite.WriteClient.csproj -- \
  --transport pipe --pipe remotesqlite --database app.db
```

Or, with EF Core:

```bash
dotnet run --project SqlTest/SqlTest.csproj -- \
  --transport pipe --pipe remotesqlite --database efcore.db
```

### Full EF Core client (TCP, named pipe and local)

`samples/RemoteSqlite.EfCoreServerClient` is a self-contained program that uses `UseRemoteSqlite()`:
it creates the schema with `EnsureCreatedAsync()`, inserts and updates a row with `SaveChangesAsync()`
and reads with a LINQ query. It works with all three transport modes.

With the server started as above:

```bash
dotnet run --project samples/RemoteSqlite.EfCoreServerClient -- \
  --server 127.0.0.1 --port 5555 --database efcore-demo.db
```

On a named pipe:

```bash
dotnet run --project samples/RemoteSqlite.EfCoreServerClient -- \
  --transport pipe --server . --pipe remotesqlite --database efcore-demo.db
```

Locally, without starting the server:

```bash
dotnet run --project samples/RemoteSqlite.EfCoreServerClient -- \
  --transport local --database "C:\data\efcore-demo.db"
```

## NuGet packages

```bash
dotnet pack SqlLiteRomote.sln -c Release -o packages
```

The `NuGet.Config` file at the solution root registers the `packages/` folder as a
**`LocalPackages`** source: Visual Studio picks it up automatically when you open the solution.
The sample projects are not packable, so only the five real libraries appear in the feed.

To install them from Visual Studio:

1. `Tools → NuGet Package Manager → Manage NuGet Packages for Solution`;
2. in **Package source** select `LocalPackages` (if it does not appear: Options → NuGet →
   Package Sources → `+`, name `LocalPackages`, folder `packages` of the solution);
3. install `RemoteSqlite`, `RemoteSqlite.EntityFrameworkCore`, `RemoteSqlite.Engine` and,
   if you need the low-level protocol, `RemoteSqlite.Protocol`.

From the command line instead:

```bash
dotnet nuget add source <absolute-path-to-packages-folder> -n LocalPackages
dotnet add package RemoteSqlite --version 1.1.1 -s LocalPackages
```

Or individually:

```bash
dotnet pack src/RemoteSqlite.Protocol/RemoteSqlite.Protocol.csproj -c Release
dotnet pack src/RemoteSqlite.Engine/RemoteSqlite.Engine.csproj -c Release
dotnet pack src/RemoteSqlite/RemoteSqlite.csproj -c Release
dotnet pack src/RemoteSqlite.EntityFrameworkCore/RemoteSqlite.EntityFrameworkCore.csproj -c Release
dotnet pack src/RemoteSqlite.Server/RemoteSqlite.Server.csproj -c Release
```

The `RemoteSqlite.Protocol`, `RemoteSqlite.Engine` and `RemoteSqlite` packages must be published to a
NuGet feed (local reference during development: `dotnet nuget add source <folder>`).
The server is packaged as a .NET Global Tool:

```bash
dotnet tool install --global --add-source <packages-folder> RemoteSqlite.Server
remotesqlite-server
```

## Server configuration

`appsettings.json`:

```json
{
  "RemoteSqlite": {
    "BindAddress": "0.0.0.0",
    "Port": 5555,
    "EnableNamedPipes": true,
    "PipeName": "remotesqlite",
    "DatabaseDirectory": ".",
    "SystemDatabasePath": "remotesqlite-system.db",
    "Token": "",
    "QueueTimeoutSeconds": 30,
    "TransactionTimeoutSeconds": 60,
    "RowBlockSize": 256,
    "MaxCachedResponses": 256,
    "ManagerIdleTimeoutSeconds": 600
  }
}
```

`Database` in the connection string can be a name (resolved in `DatabaseDirectory`) or an
absolute path on the server. If `Token` is set, the client must send the same token.

### System database and hot-reload settings

Runtime settings (`QueueTimeoutSeconds`, `TransactionTimeoutSeconds`, `RowBlockSize`,
`MaxCachedResponses`, `ManagerIdleTimeoutSeconds`) and database properties (`ParallelSelect`,
`IsRunning`, display name) are saved in a small system SQLite database indicated by
`SystemDatabasePath` (by default `remotesqlite-system.db` inside `DatabaseDirectory`).
The service applies them hot, without a restart: a change takes effect from the next requests.
The bind address, ports, named pipes and token stay in `appsettings.json` and require a
service restart.

## Admin console

The admin console is a **Blazor Server** app hosted in the same process as the service, on a
separate Kestrel endpoint (default `127.0.0.1:5599`). It is **HTTPS only**. At startup the server
loads and validates the configured certificate and refuses to start with a clear error if it is
missing, expired, has no private key, or does not cover the configured endpoint. It never
imports certificates or requires administrator privileges at startup.

### HTTPS certificate setup

Privileged certificate operations are exposed as explicit commands of the existing .NET global
tool. Run them from an elevated terminal:

```powershell
$env:REMOTESQLITE_CERTIFICATE_PASSWORD = "<choose-a-password>"
remotesqlite-server --setup-certificate
remotesqlite-server --certificate-info
remotesqlite-server --remove-certificate
```

`--setup-certificate` is idempotent: it reuses a still-valid managed certificate, otherwise it
creates a new one, stores it in `LocalMachine\My`, exports a PFX and a public `.crt` with
restrictive ACLs, and installs local trust. It also writes the PFX path into
`Admin:CertificatePath` in `appsettings.json` and copies the password to the machine
environment, so the same setup works for both the console and the Windows service. Only
certificates registered by RemoteSqlite are ever reused or removed. The PFX password is read exclusively from the
`REMOTESQLITE_CERTIFICATE_PASSWORD` environment variable: it is never stored in `appsettings.json`,
passed as a command-line argument, or written to logs.

Common options:

| Option | Meaning |
| --- | --- |
| `--output-dir <path>` | Directory for the exported PFX and public certificate |
| `--endpoint <dns-or-ip>` | Additional SAN entry (repeatable); needed for Profile B |
| `--service-account <name>` | Windows account granted access to the private key |
| `--no-trust` | Skip local trust installation (Profile B) |

**Profile A — local machine.** The generated certificate covers `localhost`, `127.0.0.1` and
`::1`. Trust is installed locally during setup. TLS validation is never disabled.

**Profile B — LAN / Internet.** Use a certificate whose SAN contains the DNS name or IP clients
actually use, supplied by a public CA or a private corporate CA. Pass it with
`--endpoint` and `--no-trust`; distribute CA trust to clients explicitly through your own
administrative process. The autogenerated `localhost` certificate is never reused for remote
access.

Configuration in `appsettings.json`:

```json
"Admin": {
  "BindAddress": "127.0.0.1",
  "Port": 5599,
  "CertificateThumbprint": "",
  "CertificatePath": "",
  "Username": "",
  "Password": ""
}
```

`CertificateThumbprint` (a certificate in `LocalMachine\My`) is preferred over `CertificatePath`,
which is only for externally issued PFX files. Configure one of them, not both.

For local debugging only, `appsettings.Development.json` sets `Admin:UseDevelopmentCertificate` to
`true`, so Kestrel uses the ASP.NET Core development certificate (create it with
`dotnet dev-certs https`) and no managed certificate is required. Production builds keep the
strict validation described above.

### Windows installer (MSI)

For a real installation, the repository contains a WiX v3 project in `installer/`. The MSI
installs the server to `Program Files\RemoteSqlite Server`, creates the HTTPS certificate during
installation, writes its thumbprint into `appsettings.json`, registers and starts the
`RemoteSqlite Server` Windows service, and removes only its own certificate and service on
uninstall.

Prerequisites: WiX Toolset v3 (`heat.exe`, `Wix.targets`) and Visual Studio Build Tools or
Visual Studio. Build with:

```powershell
.\installer\build-installer.ps1
```

The script publishes the server and the installer actions into `installer/publish`, harvests the
files into `Components.g.wxs`, builds the MSI with `msbuild`, and copies the result to
`installer/artifacts/RemoteSqliteServerSetup.msi`. Run the MSI elevated. To target additional
DNS names or IPs (Profile B), extend the `setup` custom action in `Product.wxs` with extra
`--endpoint` arguments and remove `--no-trust` only for local installations.

### Run as a Windows service (without the MSI)

The same `RemoteSqlite.Server.exe` is both a console app and a Windows service. `Program.cs` calls
`UseWindowsService()` on Windows: when the executable is started by the Service Control Manager
there is no console window, and closing a terminal does not stop the server. The console remains
the normal mode for development (`dotnet run --project src/RemoteSqlite.Server/...`).

From an **elevated** terminal, with the server published:

```powershell
# 1. Create the HTTPS certificate. The password is read only from the environment variable.
$env:REMOTESQLITE_CERTIFICATE_PASSWORD = "<choose-a-password>"
remotesqlite-server --setup-certificate

# 2. Register the service, configure auto-start and start it.
remotesqlite-server --install-service

# 3. Check the result.
remotesqlite-server --service-status
```

Other commands: `--start-service`, `--stop-service`, `--uninstall-service`.

`--install-service` reconfigures an existing `RemoteSqlite Server` service when its executable is a
RemoteSqlite one; it refuses to overwrite a service with the same name that belongs to another
product. It also copies the certificate password to the machine environment so that the service
can read the PFX at startup. The certificate itself is managed only by `--setup-certificate`,
`--certificate-info` and `--remove-certificate` (or by the MSI); `--uninstall-service` removes
only the service and leaves the certificate and files in place.

If the service fails to start, check **Event Viewer → Windows Logs → Application** for
`RemoteSqlite.Server` errors. The most common causes are a missing certificate or a missing
`REMOTESQLITE_CERTIFICATE_PASSWORD`.

- If `Admin:Username` and `Admin:Password` are set, they are used to create the first
  user. Otherwise a random password is generated at first startup and printed to the logs
  (`Admin console credentials generated: ...`).
- Passwords are never saved in clear text: only the PBKDF2 hash produced by `PasswordHasher`
  is stored in the system database. Subsequent users must be created directly in the
  `admin_users` table of the system database.
- The console is split into three pages: **Overview** (a summary dashboard with KPIs,
  traffic per database and queue status), **Databases** (a list with status, size,
  traffic, counters, a parallel SELECT checkbox and Start/Stop buttons) and **Settings**
  (runtime parameters applied hot and service information).
- Statistics are delivered to the dashboard through an in-process event (`StatsNotifier`):
  there is no dedicated HTTP/SignalR endpoint any more, so there is no anonymous channel
  to protect. The console remains protected by cookie authentication only.
  For now, expose it only on localhost or on an internal network (default `127.0.0.1`).

### Users and database ownership

The console supports two roles. The seeded `admin` user has full access: all databases, the
global settings page and the **Users** page. Non-admin users see only the databases assigned to
them and can create, rename, start/stop and configure those databases, but cannot access global
settings or other users' data. Every user can own at most three databases by default; the limit
is stored per user and can be changed by the administrator.

The administrator creates users from the **Users** page (username, password, quota, optional
admin role), resets their passwords and activates/deactivates them. Passwords are stored only as
PBKDF2 hashes. Self-service registration is not implemented yet.

Database ownership is read-only in the console: the **Users** table shows the assigned databases,
and the user detail page lists them with links to their details. Databases become owned by a user
when that user creates them; there is no UI to reassign an existing database.

Database files created by a user are generated inside the configured `DatabaseDirectory` with a
safe name based on the username; arbitrary file paths are never accepted from the console.

### Database authorization tokens

Each database can have one or more authorization tokens. A token identifies the database and a
permission level: `ReadOnly` (SELECT only), `ReadWrite` (DML and transactions), or `Schema` (DDL
and migrations). Tokens are created from the database detail page by the administrator or by a
user who owns that database. The plaintext token is shown only once; only its SHA-256 hash is
stored. Tokens can be revoked at any time and may have an optional expiration timestamp; after
that instant the token is rejected like a revoked one. Neither affects sessions already open.

When a client connects, it passes the token in the connection string:

```
Transport=tcp;Server=127.0.0.1;Port=5555;Token=rs_xxx...;QuerySplitting=Split
```

`Database` is optional with a per-database token: the token already identifies the database.
If `Database` is present it must match, otherwise the server rejects the session. Since `Token`
is a remote keyword, `Transport` also defaults to `tcp` when omitted. The global `RemoteSqlite:Token`
from `appsettings.json` remains a master/admin token with full access. Local mode does not use
tokens because no server is involved.

The console uses a drill-down navigation: **Users → Databases → Details** for administrators
(user names link to their database list, database names link to the detail page), and
**Databases → Details** for non-admin users. The detail page shows status, counters, traffic,
queue values, `ParallelSelect`, Start/Stop, and — for administrators only — the list of users
with access to that database.

The server listens both on TCP and on the named pipe `\\.\pipe\remotesqlite` (configurable).
To use the pipe from the client:

```
Transport=pipe;Server=.;PipeName=remotesqlite;Database=app.db;Token=xxxx
```

On Windows `Server` can be the name of a remote machine (reached via SMB); on Linux the pipe is
local and `Server` is ignored.

## Transport selection (client)

The provider chooses the transport from the connection string:

- `Transport=Tcp`, `Transport=Pipe` or `Transport=Local` selects it explicitly;
- without `Transport`, a string that only describes a file (`C:\data\app.db`, or
  `Data Source=app.db;Mode=ReadWrite`) uses `Local`;
- without `Transport`, if remote keys appear (`Server`, `Port`, `PipeName`, `Token`,
  `User`, `ConnectTimeout`), the historical behaviour applies, i.e. `Tcp`.

Valid examples:

```
Transport=tcp;Server=myhost;Port=5555;Database=app.db;Token=xxxx
Transport=pipe;Server=.;PipeName=remotesqlite;Database=app.db
Transport=Local;Data Source=C:\data\app.db
Data Source=C:\data\app.db
C:\data\app.db
```

In `Local` mode the provider opens no socket and does not contact the server: it passes commands,
parameters, readers and transactions to Microsoft.Data.Sqlite through `RemoteSqlite.Engine`, the
same library used by the server. Server settings (write queue, `ParallelSelect`, Start/Stop,
request deduplication, tokens) do not apply because no server is involved. Row blocks use the
default value of 256 rows.

### Query splitting (client)

`UseQuerySplittingBehavior` is a **client-side** EF Core option: the server only receives the
already generated SQL and cannot enable it. You can configure it directly in the connection
string, without writing anything in the DbContext:

```
Data Source=app.db;QuerySplitting=Split
Transport=tcp;Server=myhost;Port=5555;Database=app.db;QuerySplitting=Split
```

Values: `Auto` (default, no change), `Single` (`SingleQuery`), `Split` (`SplitQuery`).
`UseRemoteSqlite()` reads the key and applies the behaviour automatically; the key is not passed
to Microsoft.Data.Sqlite or to the server. For a single query you can still use `.AsSplitQuery()`.

## Client-side usage

```csharp
using System.Data.Common;
using RemoteSqlite;

await using var connection = new RemoteSqliteConnection
{
    ConnectionString = "Transport=tcp;Server=myhost;Port=5555;Database=app.db;Token=xxxx"
};
await connection.OpenAsync();

await using var command = connection.CreateCommand();
command.CommandText = "INSERT INTO Items (Name) VALUES ($name);";
command.Parameters.AddWithValue("$name", "hello");
await command.ExecuteNonQueryAsync();

command.CommandText = "SELECT Id, Name FROM Items;";
await using DbDataReader reader = await command.ExecuteReaderAsync();
while (await reader.ReadAsync())
{
    Console.WriteLine($"{reader.GetInt64(0)}: {reader.GetString(1)}");
}
```

To open the same file locally just use the original SQLite string:

```csharp
await using var connection = new RemoteSqliteConnection
{
    ConnectionString = "Data Source=app.db"
};
await connection.OpenAsync();
```

To switch from the local file to the remote server you only change the connection string:
the ADO.NET and EF Core code stays identical.

### Entity Framework Core

EF Core generates SQL and executes everything through `DbConnection` / `DbCommand`. To use the
`RemoteSqlite.EntityFrameworkCore` package you only need `UseRemoteSqlite`:

```csharp
using RemoteSqlite.EntityFrameworkCore;

protected override void OnConfiguring(DbContextOptionsBuilder options)
{
    options.UseRemoteSqlite(
        "Transport=tcp;Server=myhost;Port=5555;Database=app.db");
}
```

The method configures `UseSqlite` with a `RemoteSqliteConnection` and replaces
`IRelationalDatabaseCreator` with `RemoteSqliteDatabaseCreator`, which does not cast to
`SqliteConnection`. As a result, the following work:

- `EnsureCreatedAsync()` (verified also on repeated connections);
- `SaveChanges` and LINQ queries (filters, joins, orderings, projections, pagination);
- migrations with `MigrateAsync()`;
- TCP, named pipe and local mode (`Data Source=app.db` or `Transport=Local;...`).

`EnsureDeletedAsync()` deletes the file only in local mode; with TCP and named pipe it remains
unsupported because the file belongs to the server.

Working examples: `SqlTest/Program.cs`, `samples/RemoteSqlite.EfCoreClient` and
`samples/RemoteSqlite.EfCoreServerClient` (the latter uses `UseRemoteSqlite()`).
The EF provider for SQLite can still cast to `SqliteConnection` for specific functions
(user-defined functions, extensions): in that case they must be disabled.

## Notes on implementation choices

- Each session has its own task and its own `SqliteConnection`; the database's `DatabaseManager`
  owns the queue, flags and statistics. Writes always go through the queue; reads bypass it when
  `ParallelSelect` is active, and are queued when it is not. The flag is read at request time,
  so in-flight requests are not affected by a change.
- The server decides whether a command is a write by checking that it does not start with
  `SELECT`, `EXPLAIN`, `PRAGMA` or `WITH`. For `WITH ... INSERT/UPDATE/DELETE` queries the
  command is therefore queued as a write (a conservative choice).
- Row blocks are built on the server and sent in sequence; the client collects them all before
  returning the reader, so the connection gate is released immediately and EF Core can keep a
  reader open while executing the child queries of a split query.
- Values are tagged: `null`, integers, reals, text, base64 blobs, ISO 8601 dates and booleans.

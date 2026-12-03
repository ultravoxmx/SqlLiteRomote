# RemoteSqlite

Provider ADO.NET in C# / .NET 10 per usare un file SQLite remoto senza modificare SQLite.
L'applicazione cambia solo il riferimento al pacchetto e la connection string; il server è
l'unico processo che apre il file SQLite.

## Requisiti

- .NET SDK 10.0 (verificato con 10.0.402): `dotnet build`, `dotnet test` e `dotnet pack` funzionano
  da riga di comando.
- Per aprire e compilare la soluzione **dentro Visual Studio** serve Visual Studio 18.0 o successivo:
  Visual Studio 2022 (MSBuild 17.14) non supporta il target `net10.0` e segnala `NETSDK1209`.
  Non è presente un `global.json` che vincoli l'SDK, così la CLI usa sempre l'SDK 10 installato.

## Progetti

| Progetto | Tipo | Contenuto |
| --- | --- | --- |
| `RemoteSqlite.Protocol` | libreria, pacchetto NuGet | messaggi JSON versionati, framing a 4 byte, codifica dei valori |
| `RemoteSqlite.Engine` | libreria, pacchetto NuGet | esecuzione su Microsoft.Data.Sqlite condivisa tra server e provider in modalità locale |
| `RemoteSqlite` | libreria, pacchetto NuGet | `RemoteSqliteConnection`, `Command`, `DataReader`, `Parameter`, `Transaction`, trasporti TCP, named pipe e locale |
| `RemoteSqlite.EntityFrameworkCore` | libreria, pacchetto NuGet | `UseRemoteSqlite()` e database creator custom per `EnsureCreated`/migrazioni |
| `RemoteSqlite.Security` | libreria interna | creazione, validazione ed esportazione dei certificati HTTPS |
| `RemoteSqlite.Server` | app ASP.NET Core / .NET tool | listener TCP e named pipe, sessioni, gestore per database, WAL, console di amministrazione Blazor Server |
| `RemoteSqlite.Tests` | xUnit | test di framing, connection string e end-to-end client/server |

## Architettura

I diagrammi sono in formato SVG vettoriale nella cartella `docs/` e sono renderizzati
direttamente da GitHub.

Per integrare RemoteSQLite in un progetto esistente con l'aiuto di un'AI, segui
[`docs/AI-INTEGRATION-GUIDE.md`](docs/AI-INTEGRATION-GUIDE.md).

Il protocollo di rete è documentato in [`docs/PROTOCOL.md`](docs/PROTOCOL.md): framing, envelope,
messaggi, transazioni, codifica dei valori e token di autorizzazione.

**Percorso della tua applicazione: EF Core → RemoteSqlite → Server → ADO.NET → SQLite**

![Integrazione dell'applicazione](docs/application-integration.svg)

**Panoramica dei componenti e dei tre trasporti**

![Panoramica dell'architettura](docs/architecture-overview.svg)

**Flusso di una richiesta, dalla scelta del trasporto alle risposte**

![Flusso di una richiesta](docs/request-flow.svg)

**Struttura interna del gestore di un database**

![DatabaseManager](docs/database-manager.svg)

**Console di amministrazione e impostazioni a caldo**

![Console di amministrazione](docs/admin-console.svg)

**Admin console — Overview dashboard**

![Admin console dashboard](docs/admin-dashboard.png)

## Cosa è implementato (versione minima delle specifiche)

- framing a 4 byte big-endian + JSON con `version`, `requestId` e `type`;
- trasporto TCP, named pipe e locale, una sessione per tutta la vita della connessione;
  in locale il file viene aperto direttamente, senza socket né server;
- apertura sessione, `ExecuteNonQuery`, `ExecuteScalar`, `ExecuteReader` con parametri;
- risultati SELECT inviati come schema + blocchi di righe + fine dati;
- transazioni `begin` / `commit` / `rollback` con lease dello scrittore per tutta la transazione;
- gestore per database (`DatabaseManager`) con coda FIFO, WAL attivato all'apertura,
  flag `ParallelSelect` e `IsRunning`, contatori di richieste/byte/attese e chiusura dopo inattività;
- letture in parallelo (o serializzate, se la spunta è disattivata) e scritture sempre seriali;
- deduplicazione delle richieste: il server memorizza gli ultimi id eseguiti e la risposta,
  quindi un id ripetuto non riesegue la scrittura;
- chiusura della sessione e rollback automatico se il canale cade o la transazione scade;
- console di amministrazione Blazor Server su Kestrel, HTTPS, login a cookie con password hashate;
- statistiche per database aggiornate in tempo reale in-process, senza endpoint HTTP dedicato;
- database SQLite di sistema per impostazioni runtime e proprietà dei database, rilette a caldo;
- token di autenticazione semplice (opzionale, lato server);
- server eseguibile da console, come servizio Windows (`UseWindowsService`) e come tool NuGet.

Rimandato alle fasi successive: TLS, formato binario, gestione avanzata degli errori e
riconnessione automatica. `EnsureDeleted()` non è supportato (il file è sul server).

## Build e test

```bash
dotnet build SqlLiteRomote.sln
dotnet test SqlLiteRomote.sln
```

### Test rapido end-to-end (un solo comando)

`samples/RemoteSqlite.Sample` avvia un server in-process su una porta libera, usa il client
reale su TCP e verifica INSERT con parametri, blob, `ExecuteScalar`, lettura a blocchi e
rollback di una transazione. Alla fine stampa `TEST OK`.

```bash
dotnet run --project samples/RemoteSqlite.Sample/RemoteSqlite.Sample.csproj
```

### Test con server e client in due processi separati

1. Avvia il server (porta predefinita 5555, database nella cartella configurata in
   `appsettings.json`):

   ```bash
   dotnet run --project src/RemoteSqlite.Server/RemoteSqlite.Server.csproj
   ```

2. In un altro terminale avvia il sample in modalità client:

   ```bash
   dotnet run --project samples/RemoteSqlite.Sample/RemoteSqlite.Sample.csproj -- --external --port 5555 --database app.db
   ```

   Il sample userà la connection string
   `Transport=tcp;Server=127.0.0.1;Port=5555;Database=app.db;ConnectTimeout=5`.

### Test su named pipe

Avvia il server come sopra (la pipe è attiva di default), poi:

```bash
dotnet run --project samples/RemoteSqlite.WriteClient/RemoteSqlite.WriteClient.csproj -- \
  --transport pipe --pipe remotesqlite --database app.db
```

Oppure, con EF Core:

```bash
dotnet run --project SqlTest/SqlTest.csproj -- \
  --transport pipe --pipe remotesqlite --database efcore.db
```

### Client EF Core completo (TCP, named pipe e locale)

`samples/RemoteSqlite.EfCoreServerClient` è un programma autonomo che usa `UseRemoteSqlite()`:
crea lo schema con `EnsureCreatedAsync()`, inserisce e aggiorna una riga con `SaveChangesAsync()`
e legge con una query LINQ. Funziona con tutte e tre le modalità di trasporto.

Con il server avviato come sopra:

```bash
dotnet run --project samples/RemoteSqlite.EfCoreServerClient -- \
  --server 127.0.0.1 --port 5555 --database efcore-demo.db
```

Su named pipe:

```bash
dotnet run --project samples/RemoteSqlite.EfCoreServerClient -- \
  --transport pipe --server . --pipe remotesqlite --database efcore-demo.db
```

In locale, senza avviare il server:

```bash
dotnet run --project samples/RemoteSqlite.EfCoreServerClient -- \
  --transport local --database "C:\dati\efcore-demo.db"
```

## Pacchetti NuGet

```bash
dotnet pack SqlLiteRomote.sln -c Release -o packages
```

Il file `NuGet.Config` nella radice della soluzione registra la cartella `packages/` come
sorgente **`LocalPackages`**: Visual Studio la rileva automaticamente quando apri la soluzione.
I progetti sample non sono packabili, quindi nel feed compaiono solo le cinque librerie vere.

Per installarli da Visual Studio:
1. `Strumenti → Gestore pacchetti NuGet → Gestisci i pacchetti NuGet per la soluzione`;
2. in **Origine pacchetti** seleziona `LocalPackages` (se non compare: Opzioni → NuGet →
   Origini pacchetti → `+`, nome `LocalPackages`, cartella `packages` della soluzione);
3. installa `RemoteSqlite`, `RemoteSqlite.EntityFrameworkCore`, `RemoteSqlite.Engine` e,
   se ti serve il protocollo a basso livello, `RemoteSqlite.Protocol`.

Da riga di comando, in alternativa:

```bash
dotnet nuget add source <cartella-assoluta-di-packages> -n LocalPackages
dotnet add package RemoteSqlite --version 1.1.1 -s LocalPackages
```

Oppure singolarmente:

```bash
dotnet pack src/RemoteSqlite.Protocol/RemoteSqlite.Protocol.csproj -c Release
dotnet pack src/RemoteSqlite.Engine/RemoteSqlite.Engine.csproj -c Release
dotnet pack src/RemoteSqlite/RemoteSqlite.csproj -c Release
dotnet pack src/RemoteSqlite.EntityFrameworkCore/RemoteSqlite.EntityFrameworkCore.csproj -c Release
dotnet pack src/RemoteSqlite.Server/RemoteSqlite.Server.csproj -c Release
```

I pacchetti `RemoteSqlite.Protocol`, `RemoteSqlite.Engine` e `RemoteSqlite` vanno pubblicati su un feed NuGet
(riferimento locale durante lo sviluppo: `dotnet nuget add source <cartella>`).
Il server è impacchettato come .NET Global Tool:

```bash
dotnet tool install --global --add-source <cartella-pacchetti> RemoteSqlite.Server
remotesqlite-server
```

## Configurazione server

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

`Database` nella connection string può essere un nome (risolto in `DatabaseDirectory`) o un
percorso assoluto sul server. Se `Token` è valorizzato, il client deve inviare lo stesso token.

### Database di sistema e impostazioni a caldo

Impostazioni runtime (`QueueTimeoutSeconds`, `TransactionTimeoutSeconds`, `RowBlockSize`,
`MaxCachedResponses`, `ManagerIdleTimeoutSeconds`) e proprietà dei database (`ParallelSelect`,
`IsRunning`, nome visualizzato) sono salvate in un piccolo SQLite di sistema indicato da
`SystemDatabasePath` (di default `remotesqlite-system.db` dentro `DatabaseDirectory`).
Il servizio le applica a caldo, senza riavvio: un cambiamento vale dalle richieste successive.
Indirizzo di bind, porte, named pipe e token restano in `appsettings.json` e richiedono il
riavvio del servizio.

## Console di amministrazione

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
restrictive ACLs, and installs local trust. Only certificates registered by RemoteSqlite are
ever reused or removed. The PFX password is read exclusively from the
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

- Se `Admin:Username` e `Admin:Password` sono valorizzati, vengono usati per creare il primo
  utente. Altrimenti al primo avvio viene generata una password casuale, stampata nei log
  (`Admin console credentials generated: ...`).
- Le password non vengono salvate in chiaro: nel DB di sistema è memorizzato solo l'hash
  PBKDF2 prodotto da `PasswordHasher`. Gli utenti successivi vanno creati direttamente nella
  tabella `admin_users` del DB di sistema.
- La console è divisa in tre pagine: **Panoramica** (dashboard riassuntiva con KPI, grafico
  del traffico per database e stato delle code), **Database** (elenco con stato, dimensione,
  traffico, contatori, spunta SELECT parallele e pulsanti Avvia/Ferma) e **Impostazioni**
  (parametri runtime applicati a caldo e informazioni di servizio).
- Le statistiche vengono consegnate alla dashboard tramite un evento in-process (`StatsNotifier`):
  non esiste più alcun endpoint HTTP/SignalR dedicato, quindi non c'è un canale anonimo da
  proteggere. La console resta protetta dalla sola autenticazione a cookie.
  Per ora la si esponga solo su localhost o su una rete interna (default `127.0.0.1`).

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

Il server ascolta sia su TCP sia sulla named pipe `\\.\pipe\remotesqlite` (configurabile).
Per usare la pipe dal client:

```
Transport=pipe;Server=.;PipeName=remotesqlite;Database=app.db;Token=xxxx
```

Su Windows `Server` può essere il nome di una macchina remota (raggiunta via SMB); su Linux
la pipe è locale e `Server` viene ignorato.

## Scelta del trasporto (client)

Il provider sceglie il trasporto dalla connection string:

- `Transport=Tcp`, `Transport=Pipe` o `Transport=Local` lo selezionano esplicitamente;
- senza `Transport`, una stringa che descrive solo un file (`C:\data\app.db`, oppure
  `Data Source=app.db;Mode=ReadWrite`) usa `Local`;
- senza `Transport`, se compaiono chiavi remote (`Server`, `Port`, `PipeName`, `Token`,
  `User`, `ConnectTimeout`) vale il comportamento storico, cioè `Tcp`.

Esempi validi:

```
Transport=tcp;Server=miohost;Port=5555;Database=app.db;Token=xxxx
Transport=pipe;Server=.;PipeName=remotesqlite;Database=app.db
Transport=Local;Data Source=C:\data\app.db
Data Source=C:\data\app.db
C:\data\app.db
```

In modalità `Local` il provider non apre alcun socket e non contatta il server: passa
comandi, parametri, lettori e transazioni a Microsoft.Data.Sqlite tramite
`RemoteSqlite.Engine`, la stessa libreria usata dal server. Le impostazioni del server
(coda di scrittura, `ParallelSelect`, Avvia/Ferma, deduplicazione delle richieste, token)
non si applicano perché il server non è coinvolto. I blocchi di righe usano il valore
predefinito di 256 righe.

### Split delle query (client)

`UseQuerySplittingBehavior` è un'opzione di EF Core **lato client**: il server riceve solo il
SQL già generato e non può attivarla. Puoi configurarla direttamente nella connection string,
senza scrivere nulla nel DbContext:

```
Data Source=app.db;QuerySplitting=Split
Transport=tcp;Server=miohost;Port=5555;Database=app.db;QuerySplitting=Split
```

Valori: `Auto` (default, nessuna modifica), `Single` (`SingleQuery`), `Split` (`SplitQuery`).
`UseRemoteSqlite()` legge la chiave e applica il comportamento in automatico; la chiave non
viene passata a Microsoft.Data.Sqlite né al server. Per una singola query puoi comunque usare
`.AsSplitQuery()`.

## Uso lato client

```csharp
using System.Data.Common;
using RemoteSqlite;

await using var connection = new RemoteSqliteConnection
{
    ConnectionString = "Transport=tcp;Server=miohost;Port=5555;Database=app.db;Token=xxxx"
};
await connection.OpenAsync();

await using var command = connection.CreateCommand();
command.CommandText = "INSERT INTO Items (Name) VALUES ($name);";
command.Parameters.AddWithValue("$name", "ciao");
await command.ExecuteNonQueryAsync();

command.CommandText = "SELECT Id, Name FROM Items;";
await using DbDataReader reader = await command.ExecuteReaderAsync();
while (await reader.ReadAsync())
{
    Console.WriteLine($"{reader.GetInt64(0)}: {reader.GetString(1)}");
}
```

Per aprire lo stesso file in locale basta usare la stringa SQLite originale:

```csharp
await using var connection = new RemoteSqliteConnection
{
    ConnectionString = "Data Source=app.db"
};
await connection.OpenAsync();
```

Per passare dal file locale al server remoto si cambia solo la connection string: il codice
ADO.NET e quello EF Core restano identici.

### Entity Framework Core

EF Core genera SQL ed esegue tutto tramite `DbConnection` / `DbCommand`. Per usare il pacchetto
`RemoteSqlite.EntityFrameworkCore` basta `UseRemoteSqlite`:

```csharp
using RemoteSqlite.EntityFrameworkCore;

protected override void OnConfiguring(DbContextOptionsBuilder options)
{
    options.UseRemoteSqlite(
        "Transport=tcp;Server=miohost;Port=5555;Database=app.db");
}
```

Il metodo configura `UseSqlite` con una `RemoteSqliteConnection` e sostituisce
`IRelationalDatabaseCreator` con `RemoteSqliteDatabaseCreator`, che non fa cast a
`SqliteConnection`. Di conseguenza funzionano:

- `EnsureCreatedAsync()` (verificato anche su connessioni ripetute);
- `SaveChanges` e le query LINQ (filtri, join, ordinamenti, proiezioni, paginazione);
- le migrazioni con `MigrateAsync()`;
- TCP, named pipe e modalità locale (`Data Source=app.db` oppure `Transport=Local;...`).

`EnsureDeletedAsync()` elimina il file solo in modalità locale; con TCP e named pipe resta
non supportato perché il file appartiene al server.

Esempi funzionanti: `SqlTest/Program.cs`, `samples/RemoteSqlite.EfCoreClient` e
`samples/RemoteSqlite.EfCoreServerClient` (quest'ultimo usa `UseRemoteSqlite()`).
Il provider EF per SQLite può ancora fare cast a `SqliteConnection` per funzioni specifiche
(funzioni definite dall'utente, estensioni): in quel caso vanno disattivate.

## Note sulle scelte di implementazione

- Ogni sessione ha il proprio task e la propria `SqliteConnection`; il `DatabaseManager` del
  database possiede la coda, i flag e le statistiche. Le scritture passano sempre dalla coda;
  le letture la bypassano quando `ParallelSelect` è attivo, e vengono accodate quando no.
  Il flag viene letto al momento della richiesta, quindi le richieste in corso non sono toccate
  da una modifica.
- Il server determina se un comando è una scrittura controllando che non inizi con
  `SELECT`, `EXPLAIN`, `PRAGMA` o `WITH`. Per le query `WITH ... INSERT/UPDATE/DELETE` il
  comando viene quindi messo in coda come scrittura (scelta conservativa).
- I blocchi di righe vengono costruiti sul server e inviati in sequenza; il client li raccoglie
  tutti prima di restituire il reader, così il gate della connessione viene liberato subito e
  EF Core può tenere aperto un reader mentre esegue le query figlie di uno split query.
- I valori sono taggati: `null`, interi, reali, testo, blob in base64, date ISO 8601 e booleani.

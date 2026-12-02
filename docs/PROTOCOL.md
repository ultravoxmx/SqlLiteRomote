# RemoteSQLite wire protocol (version 1)

This document describes the messages exchanged between a RemoteSQLite client and
`RemoteSqlite.Server`. The protocol is versioned and intentionally small: a 4-byte length prefix
followed by one UTF-8 JSON message, in both directions.

## 1. Transport and framing

Two transports are supported; they carry exactly the same framing:

| Transport | Default endpoint | Notes |
| --- | --- | --- |
| TCP | `host:5555` | Configurable with `RemoteSqlite:Port` / `RemoteSqlite:BindAddress`. |
| Named pipe | `\\.\pipe\remotesqlite` | Windows only; configurable with `RemoteSqlite:PipeName`. |

Each frame is:

```
[ 4 bytes: payload length, big-endian, signed int32 ][ payload: UTF-8 JSON ]
```

Rules:

- The length must be greater than `0` and no larger than `64 * 1024 * 1024` bytes
  (`ProtocolConstants.MaxMessageSize`). Otherwise the receiver raises a `ProtocolException`.
- The payload must be a single JSON object deserializable as `ProtocolMessage`.
- A stream closing at a frame boundary means normal end of session; closing in the middle of a
  frame is a protocol error.
- The framing does **not** provide encryption or authentication by itself. Use a trusted network
  or an external tunnel. The admin console uses a separate HTTPS endpoint.

## 2. Common envelope

Every message shares these three fields:

| Field | JSON name | Type | Meaning |
| --- | --- | --- | --- |
| Version | `version` | int | Protocol version. Must be `1`. |
| Request id | `requestId` | string | Client-generated correlation id (GUID in the bundled client). The server echoes it in replies. |
| Type | `type` | string | Discriminator that selects the concrete message class. |

JSON settings: web defaults (camelCase names), `JsonStringEnumConverter` for enums, and
`WhenWritingNull` so absent optional fields are omitted.

The server validates `version` on every incoming message and rejects a mismatch with
`UnsupportedProtocolVersionException`.

## 3. Authentication and the session header

Authentication happens **once**, at the start of the session. The client sends an
`open_session` message whose envelope carries the credentials. This is the protocol's session
header: after it is accepted, the connection is bound to one database and one permission set, and
the token is **not repeated** in subsequent messages.

### `open_session` (client → server)

```json
{
  "version": 1,
  "requestId": "d3f1a1e6b2c94f0a9c0b6b0e7d3a4c11",
  "type": "open_session",
  "database": "app.db",
  "user": null,
  "password": null,
  "token": "rs_N2I1dG-I-gBqToZHI7gqbBTjkbeNvsjRFlhI6QCGo9M"
}
```

Fields:

- `database`: optional when a per-database token is used. A relative name is resolved against the
  server's `DatabaseDirectory`; an absolute path is used as-is.
- `token`: the authorization token from the client connection string.
- `user` / `password`: fields kept for compatibility; currently unused.

Token resolution on the server:

1. If `token` matches the global `RemoteSqlite:Token`, it is a **master token**: any database is
   allowed with full (`Schema`) permission.
2. Otherwise, if `token` is present, the server computes its SHA-256 hash and looks it up in the
   `database_tokens` table where `revoked_at IS NULL`. A match supplies both the database path and
   the permission:
   - `ReadOnly`: reads only;
   - `ReadWrite`: reads, writes and transactions;
   - `Schema`: reads, writes, DDL and EF Core migrations.
3. An unknown or revoked token produces an `error_response` with message
   `Invalid authentication token.` and the session is closed.
4. If a per-database token is used and `database` is also present, the resolved database must
   match the token's database; otherwise the server rejects the session with
   `The token is not valid for the requested database.`
5. With a master token, `database` is required. With a per-database token, `database` may be
   omitted entirely.

The token is stored on the server only as a SHA-256 hash, is shown in plaintext only once at
creation and can be revoked. A token may also have an optional expiration timestamp: if it is set
and the current time is past it, resolution fails exactly as for a revoked token. Revocation and
expiration affect new sessions; a session already open keeps its permission until it disconnects.
In local mode there is no server and tokens are not used.

### `open_session_response` (server → client)

```json
{
  "version": 1,
  "requestId": "d3f1a1e6b2c94f0a9c0b6b0e7d3a4c11",
  "type": "open_session_response",
  "serverVersion": "1.0"
}
```

## 4. Commands and responses

### `execute` (client → server)

```json
{
  "version": 1,
  "requestId": "b19c0d6f4a4f4e2a8d0a3a1f2e5b6c70",
  "type": "execute",
  "sql": "INSERT INTO Items (Name) VALUES ($name);",
  "executionKind": "NonQuery",
  "transactionId": null,
  "parameters": [
    {
      "name": "$name",
      "value": { "kind": "Text", "value": "ciao" },
      "dbType": "String"
    }
  ]
}
```

Fields:

- `sql`: SQL text. Only `CommandType.Text` is supported by the bundled provider.
- `executionKind`: `NonQuery`, `Scalar` or `Reader`.
- `transactionId`: present when the command belongs to an active transaction.
- `parameters`: ordered list of `ParameterData` entries (`name`, tagged `value`, optional `dbType`).

The server classifies the SQL as read, write or schema and checks it against the session token's
permission before execution. Writes and schema changes are routed through the database's FIFO
queue; reads bypass it when `ParallelSelect` is enabled for that database.

### Responses by execution kind

| Execution kind | Response sequence |
| --- | --- |
| `NonQuery` | `non_query_response` |
| `Scalar` | `scalar_response` |
| `Reader` | `schema_response`, then zero or more `row_block_response`, then `end_of_data_response` |

Example reader sequence:

```json
{"version":1,"requestId":"r1","type":"schema_response","columns":[
  {"name":"Id","dataTypeName":"INTEGER","clrTypeName":"System.Int64, System.Private.CoreLib, ..."},
  {"name":"Name","dataTypeName":"TEXT","clrTypeName":"System.String, System.Private.CoreLib, ..."}
]}
```

```json
{"version":1,"requestId":"r1","type":"row_block_response","rows":[
  [{"kind":"Integer","value":1},{"kind":"Text","value":"ciao"}]
]}
```

```json
{"version":1,"requestId":"r1","type":"end_of_data_response","rowCount":1}
```

Related response fields:

| Message | Fields |
| --- | --- |
| `non_query_response` | `affectedRows` (int) |
| `scalar_response` | `value` (tagged `ValueData`) |
| `schema_response` | `columns`: array of `{ name, dataTypeName, clrTypeName }` |
| `row_block_response` | `rows`: array of rows, each row an array of tagged values |
| `end_of_data_response` | `rowCount` (int) |

The client reads all row blocks before returning a reader to the caller. This keeps the request
gate free and allows EF Core split queries to keep a parent reader open while issuing child
queries on the same connection. The wire format is still sequential blocks.

## 5. Transactions

```
client                          server
  |-- begin_transaction -------->|
  |<-- transaction_started_response (transactionId)
  |-- execute (transactionId) -->|
  |-- commit_transaction ------->|
  |<-- ok_response ("Committed")|
```

| Message | Direction | Fields |
| --- | --- | --- |
| `begin_transaction` | client → server | `isolationLevel` (string enum, default `Serializable`) |
| `transaction_started_response` | server → client | `transactionId` |
| `commit_transaction` | client → server | `transactionId` |
| `rollback_transaction` | client → server | `transactionId` |
| `ok_response` | server → client | `message` (`"Committed"`, `"Rolled back"` or `"Session closed"`) |

A transaction obtains a writer lease that keeps the database's single worker reserved until
commit or rollback, so the write lock is held for the whole transaction. A token without write
permission cannot start a transaction.

## 6. Closing and errors

`close_session` (client → server) has no extra fields and is answered with
`ok_response` whose `message` is `"Session closed"`.

Any failure is reported with `error_response`:

```json
{
  "version": 1,
  "requestId": "b19c0d6f4a4f4e2a8d0a3a1f2e5b6c70",
  "type": "error_response",
  "message": "The token grants ReadOnly access; Write operations are not allowed.",
  "sqliteErrorCode": null,
  "nativeErrorCode": 0
}
```

| Field | Meaning |
| --- | --- |
| `message` | Human-readable diagnostic. |
| `sqliteErrorCode` | Set for `SqliteException`; `SQLITE_BUSY` for queue timeouts; `DATABASE_STOPPED` when a database is stopped; `null` for authorization and generic errors. |
| `nativeErrorCode` | Numeric SQLite error code, otherwise `0`. |

The client maps `error_response` to `RemoteSqliteException`.

## 7. Value encoding (`ValueData`)

Values are tagged so the receiver can reconstruct the original type.

| `kind` | `value` representation |
| --- | --- |
| `Null` | omitted |
| `Integer` | JSON number, read as `Int64` |
| `Real` | JSON number, read as `Double` |
| `Text` | JSON string |
| `Blob` | base64 string |
| `DateTime` | ISO 8601 / round-trip string |
| `Boolean` | JSON boolean |

`decimal`, `Guid`, `TimeSpan` and `char` are transported as `Text`.

## 8. Request id and deduplication

The server keeps the last `MaxCachedResponses` request ids and their responses. Re-sending the
same `requestId` replays the cached response instead of executing the command again. This makes a
retried write idempotent. The cache is per client session.

## 9. Message type reference

| `type` | Direction | Purpose |
| --- | --- | --- |
| `open_session` | → server | Start a session; carries the database and token header. |
| `open_session_response` | → client | Session accepted. |
| `execute` | → server | Run one SQL statement. |
| `non_query_response` | → client | Affected rows. |
| `scalar_response` | → client | One tagged value. |
| `schema_response` | → client | Result columns. |
| `row_block_response` | → client | A block of rows. |
| `end_of_data_response` | → client | End of a reader result. |
| `begin_transaction` | → server | Start a transaction. |
| `transaction_started_response` | → client | Transaction id. |
| `commit_transaction` | → server | Commit a transaction. |
| `rollback_transaction` | → server | Roll back a transaction. |
| `close_session` | → server | End the session. |
| `ok_response` | → client | Generic success. |
| `error_response` | → client | Generic failure. |

All type strings are defined in `MessageTypes`.

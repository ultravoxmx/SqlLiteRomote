# RemoteSqlite HTTP API (v1)

Status: **proposal / planned**

An HTTP/JSON API that lets applications written in any language (Python,
JavaScript/TypeScript, Go, Java, PHP, ...) use RemoteSqlite. It is an additional access
channel: the .NET client, the TCP protocol, named pipes and local mode remain unchanged.

The wire protocol is still documented in [`PROTOCOL.md`](PROTOCOL.md). This document
describes the language-neutral HTTP surface built on top of the same execution engine.

## Goals

- Multi-language access over HTTPS and JSON.
- Reuse of the existing tokens, permission levels, per-database queue, transactions and
  statistics.
- An OpenAPI contract that can generate clients and SDKs.
- No duplication of the SQL execution logic.

## Endpoints

| Method | Endpoint | Purpose |
| --- | --- | --- |
| `POST` | `/api/v1/sessions` | Open a session on a database |
| `DELETE` | `/api/v1/sessions/{sessionId}` | Close the session |
| `POST` | `/api/v1/sessions/{sessionId}/execute` | Execute SQL |
| `POST` | `/api/v1/sessions/{sessionId}/transactions` | Begin a transaction |
| `POST` | `/api/v1/sessions/{sessionId}/transactions/{txId}/commit` | Commit |
| `POST` | `/api/v1/sessions/{sessionId}/transactions/{txId}/rollback` | Roll back |
| `GET` | `/api/v1/health` | Health check, no authentication |
| `GET` | `/openapi/v1.json` | OpenAPI document |

## Authentication

Header:

```http
Authorization: Bearer rs_...
```

- A per-database token identifies both the database and the permission level
  (`ReadOnly`, `ReadWrite` or `Schema`).
- The global master token (`RemoteSqlite:Token`) requires `database` in the request body.
- Revocation and expiration behave exactly as in the TCP protocol.
- Only `/api/v1/health` is anonymous.

## Opening a session

```http
POST /api/v1/sessions
Authorization: Bearer rs_...
Content-Type: application/json

{ "database": "app.db" }
```

`database` is optional when a per-database token is used. Response `201 Created`:

```json
{
  "sessionId": "8f2c...",
  "database": "app.db",
  "permission": "ReadWrite",
  "serverVersion": "1.1"
}
```

## Executing SQL

```http
POST /api/v1/sessions/{sessionId}/execute
Authorization: Bearer rs_...
Content-Type: application/json

{
  "sql": "SELECT Id, Name FROM Items WHERE Score > $min",
  "mode": "reader",
  "parameters": [
    { "name": "$min", "value": 1.0 }
  ]
}
```

Supported modes:

| `mode` | Response |
| --- | --- |
| `nonquery` | `{ "affectedRows": 1 }` |
| `scalar` | `{ "value": { "kind": "Text", "value": "ciao" } }` |
| `reader` | `{ "columns": [...], "rows": [...], "rowCount": 1 }` |

`reader` example:

```json
{
  "columns": [
    { "name": "Id", "dataTypeName": "Int64" },
    { "name": "Name", "dataTypeName": "String" }
  ],
  "rows": [
    [ { "kind": "Integer", "value": 1 }, { "kind": "Text", "value": "ciao" } ]
  ],
  "rowCount": 1,
  "truncated": false
}
```

Parameters accept native JSON values (`1`, `1.5`, `"text"`, `true`, `null`) and the
tagged `{ "kind": "...", "value": ... }` form for blobs, dates and special cases (see
[`PROTOCOL.md`](PROTOCOL.md), section 7). The optional `Idempotency-Key` header reuses the
existing request deduplication.

## Transactions

```http
POST /api/v1/sessions/{sessionId}/transactions
Content-Type: application/json

{ "isolationLevel": "Serializable" }
```

Response:

```json
{ "transactionId": "..." }
```

Subsequent executions on the same session automatically use the active transaction.
Commit and rollback require the `transactionId` to avoid accidental operations. If the
session expires or the client disappears, the transaction is rolled back and the writer
lease is released.

## Errors

Errors use `application/problem+json`:

```json
{
  "type": "https://remotesqlite/errors/forbidden",
  "title": "Forbidden",
  "status": 403,
  "detail": "The token grants ReadOnly access; Write operations are not allowed.",
  "sqliteErrorCode": null,
  "nativeErrorCode": 0
}
```

| HTTP | Case |
| --- | --- |
| `400` | Invalid request or invalid SQL |
| `401` | Missing, invalid, revoked or expired token |
| `403` | Insufficient permission or database mismatch |
| `404` | Unknown session or transaction |
| `409` | Database stopped or transaction already active |
| `422` | SQLite constraint violation |
| `503` | Queue full or timeout (`SQLITE_BUSY`) |

## Configuration

```json
"Api": {
  "Enabled": true,
  "BindAddress": "127.0.0.1",
  "Port": 5600,
  "SessionIdleTimeoutSeconds": 300,
  "MaxRows": 10000,
  "AllowedOrigins": []
}
```

- A separate HTTPS listener from the admin console (`5599`) and the SQL TCP listener
  (`5555`).
- Reuses the admin-managed certificate when it covers the API endpoint.
- For LAN/Internet exposure the existing Profile B applies; `Api:PublicEndpoint` lets the
  certificate be validated against the DNS name or IP clients actually use.
- `Enabled=false` by default in code so upgrades keep their current behaviour; the
  packaged `appsettings.json` enables it on localhost.
- `MaxRows` caps `reader` results; `AllowedOrigins` enables CORS only when needed.

## Isolation and security

With two Kestrel listeners, routes are global: middleware limits what is reachable on each
port.

- API port `5600`: only `/api/*`, `/openapi/*` and `/health`.
- Admin port `5599`: no `/api/*`.
- The Blazor admin console is not reachable from the API port.
- Limits on request body size and row count.
- No secrets in logs; tokens are still stored only as SHA-256 hashes.

## Implementation plan

1. Extract `RemoteSession` from `SessionHandler` (open, execute, transactions, lease,
   timeout, cache).
2. Make `SessionHandler` delegate to the new core without changing TCP behaviour.
3. Add `ApiSessionRegistry` with idle expiration and automatic rollback.
4. Add Minimal API endpoints, error mapping and OpenAPI.
5. Configure the separate HTTPS listener and the per-port route filter.
6. Add documentation and Python/Node samples.
7. Add HTTP integration tests and verify `dotnet build` + `dotnet test`.

## Acceptance criteria

- A Python/Node/curl client can run CRUD and transactions with no .NET dependency.
- `ReadOnly`, `ReadWrite` and `Schema` permissions behave as in the .NET client.
- An expired session rolls back and releases the writer lease.
- The admin console is not reachable on the API port.
- OpenAPI is downloadable and usable to generate SDKs.
- No regression in TCP, named pipes, local mode or EF Core.

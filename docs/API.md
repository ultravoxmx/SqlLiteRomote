# RemoteSqlite HTTP API (v1)

Status: **proposal / planned**

An HTTP/JSON API that lets applications written in any language (Python,
JavaScript/TypeScript, Go, Java, PHP, ...) use RemoteSqlite. It is an additional access
channel: the .NET client, the TCP protocol, named pipes and local mode remain unchanged.

The wire protocol is still documented in [`PROTOCOL.md`](PROTOCOL.md). This document
describes the language-neutral HTTP surface built on top of the same execution engine.
Client examples are included for curl, Python, JavaScript/TypeScript, Go, Java and PHP.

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

## Client examples

> The API is still a proposal. These snippets describe the intended contract and can become
> acceptance tests once the endpoints are implemented.

All examples follow the same flow:

1. `POST /api/v1/sessions` to open a session.
2. `POST /api/v1/sessions/{id}/execute` one or more times.
3. `DELETE /api/v1/sessions/{id}` to close the session.

Replace `rs_...` with a token created in the admin console. The default API endpoint is
`https://localhost:5600`. The snippets disable TLS verification only to work with the local
development certificate; in production trust the RemoteSqlite CA or a public CA.

### curl

```bash
BASE=https://localhost:5600
TOKEN=rs_...

SESSION_ID=$(curl -sk -X POST "$BASE/api/v1/sessions" \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"database":"app.db"}' | jq -r .sessionId)

curl -sk -X POST "$BASE/api/v1/sessions/$SESSION_ID/execute" \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{
        "sql": "INSERT INTO Items (Name) VALUES ($name);",
        "mode": "nonquery",
        "parameters": [ { "name": "$name", "value": "hello" } ]
      }'

curl -sk -X POST "$BASE/api/v1/sessions/$SESSION_ID/execute" \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"sql":"SELECT Id, Name FROM Items;","mode":"reader"}'

curl -sk -X DELETE "$BASE/api/v1/sessions/$SESSION_ID" \
  -H "Authorization: Bearer $TOKEN"
```

The `jq` dependency is only used to extract `sessionId`; any JSON parser works.

### Python

```python
import requests

BASE = "https://localhost:5600"
TOKEN = "rs_..."
HEADERS = {
    "Authorization": f"Bearer {TOKEN}",
    "Content-Type": "application/json",
}
VERIFY = False  # local development certificate only

session = requests.post(
    f"{BASE}/api/v1/sessions",
    headers=HEADERS,
    json={"database": "app.db"},
    verify=VERIFY,
).json()
session_id = session["sessionId"]

try:
    insert = requests.post(
        f"{BASE}/api/v1/sessions/{session_id}/execute",
        headers=HEADERS,
        json={
            "sql": "INSERT INTO Items (Name) VALUES ($name);",
            "mode": "nonquery",
            "parameters": [{"name": "$name", "value": "hello"}],
        },
        verify=VERIFY,
    ).json()
    print("affected rows:", insert["affectedRows"])

    reader = requests.post(
        f"{BASE}/api/v1/sessions/{session_id}/execute",
        headers=HEADERS,
        json={"sql": "SELECT Id, Name FROM Items;", "mode": "reader"},
        verify=VERIFY,
    ).json()
    for row in reader["rows"]:
        print(row)
finally:
    requests.delete(
        f"{BASE}/api/v1/sessions/{session_id}",
        headers=HEADERS,
        verify=VERIFY,
    )
```

A transaction uses the same session. The `session_id`, `BASE`, `HEADERS` and `VERIFY`
variables come from the snippet above:

```python
tx = requests.post(
    f"{BASE}/api/v1/sessions/{session_id}/transactions",
    headers=HEADERS,
    json={"isolationLevel": "Serializable"},
    verify=VERIFY,
).json()

try:
    requests.post(
        f"{BASE}/api/v1/sessions/{session_id}/execute",
        headers=HEADERS,
        json={
            "sql": "INSERT INTO Items (Name) VALUES ($name);",
            "mode": "nonquery",
            "parameters": [{"name": "$name", "value": "in-transaction"}],
        },
        verify=VERIFY,
    ).raise_for_status()

    requests.post(
        f"{BASE}/api/v1/sessions/{session_id}/transactions/{tx['transactionId']}/commit",
        headers=HEADERS,
        verify=VERIFY,
    ).raise_for_status()
except Exception:
    requests.post(
        f"{BASE}/api/v1/sessions/{session_id}/transactions/{tx['transactionId']}/rollback",
        headers=HEADERS,
        verify=VERIFY,
    ).raise_for_status()
    raise
```

### JavaScript / TypeScript

Node 18+ or a modern browser. In a browser, enable CORS with `Api:AllowedOrigins`.

```ts
const BASE = "https://localhost:5600";
const TOKEN = "rs_...";

async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  const response = await fetch(`${BASE}${path}`, {
    ...init,
    headers: {
      Authorization: `Bearer ${TOKEN}`,
      "Content-Type": "application/json",
      ...(init.headers ?? {}),
    },
  });

  if (!response.ok) {
    throw new Error(`${response.status} ${await response.text()}`);
  }

  return response.status === 204 ? (undefined as T) : (await response.json()) as T;
}

const session = await api<{ sessionId: string }>("/api/v1/sessions", {
  method: "POST",
  body: JSON.stringify({ database: "app.db" }),
});

try {
  const insert = await api<{ affectedRows: number }>(
    `/api/v1/sessions/${session.sessionId}/execute`,
    {
      method: "POST",
      body: JSON.stringify({
        sql: "INSERT INTO Items (Name) VALUES ($name);",
        mode: "nonquery",
        parameters: [{ name: "$name", value: "hello" }],
      }),
    },
  );
  console.log("affected rows:", insert.affectedRows);

  const reader = await api<{ rows: unknown[][] }>(
    `/api/v1/sessions/${session.sessionId}/execute`,
    {
      method: "POST",
      body: JSON.stringify({ sql: "SELECT Id, Name FROM Items;", mode: "reader" }),
    },
  );
  console.log(reader.rows);
} finally {
  await api(`/api/v1/sessions/${session.sessionId}`, { method: "DELETE" });
}
```

For a self-signed local certificate in Node, set `NODE_EXTRA_CA_CERTS=path/to/ca.crt`
instead of disabling TLS verification.

### Go

```go
package main

import (
	"bytes"
	"crypto/tls"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
)

const (
	baseURL = "https://localhost:5600"
	token   = "rs_..."
)

type client struct {
	http *http.Client
}

func (c *client) do(method, path string, body any, out any) error {
	var reader io.Reader
	if body != nil {
		data, err := json.Marshal(body)
		if err != nil {
			return err
		}
		reader = bytes.NewReader(data)
	}

	req, err := http.NewRequest(method, baseURL+path, reader)
	if err != nil {
		return err
	}
	req.Header.Set("Authorization", "Bearer "+token)
	req.Header.Set("Content-Type", "application/json")

	res, err := c.http.Do(req)
	if err != nil {
		return err
	}
	defer res.Body.Close()

	if res.StatusCode >= 300 {
		data, _ := io.ReadAll(res.Body)
		return fmt.Errorf("%s: %s", res.Status, data)
	}
	if out != nil {
		return json.NewDecoder(res.Body).Decode(out)
	}
	return nil
}

func main() {
	c := &client{http: &http.Client{
		// Local development certificate only.
		Transport: &http.Transport{
			TLSClientConfig: &tls.Config{InsecureSkipVerify: true},
		},
	}}

	var session struct {
		SessionID string `json:"sessionId"`
	}
	if err := c.do("POST", "/api/v1/sessions",
		map[string]any{"database": "app.db"}, &session); err != nil {
		panic(err)
	}
	defer c.do("DELETE", "/api/v1/sessions/"+session.SessionID, nil, nil)

	var result struct {
		AffectedRows int `json:"affectedRows"`
	}
	err := c.do("POST", "/api/v1/sessions/"+session.SessionID+"/execute",
		map[string]any{
			"sql":        "INSERT INTO Items (Name) VALUES ($name);",
			"mode":       "nonquery",
			"parameters": []map[string]any{{"name": "$name", "value": "hello"}},
		}, &result)
	if err != nil {
		panic(err)
	}
	fmt.Println("affected rows:", result.AffectedRows)
}
```

### Java

Java 11+ `HttpClient`; the text block below requires Java 15+. The snippet uses Jackson to
parse the response; swap in Gson or another JSON library if you prefer.

```java
import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.ObjectMapper;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;

public final class RemoteSqliteExample {
    private static final String BASE = "https://localhost:5600";
    private static final String TOKEN = "rs_...";

    private static HttpResponse<String> post(HttpClient client, String path, String json)
            throws Exception {
        HttpRequest request = HttpRequest.newBuilder(URI.create(BASE + path))
                .header("Authorization", "Bearer " + TOKEN)
                .header("Content-Type", "application/json")
                .POST(HttpRequest.BodyPublishers.ofString(json))
                .build();
        return client.send(request, HttpResponse.BodyHandlers.ofString());
    }

    public static void main(String[] args) throws Exception {
        // For the local development certificate, configure an SSLContext instead of
        // disabling verification. In production, use a trusted CA.
        HttpClient client = HttpClient.newHttpClient();

        String sessionJson = post(client, "/api/v1/sessions",
                "{\"database\":\"app.db\"}").body();
        JsonNode session = new ObjectMapper().readTree(sessionJson);
        String sessionId = session.get("sessionId").asText();

        String body = """
                {
                  "sql": "INSERT INTO Items (Name) VALUES ($name);",
                  "mode": "nonquery",
                  "parameters": [ { "name": "$name", "value": "hello" } ]
                }
                """;

        System.out.println(post(client,
                "/api/v1/sessions/" + sessionId + "/execute", body).body());
    }
}
```

### PHP

Requires `ext-curl`.

```php
<?php
$base = "https://localhost:5600";
$token = getenv("REMOTESQLITE_TOKEN") ?: "rs_...";

function api(string $method, string $path, ?array $body = null): array
{
    global $base, $token;

    $ch = curl_init($base . $path);
    curl_setopt_array($ch, [
        CURLOPT_CUSTOMREQUEST => $method,
        CURLOPT_HTTPHEADER => [
            "Authorization: Bearer " . $token,
            "Content-Type: application/json",
        ],
        CURLOPT_RETURNTRANSFER => true,
        // Local development certificate only; use CURLOPT_CAINFO in production.
        CURLOPT_SSL_VERIFYPEER => false,
    ]);

    if ($body !== null) {
        curl_setopt($ch, CURLOPT_POSTFIELDS, json_encode($body, JSON_THROW_ON_ERROR));
    }

    $response = curl_exec($ch);
    if ($response === false) {
        throw new RuntimeException(curl_error($ch));
    }

    $status = curl_getinfo($ch, CURLINFO_RESPONSE_CODE);
    curl_close($ch);

    if ($status >= 300) {
        throw new RuntimeException("HTTP $status: $response");
    }

    return $response === "" ? [] : json_decode($response, true, 512, JSON_THROW_ON_ERROR);
}

$session = api("POST", "/api/v1/sessions", ["database" => "app.db"]);

try {
    $result = api("POST", "/api/v1/sessions/{$session['sessionId']}/execute", [
        "sql" => 'INSERT INTO Items (Name) VALUES ($name);',
        "mode" => "nonquery",
        "parameters" => [["name" => '$name', "value" => "hello"]],
    ]);
    echo "affected rows: {$result['affectedRows']}\n";
} finally {
    api("DELETE", "/api/v1/sessions/{$session['sessionId']}");
}
```

### Generated clients

Instead of writing a client by hand, generate one from the OpenAPI document:

```bash
openapi-generator-cli generate \
  -i https://localhost:5600/openapi/v1.json \
  -g python \
  -o clients/python
```

The same contract can generate TypeScript, Go, Java, PHP, C#, Kotlin, Rust and other clients.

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

# Running the gateway locally

Run these commands from the repository root. [Project overview](../README.md) · [HTTP reference](api-contract.md)

## Requirements

- .NET 10 SDK for host builds and tests. Compose builds the services with the SDK in Docker.
- Docker with Compose
- `openssl`
- macOS/Linux: Bash, `curl`, `python3`
- Windows: PowerShell (5.1 or 7), `curl.exe` (bundled with Windows 10 and later)

## Start and check the demo

```bash
./scripts/up.sh
./scripts/smoke.sh
```

On Windows, run the matching scripts in PowerShell.

```powershell
./scripts/up.ps1
./scripts/smoke.ps1
```

On Windows, `openssl` comes from Git for Windows or
`winget install OpenSSL.OpenSSL`. WSL2 and Git Bash can run the bash scripts
unchanged.

The script creates a gitignored `.env` with development-only secrets if needed, generates
the local CA/server/client certificates, renders the Keycloak realm from its
environment-substituted template, starts Compose, and waits for `/health/ready`.

Direct `docker compose up` works after that first bootstrap.

| Service | URL |
|---|---|
| Gateway | http://localhost:8090 |
| Scalar API docs | http://localhost:8090/scalar |
| OpenAPI v1 / v2 | http://localhost:8090/openapi/v1.json, `/openapi/v2.json` |
| Keycloak | http://localhost:8081 (realm `api-showcase`) |
| Upstream (mTLS only) | https://localhost:8443 |

The gateway uses host port **8090** by default because 8080 is commonly occupied by local
development tools; the container still listens on 8080. Gateway and Keycloak ports are
published on **loopback only** (`127.0.0.1`), not all interfaces. Local Compose runs the
gateway as `Development` so developer docs and detailed readiness are available; a
Production deployment maps none of the docs endpoints and returns only an overall health
status.

## Get a token and call the API

```bash
TOKEN=$(./scripts/get-token.sh records-reader)

curl -s http://localhost:8090/v1/persons/PER-000001 \
  -H "Authorization: Bearer $TOKEN"
```

```powershell
$TOKEN = ./scripts/get-token.ps1 records-reader

curl.exe -s http://localhost:8090/v1/persons/PER-000001 `
  -H "Authorization: Bearer $TOKEN"
```

```json
{
  "personId": "PER-000001",
  "fullName": "Marcus P. Farrell",
  "dateOfBirth": "1970-12-02",
  "exposureCount": 3,
  "lastExposureDate": "2020-07-06"
}
```

## Authorization examples

```bash
LIMITED=$(./scripts/get-token.sh records-reader-limited)
NOSCOPE=$(./scripts/get-token.sh records-no-scope)
WRITER=$(./scripts/get-token.sh records-writer)

# Wrong scope: 403
curl -i http://localhost:8090/v1/persons/PER-000001 \
  -H "Authorization: Bearer $NOSCOPE"

# Limited client, non-entitled person: 404 (existence is not disclosed)
curl -i http://localhost:8090/v1/persons/PER-000100 \
  -H "Authorization: Bearer $LIMITED"
```

## Correction request and replay

Corrections require the separate **`corrections:write`** scope. A read-only token gets
403 even though it can read the record. The dedicated `records-writer` client carries the
write scope; `records-reader` does not.

```bash
WRITER=$(./scripts/get-token.sh records-writer)
KEY="demo-$(date +%s)"
BODY='{"reason":"The exposure location on this record is incorrect."}'

curl -i -X POST http://localhost:8090/v1/persons/PER-000001/correction-requests \
  -H "Authorization: Bearer $WRITER" \
  -H "Idempotency-Key: $KEY" \
  -H "Content-Type: application/json" \
  -d "$BODY"

# Same key and body: 201 with the original request ID and Idempotency-Replayed: true
curl -i -X POST http://localhost:8090/v1/persons/PER-000001/correction-requests \
  -H "Authorization: Bearer $WRITER" \
  -H "Idempotency-Key: $KEY" \
  -H "Content-Type: application/json" \
  -d "$BODY"

# 201 carries Location: /v1/correction-requests/{requestId}; the owner can GET it
curl -i "http://localhost:8090/v1/correction-requests/<requestId>" \
  -H "Authorization: Bearer $WRITER"

# A read-only token cannot submit or read corrections: 403
curl -i -X POST http://localhost:8090/v1/persons/PER-000001/correction-requests \
  -H "Authorization: Bearer $TOKEN" \
  -H "Idempotency-Key: read-only" \
  -H "Content-Type: application/json" \
  -d "$BODY"
```

A successful `201` returns the full correction representation, not just an ID:

```json
{
  "requestId": "0ee1dbc638284e7cb39a0ac329cef1ea",
  "personId": "PER-000001",
  "status": "submitted",
  "createdAt": "2026-12-11T16:05:00.0000000+00:00"
}
```

The same representation is returned by the owner-only GET. The correction is stored
locally. It is **never** written through to the upstream. The idempotency key is scoped to
client, versioned operation, person and key for 24 hours. URL casing and a trailing slash
do not change the operation. Using the key for a different person creates a separate request.

## Prove mTLS is enforced

```bash
# Fails: no client certificate
curl --cacert certs/ca.crt https://localhost:8443/health/live

# Succeeds: gateway-issued development client certificate
curl --cacert certs/ca.crt --cert certs/gateway.crt --key certs/gateway.key \
  https://localhost:8443/health/live
```

## Inspect the audit/outbox store

```bash
VOLUME=$(docker inspect "$(docker compose ps -q gateway)" --format '{{range .Mounts}}{{if eq .Destination "/data"}}{{.Name}}{{end}}{{end}}')
docker run --rm -v "$VOLUME:/data:ro" alpine:3.20 sh -c \
  'apk add -q sqlite >/dev/null; sqlite3 /data/gateway.db \
   "select outcome,status_code,person_id,client_id from audit_log order by occurred_at desc limit 10;"'
```

## Stop or reset

The first command preserves data. The last two commands delete the demo database and local credentials.

```bash
./scripts/down.sh
docker compose down -v     # remove the SQLite volume
rm -rf certs .generated .env   # regenerate local secrets/certs on next up
```

## Development commands

```bash
./scripts/gen-certs.sh          # generate local CA/server/client certs
./scripts/render-realm.sh       # render realm from .env
./scripts/up.sh                 # bootstrap + compose up + wait for readiness
./scripts/get-token.sh records-reader
./scripts/down.sh
./scripts/smoke.sh              # end-to-end checks against the running stack

# Windows PowerShell mirrors (same names, .ps1 extension):
# ./scripts/gen-certs.ps1, ./scripts/render-realm.ps1, ./scripts/up.ps1,
# ./scripts/get-token.ps1 records-reader, ./scripts/down.ps1, ./scripts/smoke.ps1

dotnet build -c Release
dotnet test tests/Gateway.UnitTests/Gateway.UnitTests.csproj
dotnet test tests/Gateway.IntegrationTests/Gateway.IntegrationTests.csproj
dotnet format --verify-no-changes
dotnet tool restore
dotnet tool run nuget-license -- -i ApiShowcase.slnx -t \
  -a "MIT;Apache-2.0;BSD-2-Clause;BSD-3-Clause;PostgreSQL;ISC" \
  -override build/license-overrides.json -err
```

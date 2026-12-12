# API Showcase Gateway

[![CI](https://github.com/gjmoyer/api-best-practices/actions/workflows/ci.yml/badge.svg)](https://github.com/gjmoyer/api-best-practices/actions/workflows/ci.yml)

A small, deliberately opinionated .NET 10 reference project for the pattern where one
agency's applications consume another agency's records through a **versioned, authenticated,
audited mapping API**.

The gateway does not own the records. It translates an intentionally awkward upstream
contract into a stable consumer contract, resolves gateway-issued IDs, enforces
data-driven entitlements, requires mutual TLS on the upstream leg, and writes a durable,
fail-closed audit record for every successful record access plus a best-effort audit record
for denied and not-found outcomes.

All data is synthetic. Nothing here is real personal data, and nothing claims to replicate
a real government system.

**The one-sentence tour:** an awkward upstream record becomes a stable, versioned,
entitlement-checked, fail-closed-audited consumer response — and the same client key can
never create a duplicate correction.

```bash
./scripts/up.sh                                             # gateway, upstream, Keycloak
TOKEN=$(./scripts/get-token.sh records-reader)
curl -s http://localhost:8090/v1/persons/PER-000001 -H "Authorization: Bearer $TOKEN"
LIMITED=$(./scripts/get-token.sh records-reader-limited)
curl -i http://localhost:8090/v1/persons/PER-000100 -H "Authorization: Bearer $LIMITED"  # 404, not 403
```

Start with [Architecture](#architecture) and [What this project demonstrates](#what-this-project-demonstrates),
then the [API contract](#api-contract), the [decision log](#decision-log), and the
[roadmap](docs/roadmap.md).

---

## Architecture

```mermaid
flowchart LR
    Caller[Service caller<br/>client credentials] -->|JWT| Gateway
    Gateway -->|mTLS + correlation ID| Upstream[Synthetic upstream<br/>awkward agency model]
    Gateway --> Store[(SQLite local<br/>Azure SQL deployed)]
    Gateway --> Keycloak[Keycloak local]
    Gateway -.->|deployed| Entra[Microsoft Entra ID]
    Store --- Audit[audit_log]
    Store --- Outbox[outbox_messages]
    Store --- Corrections[correction_requests]
    Store --- Idempotency[idempotency_keys]
    Store --- Mapping[person_id_map + entitlements]
```

Local runtime is `docker compose` with exactly three services:

- `gateway` — the showcase API
- `upstream` — synthetic read-only agency-style API with mTLS
- `keycloak` — local identity provider (dev-file store, realm imported as code)

The deployed design (an optional future phase) is Azure Container Apps, Azure SQL,
and Entra ID. The upstream remains a sidecar in the Container App to preserve true
application-layer mTLS, because ACA HTTP ingress terminates TLS.

## What this project demonstrates

- A read-oriented **mapping gateway** with one narrow local write: correction requests.
- OAuth 2.0 client-credentials authentication (Keycloak locally; Entra ID by configuration
  when deployed).
- Scope checks and **data-driven resource entitlement** checks, with a deliberate
  403-vs-404 disclosure policy.
- **mTLS gateway → upstream** from day one; the upstream rejects clients without a valid
  certificate.
- A **transactional outbox** for audit and correction events.
- **Fail-closed audit semantics**: no unlogged successful record access.
- **Idempotent correction submissions**: retries cannot create duplicate requests.
- Timeout, jittered retry, circuit breaker, and **explicitly marked stale-cache** fallback.
- RFC 9457 Problem Details everywhere, correlation IDs, structured JSON logs, and
  dependency-license enforcement in CI.
- MSTest deliberately, with real Keycloak tokens, a real mTLS upstream stub, and SQLite
  database assertions.

## Repository layout

```text
src/
  Gateway.Api/               minimal APIs, auth, Problem Details, OpenAPI, audit hooks
  Gateway.Core/              consumer model, mapping, ports, query service
  Gateway.Infrastructure/    Dapper/SQLite store, outbox relay, mTLS HTTP client, cache
  Upstream.Api/              synthetic awkward upstream, read-only, mTLS
tests/
  Gateway.UnitTests/         mapping, date/code handling, SQLite seeding
  Gateway.IntegrationTests/  real Keycloak, real mTLS upstream stub, HTTP + audit assertions
deploy/keycloak/             realm import template
scripts/                     certs, realm rendering, local up/down, dev token
seed/                        deterministic synthetic records
docs/adr/                    the six decisions that need defending
build/                       license allowlist overrides
```

## Quick start

### Requirements

- .NET 10 SDK (pinned in `global.json`)
- Docker with Compose
- `openssl`
- macOS/Linux: Bash, `curl`, `python3`
- Windows: PowerShell (5.1 or 7), `curl.exe` (bundled with Windows 10 and later)

### One command

```bash
./scripts/up.sh
```

Windows (PowerShell) uses the mirrored scripts; `Bypass` covers the common
machine execution-policy that otherwise blocks local scripts:

```powershell
powershell -ExecutionPolicy Bypass -File ./scripts/up.ps1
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

### Get a token and call the API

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

### Authorization examples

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

### Correction request and replay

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
curl -i http://localhost:8090/v1/correction-requests/<requestId> \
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
client + endpoint + **person** + key, so the same key used against a different person
creates a distinct request rather than colliding.

### Prove mTLS is enforced

```bash
# Fails: no client certificate
curl -k https://localhost:8443/health/live

# Succeeds: gateway-issued development client certificate
curl -k --cert certs/gateway.crt --key certs/gateway.key \
  https://localhost:8443/health/live
```

### Inspect the audit/outbox store

```bash
docker run --rm -v api_best_practices_gateway-data:/data alpine:3.20 sh -c \
  'apk add -q sqlite >/dev/null; sqlite3 /data/gateway.db \
   "select outcome,status_code,person_id,client_id from audit_log order by occurred_at desc limit 10;"'
```

### Reset

```bash
./scripts/down.sh
docker compose down -v     # remove the SQLite volume
rm -rf certs .generated .env   # regenerate local secrets/certs on next up
```

## API contract

### Versions

- URL major versions: `/v1` and `/v2`.
- Both versions are served side by side.
- v2 has exactly one breaking change: exposures are grouped by type.

```text
v1: { "personId": "...", "exposures": [ { "type": "...", ... } ] }
v2: { "personId": "...", "exposureGroups": [ { "type": "...", "exposures": [ ... ] } ] }
```

The versioning policy is URL-major only; additive changes stay within a version, and a
breaking change requires a new major. The prior major remains available while a
deprecation window is documented. There is no minor version.

### Endpoints

| Method | Path | Notes |
|---|---|---|
| GET | `/v{n}/persons/{personId}` | Person summary |
| GET | `/v{n}/persons/{personId}/exposures` | v1 flat / v2 grouped |
| GET | `/v{n}/persons?query=&page=&pageSize=` | Entitlement-filtered search |
| POST | `/v{n}/persons/{personId}/correction-requests` | The only local write; requires `Idempotency-Key` and `corrections:write`; returns 201 + `Location` |
| GET | `/v{n}/correction-requests/{requestId}` | Owner-only correction status; requires `corrections:write` |
| GET | `/health/live` | Process liveness |
| GET | `/health/ready` | Audit store and IdP discovery are hard dependencies; upstream is reported as Degraded, not Unhealthy |
| GET | `/openapi/{documentName}.json` | v1 / v2 OpenAPI 3.1 |
| GET | `/scalar` | Developer API documentation only; both documents carry the bearer scheme |

Search validates `query` (minimum 2 characters), `page` (1+), and `pageSize` (1–50,
default 20). Results are filtered by entitlement before pagination. Upstream IDs are
resolved to consumer IDs in one bulk directory lookup, not one query per match.

All `/v1` and `/v2` responses — person, exposures, search, correction — set
`Cache-Control: no-store` and `Pragma: no-cache`.

### Authorization decision: 403 vs 404

- **403** — the caller lacks the endpoint's required scope (`records:read` for reads,
  `corrections:write` for corrections). No resource lookup occurs.
- **404** — the caller has the scope but is not entitled to that person. Returning 403
  would confirm that the record exists. Search silently omits non-entitled records.
- Both outcomes are audited best-effort as denied access. See
  [ADR 0005](docs/adr/0005-403-vs-404.md).

### Error contract

RFC 9457 Problem Details with a correlation ID on every error:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4",
  "title": "Forbidden",
  "status": 403,
  "detail": "The caller lacks the required scope.",
  "instance": "/v1/persons/PER-000001",
  "code": "insufficient_scope",
  "correlationId": "dc29d66205b3430e88fb570e668cdb9e"
}
```

Status mapping:

| Situation | Status |
|---|---|
| Validation | 400 |
| Missing/invalid JWT | 401 |
| Missing scope | 403 |
| Non-entitled or absent record | 404 |
| Idempotency conflict (same key, different body) | 409 |
| Client rate limit | 429 + `Retry-After` |
| Invalid upstream contract / schema drift | 502 |
| Upstream 5xx, or upstream 401/403 while the circuit is closed | 502 |
| Upstream 429 | 503 + `Retry-After: 1` |
| Upstream timeout/unavailable/circuit open, other upstream 4xx, or audit store failure | 503 |

A duplicate correction request that arrives while the original transaction is still in
progress waits on the SQLite write lock and then replays the committed `201`; SQLite does
not return `409` for an in-progress duplicate. The `409` above is for a different body with
the same idempotency key. See [Persistence](#persistence).

Upstream internals, upstream IDs, stack traces, and raw upstream errors never appear in
consumer responses.

## Security

### Authentication

- Keycloak locally, dev-file store, realm imported from
  [`deploy/keycloak/realm.template.json`](deploy/keycloak/realm.template.json).
- Four confidential clients using the client-credentials grant:
  - `records-reader` and `records-reader-limited` — `records:read` only, read-only
  - `records-writer` — `corrections:write` only
  - `records-no-scope` — neither scope
- The route groups require authentication; read endpoints require `records:read`, correction
  endpoints require `corrections:write`. A read scope never authorizes the write.
- Client secrets are substituted from `.env` at bootstrap; no secrets are committed.
- JwtBearer validates issuer, audience, lifetime, and signing keys from OIDC discovery.
  No hand-rolled token parsing.
- Deployed configuration is IdP-agnostic: issuer, audience, and optional metadata address
  are configuration, so Entra ID is a configuration/deployment change rather than a code
  change. Entra app-role/scp claims are normalized alongside Keycloak `gateway_scopes`.
- No user-facing login flow is implemented; callers are services.

### mTLS

`scripts/gen-certs.sh` creates a local CA, an upstream server certificate, and a gateway
client certificate. The upstream requires a client certificate, validates the chain
against the CA, and **pins the client identity** to `CN=gateway` (with an optional
thumbprint setting for production rotation). Any other CA-signed certificate, such as
`CN=impostor`, is rejected. The gateway validates the upstream server certificate against
the same CA and the expected hostname. Certificate validation is never disabled.
Certificates are gitignored and generated.

Development-only leaf cert keys are chmod 644 so the non-root containers can read the
read-only bind mount; the CA key is never mounted into a container and stays chmod 600.
Do not use these certificates outside local development. Production
rotation uses an enterprise CA/Key Vault and overlapping certificate revisions.

Client → gateway mTLS is deliberately out of scope; callers use JWT, and ACA ingress
terminates caller TLS.

### Entitlements

`client_entitlements` is keyed by `client_id` + consumer person ID and is seeded
deterministically from the synthetic fixture:

- `records-reader` — first 150 persons, read-only
- `records-reader-limited` — first 50 persons, read-only
- `records-writer` — first 150 persons, correction write only
- `records-no-scope` — no scopes

The same table shape is used for Entra app IDs in a deployment.

### Rate limiting

Built-in ASP.NET Core fixed-window limiter partitioned by client ID. Default 60 requests
per minute per client; configurable via `RateLimiting:PermitLimitPerMinute`. Rejections
return 429 Problem Details with `Retry-After`. The limiter runs **after authentication but
before authorization**, so wrong-scope 403s are rate-limited before they can write audit
rows; a token cannot flood the audit log with authorization failures. It is in-memory and
therefore per instance.

## Audit and outbox

Every successful authenticated record access writes an audit row and an outbox row in one
SQLite transaction. Denied and not-found outcomes are audited best-effort: the response is
still returned if the audit write fails, and the failure is logged at `Critical`:

- successful reads, including cache hits;
- stale-cache responses (including the stale age);
- denied access (403/404), including non-entitled correction attempts;
- correction creation and idempotent replay;
- correction-status reads (owner-only, including the person ID), with the same fail-closed
  behavior when the audit write fails;
- upstream contract/availability failures where a record was requested.

Audit fields: UTC timestamp, client ID, consumer person ID, endpoint, HTTP method, outcome,
status code, correlation ID, and optional stale age. Tokens, full names, dates of birth,
exposure details, and correction reasons are not written to the audit table.

### Fail-closed semantics

- A successful record access is not returned unless the audit + outbox transaction
  commits. If it fails, the request returns **503**.
- A denied request still returns 403/404 even if the audit write fails; a critical
  structured log/alert is emitted. An audit failure never turns a denial into a success.
- A correction request commits the correction, audit, outbox, and idempotency rows in one
  transaction. Failure returns 503 and creates nothing.
- The background outbox relay is deliberately **not** on the request path. If the relay
  is down, outbox rows accumulate; requests proceed. Delivery is at-least-once and may
  duplicate after a crash between publish and mark. The demo sink logs the event envelope
  at Information and the payload at Debug.
- Readiness includes the audit store. Relay health is observable via logs/backlog and is
  not a readiness dependency.

The audit table is append-only via SQLite triggers. Logs and audit payloads carry the
correlation ID. See [ADR 0002](docs/adr/0002-fail-closed-audit.md).

## Cache and resilience

- In-memory **HybridCache** only. No distributed cache.
- Successful mapped person data is cached for `Cache:FreshSeconds` (default 60 seconds)
  and retained for up to 15 minutes for stale fallback.
- On upstream timeout, unavailability, or circuit-open after retries, a cached response
  may be served **only** with:
  - `X-Data-Stale: true`
  - `X-Data-Age: <seconds>`
  - an audit outcome of `stale`
- Stale data is never served silently. If no cached copy exists, the request fails with
  502/503.
- Schema drift or missing required fields return **502**; stale data is not served for an
  invalid upstream response. Exposure `type` (and `confidence`) are deliberately closed
  enums in the OpenAPI contract, not open string codes: adding a value is a versioned
  contract change. An unknown upstream code therefore fails that person's whole
  response with 502 rather than being dropped or guessed, because dropping or
  inventing an exposure would corrupt counts, dates, and grouping. That trades
  availability for correctness until upstream and the gateway are updated together.
- Authorization is checked before cache access, so cached records are never served to a
  non-entitled caller.
- Resilience on the upstream GET leg: 2.5 second total timeout, 1 second attempt timeout,
  up to 3 jittered exponential retries, circuit breaker (50% failure ratio, 5 minimum
  throughput, 10 second sampling/break windows), half-open probing.
- `Upstream:TimeoutSeconds` configures the `upstream-health` probe timeout and the outer
  `HttpClient.Timeout`; the data client's effective total timeout is the resilience
  pipeline's 2.5 seconds.
- Search is a stub: it loads the full upstream match set, resolves consumer IDs in one bulk
  lookup, checks only those candidate IDs against entitlements in SQL, then sorts and
  paginates in memory. It has no stale-cache fallback. Production would push paging into
  the data source and add a search cache path. Because summary counts are derived from
  mapped exposures, one drifted record among the hits fails the whole search with 502.

## Observability

- Structured JSON console logs via the built-in formatter; scopes include the correlation
  ID.
- `X-Correlation-ID` accepted (bounded/validated) or generated, returned to the caller,
  propagated to upstream, and included in audit and Problem Details.
- Built-in W3C `Activity`/`traceparent` correlation; no OpenTelemetry collector or extra
  container is required for the demo.
- `/health/live` has no dependencies. `/health/ready` treats the audit store and IdP
  discovery as hard dependencies. Upstream reachability is reported as **Degraded** rather
  than Unhealthy: an instance that can still serve explicitly marked stale cache is not
  removed from rotation. Readiness details are exposed only in Development/Testing; a
  Production response contains only the overall status.
- Developer docs (`/openapi`, `/scalar`) are mapped only in Development/Testing. A
  Production build returns 404 for both; local Compose is Development so the docs remain
  available for the demo.
- Background outbox relay failure is logged and rows remain durable.

## Persistence

Dapper and ADO.NET behind small store interfaces, with SQLite locally and a designed
provider boundary for Azure SQL. No EF Core, no PostgreSQL.

SQLite settings: WAL journal mode, busy timeout, foreign keys enabled, explicit versioned
embedded SQL migrations. The database file is useful for local inspection and tests. The
demo runs a single writer/replica.

Tables: `person_id_map`, `client_entitlements`, `audit_log`, `outbox_messages`,
`correction_requests`, `idempotency_keys`, `schema_migrations`.

Idempotency is keyed by **client ID + endpoint + consumer person ID + key**. The person ID
is in the composite key, so the same client key cannot collide across different people;
the integration suite proves both people get distinct requests. Requests replay the
original status/body; a different body with the same key returns 409. Keys expire after
24 hours.

The correction transaction uses `BEGIN IMMEDIATE` plus the unique composite key. There is
no process-local semaphore; the concurrency guard is a database constraint that remains
valid for the Azure SQL provider. See
[ADR 0003](docs/adr/0003-sqlite-and-azure-sql.md).

Because the correction, audit, outbox, and idempotency rows commit in one transaction, a
duplicate request that arrives while the first is in progress waits on the write lock and
then replays the committed `201`; SQLite does not return `409` for an in-progress duplicate.
A future two-phase store could add that behavior, but it would give up the single-transaction
guarantee.

## Testing

MSTest 4 is used deliberately (not xUnit). The README, tests, and CI use one framework
only. Tests are written with built-in `Assert` rather than an assertion framework. The
current suite is 47 unit tests and 99 integration tests.

- **Unit tests** cover upstream date/name/code mapping, contract violations, nesting,
  SQLite migrations, deterministic ID mapping, entitlement seeding, person query
  cache/stale/entitlement behavior, and one outbox relay poll. The direct scope-claim,
  correlation ID, and health-gating tests live in the integration project because they
  reference `Gateway.Api`; they call the helpers in process.
- **Integration tests** use:
  - a **real Keycloak container** and real client-credentials tokens;
  - a real Kestrel upstream over HTTPS that **requires a client certificate**, with
    in-test generated CA/server/client certificates;
  - `WebApplicationFactory` for the gateway with a temporary SQLite database;
  - `WebApplicationFactory` hosting the **real `Upstream.Api` program** (its own
    `Program.cs`/`RecordStore`/certificate loader, not only the scenario stub below);
  - direct SQLite assertions for audit rows and correction counts;
  - scenario switches on the upstream stub for timeout, 500s, partial payload, and schema
    drift.
- Covered scenarios: 401, 403 scope denial, read scope cannot write corrections, 404
  non-entitlement, denied-access audit, idempotent correction replay/conflict, the same
  key against different people, concurrent idempotent submissions, correction `Location`
  and owner-only read, correction-read audit fail-closed, audit fail-closed on success,
  denial preserved when audit fails,
  stale marker, circuit open, rate limiting before authorization-failure audit writes,
  upstream-degraded readiness while stale cache serves, certificate identity pinning,
  Production docs/health gating, Cache-Control, OpenAPI document shape, malformed-input
  and bodyless-error Problem Details, and response validation against the generated
  component schema.

```bash
dotnet test tests/Gateway.UnitTests/Gateway.UnitTests.csproj
dotnet test tests/Gateway.IntegrationTests/Gateway.IntegrationTests.csproj
```

Integration tests require Docker. They do not require the Compose stack.

### Contract testing note

The OpenAPI contract tests live in `Gateway.IntegrationTests` alongside the real HTTP
test harness; a separate empty test project would add ceremony without coverage. The tests
parse the generated OpenAPI documents and validate a live response against the generated
component schema using the MIT-licensed `JsonSchema.Net` 8.x line. (The 9.x package line
moved to an OSMF EULA and was deliberately not used.)

## CI and dependency licensing

GitHub Actions runs:

- restore with committed lock files (`--locked-mode`);
- Release build with warnings as errors;
- `dotnet format --verify-no-changes`;
- unit and integration tests (Docker/Testcontainers);
- a coverage gate (`scripts/check-coverage.py`) merging both Cobertura reports and
  requiring at least 85% line coverage in each of `Gateway.Api`, `Gateway.Core`, and
  `Gateway.Infrastructure` (generated sources excluded);
- `nuget-license` against an explicit allowlist.

Allowed licenses: **MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, PostgreSQL, ISC**.
No GPL/AGPL/LGPL, SSPL, RSAL, or commercial/source-available dependencies.

The repository license is **Apache-2.0**, chosen for its explicit patent grant and
trademark clause. See [Licensing](#licensing).

## Decision log

- **Mapping layer, not pass-through.** The consumer contract is the product. The upstream
  model is intentionally awkward and stays awkward; the anti-corruption layer is the
  point. See [ADR 0001](docs/adr/0001-mapping-layer.md).
- **Minimal APIs and a linear flow.** endpoint → authentication → authorization → mapping
  service → mTLS upstream client. No mediator, no handler pipeline, no generic repository.
- **URL major versioning.** v1 and v2 coexist; v2's only breaking change is exposure
  grouping. No minor versions.
- **Keycloak locally, Entra ID when deployed.** Keycloak needs a real database in
  production; this project deliberately avoids that by using Entra in Azure and a dev-file
  Keycloak locally. JWT validation is IdP-agnostic by configuration.
- **mTLS gateway → upstream.** The upstream rejects clients without a certificate. In an
  ACA deployment the upstream is a sidecar so TLS is not terminated at ingress.
- **Outbox for audit and corrections.** The request path pays one synchronous local
  transaction; hashing/relay/delivery are off-path. See
  [ADR 0002](docs/adr/0002-fail-closed-audit.md).
- **Read-only upstream, one local write.** Correction requests are recorded locally for
  review and never written through. The upstream remains the system of record.
- **SQLite locally, Azure SQL deployed.** No durable local disk in ACA; SQLite on Azure
  Files/SMB would be an anti-pattern. SQLite is for the demo/tests; Azure SQL is the
  production path. See [ADR 0003](docs/adr/0003-sqlite-and-azure-sql.md).
- **HybridCache now, distributed cache later.** Fresh/stale behavior is explicit. The
  scale-out path adds a distributed L2 cache and distributed rate limiting.
- **403 vs 404.** Scope failure is 403; resource entitlement failure is 404 to avoid
  existence disclosure. See [ADR 0005](docs/adr/0005-403-vs-404.md).
- **Separate write scope.** `records:read` does not authorize correction submission;
  `corrections:write` is required on POST and on reading the correction resource.
- **Readiness does not evict an instance for an upstream outage.** Upstream is a Degraded
  signal; the audit store and IdP are the hard readiness dependencies.
- **MSTest, not xUnit.** A deliberate single-framework choice, not an AI default.
- **Container Apps vs AKS.** ACA is enough for this pattern; AKS would add operational
  surface without demonstrating anything the project is about. The sidecar preserves
  mTLS.
- **No Aspire.** `docker compose up` is the documented local path; a fourth orchestrator
  would add surface without changing the gateway behavior.

## Deliberate exclusions

These are excluded on purpose. Do not reintroduce them as "best practice":

- **CQRS / MediatR / handler pipelines.** The flow is linear and small. A mediator would
  hide the call graph without adding value.
- **EF Core.** The store is a handful of explicit SQL statements and transactions.
  Dapper keeps the SQL visible and makes the Azure SQL boundary explicit.
- **PostgreSQL / Redis / Valkey / Dapr / webhooks.** Additional infrastructure would add
  operational cost without demonstrating the mapping/audit pattern.
- **A consumer UI.** OpenAPI and Scalar developer docs are the interface; they are
  Development/Testing-only and this is a service-to-service API.
- **Real data or real-system replication.** Synthetic only.

See [ADR 0006](docs/adr/0006-deliberate-exclusions.md).

## Production gaps and environment differences

This is a showcase, not a certified production deployment. Stated plainly:

| Concern | Local demo | Production path |
|---|---|---|
| Store | SQLite file | Azure SQL via the Dapper store boundary; migrations/seed job |
| Identity | Keycloak dev-file | Entra ID app registrations; issuer/audience config |
| Cache | in-memory HybridCache | distributed L2 cache required for multi-replica coherence |
| Rate limit | in-memory fixed window | distributed limiter required for multi-replica accuracy |
| Upstream TLS | local CA + generated certs | enterprise CA/Key Vault, overlapping rotation, ACA sidecar |
| Audit retention | local SQLite | retention/archival/WORM storage policy; SQL backup/HA |
| Idempotency retention | 24h TTL; expired rows are deleted opportunistically on key reuse | periodic retention/cleanup job |
| Network | loopback-only Compose ports | private endpoints/firewall for SQL; secrets via Key Vault |
| Allowed hosts | Compose hostnames only (`localhost`, `127.0.0.1`, `gateway`) | set `AllowedHosts` to the deployed ACA FQDN |
| Identity issuer | Compose Keycloak over `http://`; `Development` sets `RequireHttpsMetadata` to `false` and Compose overrides the authority | set HTTPS `Authority` and `MetadataAddress`, and keep `RequireHttpsMetadata` at `true` |
| Deployment | Compose | ACA Bicep + ACA job for migrations/seed (optional Phase 4) |
| Telemetry | structured logs + trace context | OpenTelemetry exporter/APM integration |
| Secrets | gitignored `.env` | Key Vault/managed identity; no secrets in repo |

The ACA/Bicep deployment is **not included in the current implementation** and is left as
an optional future phase; the intended topology and the SQLite/Azure SQL and Keycloak/Entra
differences are documented above so the boundary is explicit. The local Compose path is the
primary demonstration. See [the roadmap](docs/roadmap.md) for the phased path and the
exit check for each phase.

### Scale-out path

- Azure SQL is already a shared store when deployed.
- Add distributed cache for cross-replica cache coherence.
- Add a distributed rate limiter.
- Make outbox relay claiming concurrency-safe or run a single relay with leader election.
- Push entitlement filtering/indexing closer to the data source as record volume grows;
  the current search filters after upstream matching because the synthetic set is 200
  records.
- The SQLite demo is single-writer; do not treat it as a horizontally scalable queue.

## Licensing

The repository is licensed under **Apache-2.0** ([LICENSE](LICENSE)). Apache-2.0 was
chosen over MIT for its explicit patent grant and trademark clause.

Dependency policy:

1. Microsoft first-party packages where available.
2. Permissive third-party packages only: MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause,
   PostgreSQL, ISC.
3. No GPL/AGPL/LGPL, SSPL, RSAL, or commercial/source-available dependencies.
4. Enforced in CI with `nuget-license`; lock files are committed and restored with
   `--locked-mode`.
5. [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md) records the resolved dependency
   licenses.

A notable dependency-policy decision: `JsonSchema.Net` is pinned to the **8.x** line
(MIT). The 9.x line is published under an OSMF EULA, which is not permissively licensed
for this project's policy.

Keycloak is used as a separate service (Apache-2.0), not linked code. Testcontainers,
Dapper, Polly, Scalar, MSTest, and the test-only schema validator are permissively
licensed. See the notices file for the full resolved graph.

## Synthetic data

`seed/upstream-persons.json` contains 200 deterministically generated fictional persons
with synthetic service periods and exposure records. The upstream model is intentionally
awkward: integer codes, split names, mixed epoch/`MM/DD/YYYY` dates, and nested service
periods. No real names, dates, identifiers, or personal data are used.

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

## Non-goals

- No consumer UI.
- No real data.
- No user-facing login flow.
- No multi-tenancy beyond client entitlement.
- No attempt to replicate a real government system.
- No CQRS/mediator, EF Core, PostgreSQL, Redis/Valkey, Dapr, or webhooks.
- No distributed cache, distributed rate limiting, or horizontal scale-out in the demo.

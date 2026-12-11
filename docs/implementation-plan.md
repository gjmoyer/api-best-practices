# API Best Practices Showcase — Implementation Plan

- **Status:** Plan for approval
- **Date:** 2026-12-11
- **Source specification:** [`docs/specification.md`](specification.md) (authoritative)
- **Stack:** .NET 10 LTS, C#, ASP.NET Core Minimal APIs
- **Repository license:** Apache-2.0
- **Local runtime:** Docker Compose (gateway, upstream, Keycloak)
- **Deployed runtime:** Azure Container Apps, Azure SQL, Microsoft Entra ID

---

## 1. Purpose

Build a public GitHub project demonstrating a **secure mapping-layer API gateway**: the pattern used when one agency's applications consume another agency's records through a versioned, authenticated, audited contract.

The project must demonstrate engineering judgment, not architectural decoration. Every component must justify its operational cost. The README is half the deliverable: it explains each decision, each deliberate exclusion, and the production gaps that remain.

All data is synthetic. Nothing in the project replicates a real government system.

---

## 2. Hard Constraints

These are non-negotiable and come directly from the specification.

- **Platform:** C# on current .NET LTS (.NET 10). Use Minimal APIs consistently; do not mix controllers and Minimal APIs.
- **License:** Apache-2.0 `LICENSE` at the repository root.
- **Dependencies:** Microsoft first-party preferred. Third-party only with permissive licenses (MIT, Apache-2.0, BSD). No GPL, AGPL, or LGPL dependencies. CI must fail on a non-permissive dependency license.
- **Explicitly excluded:** CQRS, mediator libraries (MediatR et al.), EF Core, PostgreSQL, Redis/Valkey, Dapr, webhooks. Do not reintroduce these as "best practice."
- **Persistence:** SQLite locally and Azure SQL when deployed. Access via Dapper or raw ADO.NET behind a small store abstraction so the provider changes by configuration, not code changes. Keep SQL dialect-neutral where practical and isolate provider differences.
- **Cache:** .NET HybridCache (in-memory only). No distributed cache.
- **Local run:** `docker compose up` brings up the full system. Target services: **gateway, upstream, Keycloak**. Nothing else.
- **Deployment:** Azure Container Apps with scale-to-zero. Provide deployment configuration/scripts. Local Compose remains the primary path.
- **No UI** for consumers. OpenAPI is the contract. Developer API docs (e.g., Scalar) are optional and development-only, not a product UI.
- **No real data, no user-facing login flows, no multi-tenancy beyond client entitlement, no attempt to replicate a real government system.**

---

## 3. Architecture

### 3.1 Components

1. **Upstream service** — synthetic "agency records system."
   - Owns ~200 synthetic personnel/exposure records in its own deliberately awkward model.
   - Its own identifiers, integer-coded values, split names, non-ISO dates, nested structures.
   - Read-only for records; exposes an internal health endpoint.
   - Requires mutual TLS from the gateway.
   - Supports test-only failure simulation: timeout, 500s, partial payload, schema drift.

2. **Gateway** — the showcase.
   - Exposes a clean, versioned consumer API (`/v1`, `/v2`).
   - Maps upstream model → consumer model (anti-corruption layer).
   - Resolves gateway-issued person IDs ↔ upstream IDs; never leaks upstream IDs in consumer responses.
   - Authenticates callers with OAuth 2.0 JWT (Keycloak locally, Entra ID deployed).
   - Authorizes with scope checks plus data-driven resource entitlement checks.
   - Audits every record access (success and denied) via the outbox pattern.
   - Applies resilience on the upstream leg: timeout, jittered retries for idempotent reads, circuit breaker, stale-cache fallback with staleness explicitly surfaced.
   - Hosts the one local write: correction requests.

3. **Identity provider**
   - Local: Keycloak in Docker, dev-file store, realm imported as code. No database.
   - Deployed: Microsoft Entra ID. Keycloak in production would require a database the project deliberately avoids.
   - Gateway validates JWTs from either issuer by configuration (issuer, audience, discovery). IdP-agnostic validation is part of the demonstration.
   - Client-credentials grant only; service-to-service callers.

### 3.2 Gateway flow

Remain explicit and linear:

```
endpoint
  → authentication (framework)
  → authorization (scope + entitlement, our code)
  → mapping service
  → upstream client (mTLS + resilience)
  → canonical response
```

No mediator. No handler pipeline. No generic repository.

### 3.3 Local vs deployed

```
LOCAL (docker compose)
  client → gateway :8080 --mTLS--> upstream :8443
                    |
                    +-- SQLite volume
  gateway → Keycloak :8081 (JWT discovery/token)

DEPLOYED (Azure Container Apps)
  client → ACA ingress (Entra JWT) → gateway container :8080
                                      → upstream sidecar :8443 (mTLS, localhost)
                                      → Azure SQL (audit/outbox/corrections/idempotency/mapping/entitlements)
  JWT validation → Entra ID discovery
```

**Deployment-specific decision:** Azure Container Apps HTTP ingress terminates TLS. To preserve true end-to-end gateway→upstream mutual TLS, the upstream runs as a **sidecar container in the gateway's Container App** and is reached over `https://localhost:8443`. Locally, the upstream remains a separate Compose service. This is documented in the README decision log.

---

## 4. Solution Structure

```
API_Best_Practices/
├── LICENSE                              Apache-2.0
├── NOTICE
├── README.md
├── global.json                          pin .NET SDK 10.0.4xx
├── Directory.Build.props                nullable, warnings-as-errors, analyzers
├── Directory.Packages.props             central package management
├── NuGet.config
├── docker-compose.yml
├── .env.example                         dev-only defaults/placeholders
├── .editorconfig
├── .gitignore
├── src/
│   ├── Gateway.Api/                     minimal APIs, auth, ProblemDetails, OpenAPI, audit filter
│   ├── Gateway.Core/                    canonical contracts, mapping, validation, ports
│   ├── Gateway.Infrastructure/          Dapper stores, SQL dialects, HTTP client, outbox relay
│   └── Upstream.Api/                    synthetic agency model, read-only, mTLS
├── tests/
│   ├── Gateway.UnitTests/
│   └── Gateway.IntegrationTests/   (also hosts OpenAPI contract/schema validation)
├── deploy/
│   ├── bicep/                           ACA, Azure SQL, Key Vault, Log Analytics
│   └── keycloak/
│       └── realm.template.json
├── scripts/
│   ├── gen-certs.sh                     local CA + server/client certificates
│   ├── render-realm.sh                  env substitution into Keycloak realm
│   ├── up.sh                            one-command local bootstrap + compose up
│   ├── down.sh
│   └── smoke.sh                         token → curl → assertions
├── seed/
│   └── upstream-persons.json            deterministic synthetic records
└── docs/
    └── adr/
```

- `Gateway.Core` must not reference ASP.NET Core, Dapper, SQLite, Azure SQL, or Keycloak.
- `Gateway.Infrastructure` implements Core ports.
- `Gateway.Api` is the composition root and HTTP delivery layer.
- `Upstream.Api` is independent of the gateway; it models the agency's awkward contract.

---

## 5. Domain and Synthetic Data

### 5.1 Consumer model

```text
PersonSummary
  personId         gateway-issued, e.g. PER-000001
  fullName
  dateOfBirth      ISO 8601 date
  exposureCount
  lastExposureDate

Exposure
  type             BurnPit | AgentOrange | Asbestos | Radiation | Chemical
  location
  startDate        ISO 8601 date
  endDate          ISO 8601 date
  confidence       Confirmed | Probable | Possible
```

### 5.2 Upstream model (intentionally awkward)

- Own identifiers, e.g. `A-100042`.
- Split first/last name fields; optional middle name/suffix.
- Date of birth as epoch seconds or `MM/DD/YYYY`, varying by record.
- Exposure type and confidence as integer codes.
- Exposures nested under service periods rather than a flat list.
- Additional internal fields the consumer does not need.
- Some optional fields absent; schema-drift scenarios can rename or remove required fields.

The gateway must not "clean up" the upstream contract at the source. The anti-corruption layer is the point.

### 5.3 Seed data

- ~200 persons generated deterministically from a fixed seed, with fictional names and synthetic service/exposure history.
- The same fixture (`seed/upstream-persons.json`) feeds:
  - the upstream service's synthetic records;
  - the gateway's `person_id_map` seed;
  - test data.
- Gateway-issued IDs are deterministic (`PER-000001` … `PER-000200`); the mapping table is explicit, not a hash leaked to consumers.
- No real personal data. Exposure categories are synthetic examples.

### 5.4 Entitlements

Data-driven table keyed by client ID + consumer person ID:

- `records-reader`: entitled to a subset (e.g. first 150 persons).
- `records-reader-limited`: entitled to a smaller subset (e.g. first 50 persons).
- `records-no-scope`: has no `records:read` scope; requests fail at scope check.

Search results are filtered to the caller's entitled persons before pagination and before responses are returned.

---

## 6. Consumer API

### 6.1 Endpoints

Both versions unless noted.

| Method | Path | Purpose |
|---|---|---|
| GET | `/v{n}/persons/{personId}` | Person summary |
| GET | `/v{n}/persons/{personId}/exposures` | Exposure list |
| GET | `/v{n}/persons?query=&page=&pageSize=` | Search by name fragment, paginated |
| POST | `/v{n}/persons/{personId}/correction-requests` | The one write; `corrections:write`, idempotency key, 201 + Location |
| GET | `/v{n}/correction-requests/{requestId}` | Owner-only correction status; `corrections:write` |
| GET | `/health/live` | Liveness, no dependencies |
| GET | `/health/ready` | Readiness: audit store + IdP hard; upstream Degraded; details Development/Testing only |

### 6.2 Versioning

- URL major versions: `/v1`, `/v2`.
- v2 contains exactly one breaking change: exposures are grouped by type instead of a flat list.
  - v1: `{ personId, exposures: [ { type, location, startDate, endDate, confidence } ] }`
  - v2: `{ personId, exposureGroups: [ { type, exposures: [ { location, startDate, endDate, confidence } ] } ] }`
- Person summary and search shapes remain compatible across versions.
- Both versions run concurrently and share mapping/authorization code.
- README documents the versioning policy: additive changes stay within a version; breaking changes require a new major version; the prior major is supported; deprecation headers will be used when a version is retired.
- OpenAPI documents exist per version.

### 6.3 Correction request

Request:

```json
{ "reason": "The exposure location on this record is incorrect." }
```

- `reason` required; bounded length (e.g. 10–2000 characters); validated.
- `Idempotency-Key` header required.
- Stored locally; NEVER written upstream.
- One transaction writes: correction row + audit row + outbox row + idempotency record.
- Returns `201 Created` with `{ requestId }`.
- Replay with the same key and same body returns the original response, with `Idempotency-Replayed: true`; no second request row.
- Same key with a different body → `409 Conflict`.
- Same key while the original is still in progress: the single-transaction SQLite store
  serializes the duplicate and replays the committed `201`. A future two-phase store could
  return `409 Conflict` with `Retry-After`, at the cost of the one-transaction guarantee.
- Returns `201 Created` with `Location: /v{n}/correction-requests/{requestId}`. A GET on that
  resource returns status to the submitting client only and requires `corrections:write`.
  Idempotent replay returns the same Location and body.

### 6.4 Search

- `query` required, minimum 2 characters; `400` otherwise.
- `page` 1-based, default 1; `pageSize` default 20, maximum 50.
- Upstream returns matching records; gateway maps, filters by entitlement, then paginates.
- Response:

```json
{
  "items": [ /* PersonSummary */ ],
  "page": 1,
  "pageSize": 20,
  "totalItems": 17
}
```

- Search audits each returned person record. This is deliberate: the audit requirement is per record access, not per HTTP request.
- With the synthetic data size this is cheap; the README names the scale-out path (entitlement filtering/indexing closer to the data source).

### 6.5 Error model

RFC 9457 Problem Details everywhere, with a consistent shape:

```json
{
  "type": "https://api.example/problems/forbidden",
  "title": "Forbidden",
  "status": 403,
  "detail": "The caller lacks the required scope.",
  "instance": "/v1/persons/PER-000001",
  "correlationId": "...",
  "errors": { }
}
```

Status mapping:

| Situation | Status |
|---|---|
| Validation failure | 400 |
| Missing/invalid token | 401 |
| Missing required scope | 403 |
| Non-entitled person (existence not disclosed) | 404 |
| Person not found upstream | 404 |
| Idempotency conflict | 409 |
| Rate limit exceeded | 429 |
| Upstream returned an invalid/contract-violating response | 502 |
| Upstream unavailable, timeout, circuit open, or audit store unavailable | 503 |

- Upstream internals, stack traces, and identifiers never leak.
- Every error contains the correlation ID.
- No `504` in the public contract; upstream timeouts map to `503` per the spec.

### 6.6 Authorization decision: 403 vs 404

- **Missing scope → 403.** The caller is not authorized to use the endpoint class at all; no resource lookup occurs.
- **Resource-level entitlement failure → 404.** Returning 403 would reveal that the record exists. This is deliberate and documented.
- Both outcomes are audited as denied.
- Search silently omits non-entitled persons.

---

## 7. Identity, Authorization, and mTLS

### 7.1 Local Keycloak

- Realm imported as code from `deploy/keycloak/realm.template.json`.
- Dev-file store; no database.
- Clients (confidential, service accounts, client credentials only):
  - `records-reader` — scope `records:read`; entitled to subset A; read-only.
  - `records-reader-limited` — scope `records:read`; entitled to subset B; read-only.
  - `records-writer` — scope `corrections:write`; entitled to subset A; cannot read records.
  - `records-no-scope` — neither scope; proves 403.
- Client secrets are templated from environment variables by `scripts/render-realm.sh`; no secrets committed.
- Keycloak admin dev credentials come from environment with clearly marked dev-only defaults.
- Audience mapper ensures tokens are valid for the gateway API.

### 7.2 Deployed Entra ID

- Two app registrations with the equivalent `Records.Read` app role/scope and different entitlement rows; one app without the role.
- Gateway validates Entra-issued JWTs via discovery, issuer, audience, and lifetime.
- Claims normalization maps Keycloak `scope`/`azp` and Entra `roles`/`scp`/`azp` into the gateway's internal scope and client-ID concepts.
- Entitlement rows are seeded by Entra app/client IDs during deployment.
- Deployment documentation covers app registrations, role assignments, and audience configuration.

### 7.3 JWT validation

- ASP.NET Core JwtBearer; no hand-rolled token parsing.
- Validate issuer, audience, lifetime, signing keys from discovery; clock skew configured.
- `401` responses are written as Problem Details with `WWW-Authenticate` preserved.
- `403` authorization failures are written as Problem Details.

### 7.4 mTLS gateway → upstream

- `scripts/gen-certs.sh` creates:
  - a local CA;
  - an upstream server certificate (SANs include `upstream` and `localhost`);
  - a gateway client certificate.
- Upstream Kestrel requires a client certificate and validates it against the CA.
- Gateway `HttpClient` presents the client certificate and validates the upstream server certificate against the CA; certificate validation is never disabled.
- Certificates are mounted read-only into local containers; generated files are gitignored.
- Certificates are not committed. README documents certificate rotation and the production path (enterprise CA/Key Vault, overlapping validity, new revision).
- Client→gateway mTLS is optional in the spec and is **not included**; this is documented. Callers use JWT; gateway ingress terminates TLS in Azure.

### 7.5 Secrets

- No production secrets in the repository.
- Local: `.env` (gitignored), generated certs, dev-only Keycloak defaults.
- Azure: Key Vault + Container Apps secrets + managed identity for Azure SQL.
- README states production gaps and rotation procedures.

---

## 8. Persistence

### 8.1 Provider abstraction

Small, explicit store interfaces in `Gateway.Core`, implemented in `Gateway.Infrastructure`:

- `IPersonDirectory` — consumer/upstream ID mapping.
- `IEntitlementStore` — data-driven entitlement checks/filtering.
- `IAuditOutbox` — append audit + outbox in one transaction.
- `ICorrectionStore` — correction + audit + outbox + idempotency transaction.
- `IOutboxRelayStore` — claim, read, mark sent, record failure.
- `IReadinessProbe` — audit store health.

No generic repository. No unit-of-work framework. Dapper with explicit SQL and transactions.

- Local provider: `Microsoft.Data.Sqlite`, SQLite file in a Docker volume; WAL mode, `busy_timeout`, `synchronous=FULL` for audit durability.
- Deployed provider: `Microsoft.Data.SqlClient` + Azure SQL (serverless), managed identity.
- Provider selected by configuration (`Store:Provider=Sqlite|AzureSql`).
- SQL differences isolated per provider:
  - identity/autoincrement;
  - paging syntax;
  - locking/claiming rows;
  - UTC timestamp defaults;
  - types and JSON storage.
- Migrations: versioned SQL scripts per provider, executed by a `--migrate` command and a deployment job. No EF migrations.
- SQLite runs as a single-writer, single-replica demo; the README names the scale-out path (Azure SQL already shared; distributed cache and distributed rate limiting would be required).

### 8.2 Tables

- `schema_migrations` — version, applied timestamp.
- `person_id_map` — consumer_person_id (unique), upstream_person_id (unique).
- `client_entitlements` — client_id + consumer_person_id (composite key).
- `audit_log` — id, occurred_at UTC, client_id, person_id, endpoint, method, outcome, status_code, correlation_id, stale_age_seconds (nullable), created_at.
- `outbox_messages` — id, event_type (`audit`, `correction_requested`), payload, correlation_id, created_at, attempts, sent_at, last_error.
- `correction_requests` — id, consumer_person_id, client_id, reason, correlation_id, created_at.
- `idempotency_keys` — client_id, endpoint, consumer_person_id, key, request_hash, status_code, response_body, created_at, expires_at (composite key: client_id + endpoint + consumer_person_id + key).

Indexes: outbox unsent/created, audit occurred_at, entitlements by client, idempotency expiry.

### 8.3 Seeding

- Person ID mappings and entitlements are seeded deterministically from the synthetic fixture on first run/migration.
- Seeding is idempotent.
- Azure SQL seed runs in the deployment job and uses the same fixture.
- No real data anywhere.

---

## 9. Audit and Outbox

### 9.1 What is audited

Every record access:

- successful reads, including cache hits;
- stale-cache responses (outcome includes staleness);
- denied requests (scope or entitlement);
- correction submissions and idempotent replays;
- upstream contract failures are recorded as access attempts with failure outcome where a record was requested.

Search audits each returned person. 401 unauthenticated requests are logged but cannot be attributed to a client/person, so they are not written to the audit table; this is documented.

Audit fields: UTC timestamp, client ID, consumer person ID, endpoint, HTTP method, outcome, status code, correlation ID. Never tokens, names, dates of birth, exposure details, or correction reasons.

### 9.2 Transaction semantics

- **Successful record access:** audit row + outbox row commit in one transaction before the response is sent. If this transaction fails, the request returns `503` and no record is served. Fail-closed.
- **Denied access:** attempt to write the audit + outbox row. If it fails, still return `403`/`404`, emit a critical structured log/alert. An audit failure must never turn a denial into a success or a success into a silent one.
- **Correction request:** correction row + audit row + outbox row + idempotency row commit in one transaction. Failure returns `503` and creates no correction.
- **Relay failure:** separate concern. Requests proceed; outbox rows accumulate until the relay drains. Durability is synchronous; delivery is not.
- **Readiness:** the audit store and IdP discovery are hard dependencies checked by `/health/ready`. Upstream failure is reported as Degraded so stale-cache serving remains reachable. Relay health is observable via logs/outbox backlog but does not fail readiness.

### 9.3 Relay

- Background service claims unsent outbox rows, publishes them to a structured **log sink** (JSON lines via the application logger), and marks them sent.
- At-least-once delivery; event IDs allow downstream dedupe. Duplicate sink entries are possible after a crash between publish and mark; documented.
- Retry on failure with bounded backoff; failures logged with correlation ID; no request-path impact.
- Log sink is ACA-friendly (stdout/Log Analytics). Local Compose shows the same logs. No extra file or container required.

### 9.4 Compliance framing

Audit fields and fail-closed semantics are compatible with federal audit expectations (actor, action, resource, outcome, time, source). The README may include a short NIST 800-53 AU-2/AU-3/AU-9/AU-12 alignment note, clearly labeled as an alignment statement, not a certification claim. No compliance certification is claimed.

---

## 10. Resilience and Cache

### 10.1 Upstream resilience

Per-upstream policy using Polly through `Microsoft.Extensions.Http.Resilience`:

- Total per-request timeout: ~2 seconds (configurable).
- Retries: maximum 3, exponential backoff with jitter, only for idempotent GETs.
- Retry conditions: transient 5xx, 408, 429 (respect `Retry-After`).
- Circuit breaker: opens after repeated failures, half-open probe; thresholds configurable for tests.
- No retry on 4xx other than 408/429.
- Correlation ID propagated to upstream via header; trace context propagated automatically.

### 10.2 Stale cache

- HybridCache in-memory only; no L2/distributed cache.
- Cache successful, complete mapped person data; never cache errors, schema violations, or denied results.
- Fresh window: 60 seconds default.
- Stale window: 15 minutes default.
- Entitlement/scope checks happen before cache access, so cached data is never served to an unauthorized caller.
- On upstream timeout/unavailability/circuit-open after retries, serve stale cached data if present:
  - `X-Data-Stale: true`
  - `X-Data-Age: <seconds>`
  - audit outcome records stale access and age.
- Never serve stale silently.
- If no stale entry exists, return `503`.
- Schema drift/invalid payload is not served from stale cache; return `502`.
- Search caching is optional and not required in the first implementation; person summary/exposures stale behavior is the required demonstration. README documents the choice/scale path.
- Scale-out requires a distributed cache; this is explicitly out of scope and named as a production gap.

### 10.3 Upstream failure modes

The upstream test/demo mode supports:

- timeout (delay beyond gateway deadline);
- repeated 500s;
- partial payload (missing optional/required fields);
- schema drift (renamed/removed/unexpected fields).

Expected gateway behavior:

- timeout/unreachable/circuit open → stale if available, otherwise `503`;
- 500s after retries → stale if available, otherwise `502`;
- invalid JSON/required-field/schema violation → `502`, no stale;
- upstream 404 → `404`;
- upstream 401/403/mTLS failure → `502` (integration failure, not caller auth failure) and alert;
- upstream 429 after retries → `503` + `Retry-After`;
- no upstream internals in the response.

---

## 11. Rate Limiting and Idempotency

### 11.1 Rate limiting

- ASP.NET Core built-in fixed-window limiter.
- Partition by client ID (normalized `azp`/`client_id`/`appid`).
- Default e.g. 60 requests/minute per client; configurable.
- `429` Problem Details with `Retry-After`.
- In-memory, single-instance; distributed limiting is a named production gap.

### 11.2 Idempotency

- Required `Idempotency-Key` on correction POST; missing → `400`.
- Scope/key: client ID + endpoint (route template) + consumer person ID + key. The person ID is part of the stored composite key, so the same key reused against a different person cannot collide.
- Request hash computed from the body; same key + same hash → replay original `201` response with `Idempotency-Replayed: true`.
- Same key + different hash → `409`.
- In-progress duplicate: the single-transaction store serializes it into a `201` replay;
  `409` in-progress would require a two-phase reservation.
- Stored response replay includes the original request ID.
- TTL 24 hours; expired keys are deleted opportunistically on collision. Bulk cleanup is a
  production gap.
- Unique constraint/transaction prevents duplicate correction rows under concurrency.
- Tests cover sequential replay, concurrent replay, different body, missing header, and expiry behavior.

---

## 12. Observability

- Structured JSON console logs using the built-in logging JSON formatter; no Serilog.
- Correlation ID:
  - accepted from `X-Correlation-ID` (validated) or generated;
  - returned on every response;
  - included in logs, audit rows, Problem Details, and upstream requests;
  - upstream echoes/logs it.
- Built-in `Activity`/W3C `traceparent` propagation supplies distributed trace correlation without an OpenTelemetry collector or extra containers. Logs include trace/span IDs.
- No metrics stack, no extra containers. README names an OTel exporter as a production extension.
- Audit relay sink writes structured JSON lines for audit/correction events.
- Health endpoints:
  - `/health/live` — process only.
  - `/health/ready` — audit store and IdP discovery are hard dependencies. Upstream failure
    is reported as Degraded, not Unhealthy, so an instance can still serve marked stale data.
    Relay backlog is observable but not a readiness dependency. Detailed check results are
    Development/Testing only; Production exposes overall status only.
- Graceful shutdown: stop accepting work, stop the relay, checkpoint SQLite WAL where applicable.

---

## 13. Testing Strategy

### 13.1 Framework

- **MSTest 4 only.** Deliberately chosen over xUnit; README states the reason. Do not mix frameworks.
- Built-in `Assert`; no FluentAssertions.
- Deterministic test data from the shared seed.
- Unit tests run without Docker.
- Integration tests require Docker (Keycloak container) but not the full Compose stack.

### 13.2 Unit tests

- Upstream → consumer mapping:
  - integer exposure/confidence codes;
  - epoch and `MM/DD/YYYY` dates;
  - split names;
  - nested service periods → flat exposures;
  - unknown/extra fields tolerated;
  - missing required fields → contract error.
- Person ID mapping.
- Entitlement checks/filtering.
- Request validation.
- Idempotency store logic.
- Audit/outbox transaction behavior (SQLite temp DB).
- Stale cache behavior (fresh/stale/age).
- Error mapping and Problem Details shape.
- 403 vs 404 policy.
- Correlation ID validation/propagation.

### 13.3 Contract tests

Contract and schema validation live in `Gateway.IntegrationTests` alongside the HTTP harness;
a separate empty project would add ceremony without coverage.

- Generate OpenAPI documents for v1 and v2 from the running app.
- Validate live responses against generated component schemas with `JsonSchema.Net` pinned to
  the MIT-licensed 8.x line. (The 9.x line moved to an OSMF EULA and is excluded by policy.)
- Assert both versioned documents expose the expected paths and operations.
- Fail CI if the spec and responses diverge.

### 13.4 Integration tests

Use:

- **Testcontainers Keycloak** (MIT, test-only) with the test realm; obtain real client-credentials tokens. The local Compose stack remains three containers; this container exists only during tests.
- A **real Kestrel upstream stub** over HTTPS requiring a client certificate, with endpoints for records/search/health and test scenario control. Certificates are generated in-test with .NET `CertificateRequest` (simulated CA/server/client), so mTLS is exercised end to end.
- `WebApplicationFactory` for the gateway with:
  - temporary SQLite database (migrations applied);
  - config overrides for Keycloak authority, upstream URL/client cert, cache TTLs, circuit-breaker thresholds, and rate limits;
  - a test log sink for the relay.
- Integration tests disable parallelization within the collection to avoid scenario races.

### 13.5 Required integration coverage

- `401` with no token.
- `403` with a client lacking `records:read`.
- `404` for a non-entitled person, with an audit row written for the denial.
- Authorized person summary and exposures succeed for an entitled client.
- `records-reader-limited` sees only its subset in search.
- Correction POST:
  - missing `Idempotency-Key` → 400;
  - first submission → 201 with request ID;
  - identical replay → original response, one correction row;
  - same key/different body → 409;
  - concurrent duplicate → one row.
- Audit:
  - success row + outbox row;
  - denied row;
  - correction + audit + outbox + idempotency in one transaction;
  - audit failure on success → 503;
  - audit failure on denial → still 403/404 plus critical log.
- mTLS:
  - upstream rejects a client without a certificate;
  - gateway succeeds with its certificate;
  - server certificate validation is not disabled.
- Resilience:
  - timeout/500s produce stale response when cache is warm, with `X-Data-Stale`/`X-Data-Age`;
  - cold cache produces 503/502 as specified;
  - circuit breaker opens after configured failures and half-opens;
  - schema drift/partial payload → 502 without leaking upstream details.
- Rate limit → 429 with `Retry-After`.
- Health:
  - live always OK while process runs;
  - readiness fails when the audit store, upstream, or IdP discovery is unavailable;
  - readiness recovers.
- Contract validation for v1/v2.

### 13.6 Compose smoke test

- `scripts/smoke.sh`:
  - starts/uses the Compose stack;
  - waits for readiness;
  - obtains real tokens from Keycloak for the four clients;
  - exercises authorized/denied reads and a correction replay;
  - checks the upstream rejects plain HTTP/no client cert;
  - checks audit/outbox rows (via SQLite volume) or relay logs;
  - tears down or leaves the stack for inspection via flags.
- CI runs this after unit/integration tests to prove the documented local path.

---

## 14. CI and Licensing

### 14.1 Repository license

- Apache-2.0 `LICENSE` at root.
- `NOTICE` file.
- README "Licensing" section stating Apache-2.0 and the dependency policy.
- SPDX headers optional but encouraged in source files.

### 14.2 Dependency policy

Allowed: MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, PostgreSQL, ISC.

Disallowed: GPL, AGPL, LGPL, SSPL, RSAL, commercial/source-available licenses.

Known dependency inventory:

| Dependency | Purpose | License |
|---|---|---|
| ASP.NET Core / .NET 10 | Runtime | MIT |
| Microsoft.Extensions.Caching.Hybrid | In-memory cache | MIT |
| Microsoft.Extensions.Http.Resilience | HTTP resilience | MIT |
| Polly (transitive) | Resilience policies | BSD-3-Clause |
| Microsoft.AspNetCore.Authentication.JwtBearer | JWT validation | MIT |
| Microsoft.AspNetCore.OpenApi | OpenAPI | MIT |
| Microsoft.Data.Sqlite | SQLite driver | MIT |
| Microsoft.Data.SqlClient | Azure SQL driver | MIT |
| Dapper | Micro-ORM | Apache-2.0 |
| SQLite | Embedded database | Public domain |
| MSTest | Tests | MIT |
| Microsoft.AspNetCore.Mvc.Testing | Integration tests | MIT |
| Testcontainers | Keycloak test container | MIT |
| Microsoft.OpenApi | Contract tests | MIT |
| JsonSchema.Net | Contract validation | MIT |
| Scalar.AspNetCore (optional dev docs) | API docs UI | MIT |
| Keycloak | Local identity provider | Apache-2.0 |

Explicitly not used: EF Core, Npgsql, Redis/Valkey clients, MediatR, AutoMapper, FluentAssertions, xUnit, k6 (AGPL), Dapr.

### 14.3 CI enforcement

GitHub Actions workflow:

1. Restore with locked mode; central package management.
2. Build Release with nullable enabled and warnings as errors.
3. `dotnet format --verify-no-changes`.
4. Unit + contract tests.
5. Integration tests (Docker/Testcontainers Keycloak).
6. Optional Compose smoke (`scripts/smoke.sh`) for local/demo verification; the automated suite does not require the full stack.
7. License check:
   - evaluate NuGet/transitive licenses against the allowlist;
   - fail on disallowed licenses.
   - SBOM generation is optional extra, not required for the core deliverable.
8. Publish test results and coverage artifact.
9. Optional: CodeQL for C# (public repo).
10. Build container images (no push unless deployment workflow).

- `THIRD-PARTY-NOTICES.md` generated/maintained.
- Dependabot for NuGet and GitHub Actions.
- No secrets in CI/logs.

---

## 15. Local Development

### 15.1 Prerequisites

- .NET 10 SDK (pin via `global.json`; 10.0.405 is installed).
- Docker Desktop / Docker Engine with Compose.
- `openssl` for local certificates.
- Bash for scripts (macOS/Linux; Windows via WSL).

### 15.2 One command

```
./scripts/up.sh
```

The script:

1. creates `.env` from `.env.example` if missing (dev-only defaults, gitignored);
2. generates the local CA/server/client certificates if missing;
3. renders the Keycloak realm template with client secrets;
4. runs `docker compose up --build -d`;
5. waits for `/health/ready`;
6. prints the token command and gateway URL.

After the first run, `docker compose up` works directly. This wrapper is necessary because certificates and the templated realm are generated artifacts and must not be committed.

### 15.3 Compose services

| Service | Port | Notes |
|---|---|---|
| gateway | 8080 | external; SQLite volume; readiness includes upstream/Keycloak |
| upstream | 8443 (internal or localhost-bound) | HTTPS; requires client certificate |
| keycloak | 8081 | dev-file; realm import; no database |

Volumes:

- `gateway-data` for SQLite;
- certs (read-only bind mount from gitignored `./certs`);
- rendered realm (read-only bind mount from gitignored `./.generated`).

No extra databases, caches, proxies, or dashboards.

### 15.4 Getting a token and calling the API

README provides exact `curl` commands:

```
# client-credentials token from Keycloak
curl -s -X POST http://localhost:8081/realms/api-showcase/protocol/openid-connect/token \
  -H 'Content-Type: application/x-www-form-urlencoded' \
  -d 'grant_type=client_credentials' \
  -d 'client_id=records-reader' \
  -d 'client_secret=<from .env>'

# authorized read
curl -s http://localhost:8080/v1/persons/PER-000001 \
  -H "Authorization: Bearer $TOKEN"

# wrong scope → 403
# non-entitled person → 404
# correction with idempotency key → 201; repeat → replay
```

Also document:

- how to find a person outside the limited client's entitlement;
- how to verify the upstream rejects non-mTLS connections;
- how to inspect audit/outbox rows in the SQLite file;
- how to reset (`docker compose down -v`, delete generated certs/realm if desired).

---

## 16. Azure Deployment

**Scheduled last and optional if time-boxed.** The core showcase is Phases 1–3; deployment configuration must not delay the gateway pattern, audit semantics, or README.

### 16.1 Target topology

- **Azure Container Apps environment** with one app:
  - gateway container (external ingress, port 8080, scale-to-zero, max 1 replica);
  - upstream sidecar (internal, port 8443, mTLS; no ingress).
- **Azure SQL** serverless database; managed identity authentication.
- **Microsoft Entra ID** app registrations:
  - two apps with `Records.Read` and different entitlements;
  - one app without the role;
  - audience/issuer config for the gateway.
- **Azure Key Vault** for mTLS certificates and any required secrets.
- **Azure Container Registry** or GHCR for images; managed identity pull where possible.
- **Log Analytics** for container/structured logs.
- **ACA Job** for database migrations and deterministic seeding.

### 16.2 Why a sidecar

ACA HTTP ingress terminates TLS, so separate Container Apps would not preserve true gateway→upstream mTLS at the application layer. Running the upstream as a sidecar keeps TLS and client-certificate validation end to end over localhost while still allowing the gateway app to scale to zero. This is a documented decision (ACA vs AKS trade-off).

### 16.3 Configuration

- `Store:Provider=AzureSql`; managed identity connection string; no password.
- `Authentication` authority/audience for Entra discovery; Keycloak settings absent in production.
- mTLS server/client certificates loaded from base64 PFX/ACA secrets/Key Vault; no files committed.
- Cache/rate-limit settings per instance; max 1 replica for the demo.
- `ASPNETCORE_ENVIRONMENT=Production`; detailed errors off.
- Health probes:
  - gateway liveness `/health/live`;
  - gateway readiness `/health/ready` (Azure SQL, upstream sidecar, Entra discovery).
- Scale-to-zero; scale-out path documented (distributed cache, distributed rate limiting, outbox relay concurrency, Azure SQL already shared).

### 16.4 Deployment workflow

- Bicep modules for Log Analytics, ACA environment, Azure SQL, Key Vault, ACR, Container App, ACA job.
- Container build/push workflow.
- Migration/seed job runs before or alongside the new revision.
- Deployment smoke test:
  - readiness;
  - Entra token for an entitled app;
  - authorized/denied reads;
  - correction replay;
  - audit row present.
- README documents Entra app registration steps, role assignments, entitlement seeding, certificate rotation, and rollback.

### 16.5 Production gaps stated plainly

- Certificate rotation/enterprise CA integration.
- Private networking/firewall for Azure SQL.
- SQL backup/HA/failover.
- Distributed cache and distributed rate limiting.
- Distributed outbox relay concurrency.
- OpenTelemetry exporter/APM integration.
- Entra app-registration automation.
- Audit retention/archival policy and WORM storage.
- Secret rotation and Key Vault access model.
- No client→gateway mTLS.

---

## 17. Implementation Phases

Phases 1–3 are the core showcase. Phase 4 (Azure) is optional if time remains; do not let deployment ceremony delay the gateway pattern, audit semantics, and README reasoning.

### Phase 1 — Foundation and read path

Tasks:

- Initialize repository; add Apache-2.0 `LICENSE`, `NOTICE`, `.gitignore`, `.editorconfig`.
- Pin SDK (`global.json`), central package management, lock files, build props (nullable, warnings-as-errors, deterministic builds).
- Create solution/projects: Gateway.Api, Gateway.Core, Gateway.Infrastructure, Upstream.Api, tests.
- Add Dockerfiles and `docker-compose.yml` (gateway, upstream, Keycloak).
- Generate local CA/server/client certificates and require mTLS on the upstream from the first commit; configure the gateway client certificate/trust. Do not build the upstream over plain HTTP and retrofit TLS later.
- Add synthetic seed fixture and deterministic generation.
- Implement upstream awkward model + read-only records/search/health endpoints.
- Implement gateway ID mapping, entitlements, consumers.
- Implement person summary, exposures, search (v1), then v2 grouped exposures.
- Generate OpenAPI documents for both versions.
- Implement JWT authentication, scopes, client-ID normalization, entitlement authorization.
- Implement health live/ready.
- Add correlation ID, structured JSON logging, unified exception/Problem Details handling.
- Initial README skeleton and decision log.
- Unit tests for mapping, ID resolution, entitlement logic.
- Local Keycloak realm template + bootstrap scripts.

Acceptance:

- `./scripts/up.sh` starts everything and readiness passes.
- A token from Keycloak authorizes a read.
- Wrong scope → 403; non-entitled person → 404.
- Upstream rejects a client without a certificate; gateway mTLS succeeds; certificate validation is not disabled.
- `docker compose up` has exactly gateway, upstream, Keycloak.

### Phase 2 — Audit, one write, resilience

Tasks:

- Add Keycloak client-cert? No: JWT only; document client→gateway mTLS exclusion.
- Implement SQLite store abstraction with Dapper for audit/outbox/person map/entitlements/corrections/idempotency; add migrations.
- Implement audit + outbox transaction paths and fail-closed semantics.
- Implement background outbox relay to structured log sink.
- Implement correction-request POST with validation, idempotency, replay, 201/409/400.
- Add HybridCache fresh/stale logic and stale headers; audit stale access.
- Add Polly resilience: timeout, jittered retries, circuit breaker, half-open.
- Add rate limiting (per client, fixed window, 429 + Retry-After).
- Add RFC 9457 error mapping for all statuses, including upstream failures and audit failures.
- Add upstream failure simulation modes for tests/demos.
- Tests: audit denied access, audit fail-closed, idempotency replay/concurrency, stale marker, circuit breaker, rate limit, upstream error mapping.
- Add audit/outbox/readiness documentation.
- Begin contract/integration test infrastructure.

Acceptance:

- Denied access produces an audit row.
- Replayed correction request creates exactly one row and returns the original response.
- Upstream failure produces a marked-stale response, then 503 when cache is cold.
- Circuit breaker opens and half-opens as configured.
- Audit write failure on a successful read returns 503; on a denied read, the denial is preserved and logged.

### Phase 3 — Proof, CI, documentation

Tasks:

- Complete unit/contract/integration test suites; MSTest only.
- Add OpenAPI response validation tests for v1/v2.
- Add GitHub Actions CI: build, format, unit/contract, integration, Compose smoke, license check.
- Add `THIRD-PARTY-NOTICES.md`, README licensing section, dependency policy enforcement.
- Complete README: architecture diagram, decision log, exclusions, run/token/cert instructions, production gaps, environment differences, versioning, 403/404, fail-closed, stale cache, scale-out.
- Write the six ADRs that defend real decisions.
- Final security/license/secret scan.

Acceptance:

- CI green: build, tests, contract tests, license check. Local smoke script passes.
- README curl examples work verbatim on a clean checkout.
- No secrets, excluded technologies, or non-permissive dependencies in the repository.

### Phase 4 — Azure deployment (optional, time permitting)

Tasks:

- Add Bicep/ACA deployment configuration, migration/seed job, Entra setup docs, deployment workflow.
- Run a deployment smoke test (manual or CI with Azure OIDC), and document results.

Acceptance:

- Deployed ACA revision reaches readiness, serves an entitled read, denies the others, records audit, and accepts an idempotent correction.
- Deployment is documented as the optional production path; local Compose remains the primary demonstration.

---

## 18. Decisions Recorded in the README

Where the specification leaves a choice open, pick the simpler option and record it:

| Decision | Choice |
|---|---|
| API style | Minimal APIs everywhere |
| Scope failure vs resource entitlement failure | 403 vs 404; 404 avoids existence disclosure |
| Stale response signaling | `X-Data-Stale: true`, `X-Data-Age: <seconds>` |
| Cache TTLs | 60s fresh, 15m stale (configurable) |
| Audit relay sink | Structured JSON log sink |
| Search audit granularity | One audit row per returned person; bulk consumer-ID lookup |
| Synthetic data seeding | Shared deterministic fixture; gateway maps upstream IDs to gateway IDs |
| Person ID format | `PER-000001` … `PER-000200` |
| Entitlement subsets | `records-reader` broader; `records-reader-limited` smaller |
| Idempotency TTL | 24h |
| Idempotency key scope | client ID + endpoint route + consumer person ID + key (person is part of the composite key) |
| Deployment sequencing | Azure/Bicep last; optional if time-boxed |
| Rate limit default | 60 requests/min per client, configurable |
| Integration test identity | Testcontainers Keycloak with real client-credentials tokens |
| Integration test upstream | Real Kestrel HTTPS stub requiring client cert; in-test certificates |
| Contract validation | `Microsoft.OpenApi` + `JsonSchema.Net`, test-only |
| ACA mTLS | Upstream sidecar to preserve end-to-end mTLS; client identity pinned (CN=gateway, optional thumbprint) |
| Client→gateway mTLS | Not included; JWT only |
| Developer docs UI | Scalar/OpenAPI mapped only in Development/Testing; Production returns 404 |
| Observability | Structured JSON logs + correlation + built-in Activity trace context; no OTel collector |
| Local bootstrap | `./scripts/up.sh` wraps Compose because certs/realm are generated |
| Azure SQL tests | Local tests use SQLite; Azure SQL path validated by deployment smoke/unit dialect tests |
| Correction resource | 201 returns full representation + `Location`; owner-only GET; read audited fail-closed |

---

## 19. Risks and Mitigations

| Risk | Mitigation |
|---|---|
| ACA ingress terminates TLS, breaking gateway→upstream mTLS | Run upstream as a sidecar in the gateway Container App; document ACA vs AKS trade-off |
| SQLite/Azure SQL dialect differences | Isolate provider SQL, separate migrations, unit-test dialect behavior, deployment smoke test against Azure SQL |
| Keycloak client secrets in repository | Realm template + environment substitution; `.env` gitignored; dev-only defaults labeled |
| Testcontainers Keycloak startup flakiness/slow CI | Shared container fixture, readiness wait on token endpoint, disable integration test parallelization |
| Audit fail-closed semantics conflict with denied-access behavior | Explicit code paths and tests: success audit failure → 503; denial audit failure → deny + alert |
| Search audit volume (per record) | Synthetic data is small; document scale path and potential batching |
| Scale-to-zero stops the outbox relay | Rows accumulate; relay drains on wake; document lag/alerting; max 1 replica |
| Entra claims differ from Keycloak | Claims normalization for scope/client ID; document Entra app roles; deployment smoke |
| No local Azure SQL instance | SQLite for local tests; Azure SQL validation in deployment; keep dialect surface small |
| OpenAPI contract validation complexity | Test-only permissive libraries; validate representative schemas; avoid hand-written parsers |
| One-command Compose on a fresh clone | `scripts/up.sh` generates certs/realm before Compose; document that direct `docker compose up` follows first bootstrap |
| Certificate expiration/rotation | Short-lived dev certs; README rotation procedure; Azure Key Vault/overlapping revisions |
| Old/stale cache violating entitlements | Authorization before cache; stale response still filtered/fetched under current entitlement; tests |
| Audit table growth | Document retention/archival as production gap; index by time; no destructive cleanup in demo |

---

## 20. README Deliverables

The README is half the project's value and must include:

1. Project purpose and synthetic-data disclaimer.
2. Architecture diagram (Mermaid) and component responsibilities.
3. Local quick start:
   - one command;
   - token acquisition;
   - curl examples for allowed, denied, non-entitled, correction replay;
   - certificate generation;
   - reset instructions.
4. API overview: v1/v2, versioning policy, pagination, errors, rate limits.
5. Security model: JWT, Keycloak local/Entra deployed, scopes, entitlements, 403 vs 404, mTLS.
6. Audit/outbox:
   - fail-closed rationale;
   - relay behavior;
   - what is logged and what is deliberately not;
   - NIST alignment note (optional, no certification claim).
7. Resilience/cache:
   - retries/timeout/circuit breaker;
   - stale semantics and headers;
   - schema-drift handling.
8. Decision log:
   - mapping layer vs pass-through;
   - versioning policy;
   - Keycloak + .NET validation split;
   - mTLS scope and ACA sidecar;
   - outbox for audit;
   - read-only upstream + one local write;
   - SQLite → Azure SQL, Keycloak → Entra;
   - HybridCache now, distributed cache later;
   - Container Apps vs AKS;
   - ACA sidecar for mTLS;
   - MSTest vs xUnit.
9. Deliberate exclusions with reasons: CQRS/mediator, webhooks, EF Core, PostgreSQL, Redis/Valkey, Dapr, Aspire/extra containers.
10. Licensing:
    - Apache-2.0;
    - dependency policy;
    - CI enforcement;
    - third-party notices.
11. Testing strategy and why MSTest.
12. Deployment path (if Phase 4 is built):
    - ACA topology;
    - Azure SQL/Entra/Key Vault;
    - migrations/seed;
    - smoke test.
13. Production gaps stated plainly:
    - certificate rotation;
    - distributed cache/rate limiting;
    - secrets management;
    - SQL HA/private networking;
    - audit retention/WORM;
    - OTel exporter.
14. Environment differences:
    - SQLite → Azure SQL;
    - Keycloak → Entra;
    - separate Compose services → ACA sidecar;
    - HTTP local → HTTPS ingress.
15. Scale-out path:
    - Azure SQL already shared;
    - distributed HybridCache L2;
    - distributed rate limiting;
    - relay concurrency/claiming;
    - entitlement filtering strategy at scale.
16. Repository license and contribution notes.

---

## 21. ADR Backlog

Only decisions that genuinely need defending get an ADR:

- `0001` Mapping layer, not pass-through.
- `0002` Fail-closed audit and outbox semantics.
- `0003` SQLite locally, Azure SQL deployed; Dapper behind a store abstraction.
- `0004` Keycloak locally, Entra ID deployed; IdP-agnostic JWT validation.
- `0005` 403 vs 404 and existence disclosure.
- `0006` Deliberate exclusions: CQRS/mediator, EF Core, PostgreSQL, Redis/Valkey, Dapr, webhooks.

---

## 22. Definition of Done

- [ ] `./scripts/up.sh` from a clean checkout brings up gateway, upstream, Keycloak.
- [ ] Readiness passes; liveness independent.
- [ ] Real Keycloak client-credentials tokens authorize reads.
- [ ] Wrong scope → 403; non-entitled person → 404; both audited.
- [ ] Upstream rejects non-mTLS calls; gateway mTLS works; cert validation is not disabled.
- [ ] Audit entry written for successful and denied access; fail-closed behavior verified.
- [ ] Correction POST requires idempotency key; replay creates one row; 409 on conflict.
- [ ] Stale cache fallback marked with `X-Data-Stale`/`X-Data-Age`; never silent.
- [ ] Circuit breaker opens/half-opens; upstream failures map to 502/503 without leaking internals.
- [ ] Rate limit returns 429 + Retry-After.
- [ ] v1 and v2 OpenAPI documents; contract tests pass.
- [ ] MSTest suite covers required scenarios; CI green.
- [ ] Dependency license check passes (SBOM optional); no GPL/AGPL/LGPL; Apache-2.0 LICENSE/NOTICE.
- [ ] README contains architecture, decision log, exclusions, licensing, run/token/cert instructions, production gaps, environment differences.
- [ ] (Optional stretch) ACA/Bicep config exists; deployment smoke test documented/run.
- [ ] No secrets, no real data, no excluded technologies.
- [ ] Scale-out and production gaps are stated plainly.

---

## 23. Non-Goals

- No consumer UI.
- No real data.
- No user-facing login flow.
- No multi-tenancy beyond client entitlement.
- No attempt to replicate any real government system; pattern only, synthetic throughout.
- No CQRS, mediator, EF Core, PostgreSQL, Redis/Valkey, Dapr, or webhooks.
- No distributed cache, distributed rate limiting, or horizontal scale-out in the demo.
- No live Azure deployment requirement for local development; deployment config is a late, optional stretch.

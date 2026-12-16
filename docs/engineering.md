# Engineering notes

[Project overview](../README.md) · [Local setup](local-demo.md) · [HTTP reference](api-contract.md)

## Security

### Authentication

- Keycloak locally, dev-file store, realm imported from
  [`deploy/keycloak/realm.template.json`](../deploy/keycloak/realm.template.json).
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

Compose mounts only the public CA certificate and each service’s own leaf certificate
and key as read-only files. The Bash bootstrap restricts the certificate and realm
directories to the host owner. It sets the mounted files to mode 644 so the container
users can read them. The CA key stays on the host with mode 600.
Do not use these certificates outside local development. The planned production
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
- Readiness writes a probe audit entry and outbox event in one SQLite transaction
  and rolls it back. Missing tables and rejected inserts fail the probe without leaving
  synthetic events. Liveness and the background relay are independent of this check.

The audit table is append-only via SQLite triggers. Logs and audit payloads carry the
correlation ID. See [ADR 0002](adr/0002-fail-closed-audit.md).

## Cache and resilience

- In-memory **HybridCache** only. No distributed cache.
- Successful mapped person data is cached for `Cache:FreshSeconds` (default 60 seconds)
  and retained for up to 15 minutes for stale fallback.
- A timeout, transport failure, open circuit or upstream 5xx can return cached data
  for a single person. Each fallback sets `X-Data-Stale: true` and `X-Data-Age` in
  seconds. The audit outcome is `stale`. Without a retained copy the call fails.
- An upstream 404, 401 or 403 removes the retained copy. A later outage cannot
  revive it. Upstream throttling returns `503` with `Retry-After`. Other upstream
  4xx responses except timeouts also skip fallback.
- The upstream response ID must match the resolved ID. The gateway rejects
  missing or null `servicePeriods` and `exposures` collections and null entries
  with `502`. Explicitly empty arrays are valid.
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

Idempotency is keyed by client ID, versioned operation, consumer person ID and key.
The operation name is part of the persistent contract. Audit entries retain the raw
request path. [Migration 003](../src/Gateway.Infrastructure/Persistence/Sqlite/Migrations/003_correction_operations.sql)
maps old paths to operation names. If multiple URL spellings already created
corrections, it selects the most recent key for replay and preserves historical rows.
The [retry contract](api-contract.md#correction-retries) covers the 24-hour retention window.

The correction transaction uses `BEGIN IMMEDIATE` plus the unique composite key. There is
no process-local semaphore; the concurrency guard is a database constraint that remains
valid for the Azure SQL provider. See
[ADR 0003](adr/0003-sqlite-and-azure-sql.md).

Because the correction, audit, outbox, and idempotency rows commit in one transaction, a
duplicate request that arrives while the first is in progress waits on the write lock and
then replays the committed `201`; SQLite does not return `409` for an in-progress duplicate.
A future two-phase store could add that behavior, but it would give up the single-transaction
guarantee.

## Testing

The two MSTest projects cover the mapping rules, database and HTTP behavior.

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

The [CI workflow](../.github/workflows/ci.yml) checks the following on pushes to main and on pull requests.

- restore with committed lock files (`--locked-mode`);
- Release build with warnings as errors;
- `dotnet format --verify-no-changes`;
- unit and integration tests with Docker and Testcontainers
- a clean Compose bootstrap and both Bash and PowerShell smoke tests on Linux
- a coverage gate (`scripts/check-coverage.py`) merging both Cobertura reports and
  requiring at least 85% line coverage in each of `Gateway.Api`, `Gateway.Core`, and
  `Gateway.Infrastructure` (generated sources excluded);
- `nuget-license` against an explicit allowlist.

Allowed licenses: **MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, PostgreSQL, ISC**.
No GPL/AGPL/LGPL, SSPL, RSAL, or commercial/source-available dependencies.

The repository license is **Apache-2.0**, chosen for its explicit patent grant and
trademark clause. See [Licensing](#licensing).

## Production gaps and environment differences

The Compose stack is implemented. The Azure column describes planned work.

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
| Deployment | Compose | ACA Bicep + ACA job for migrations/seed (planned) |
| Telemetry | structured logs + trace context | OpenTelemetry exporter/APM integration |
| Secrets | gitignored `.env` | Key Vault/managed identity; no secrets in repo |

The ACA/Bicep deployment is **not included in the current implementation** and is left as
an optional future phase; the intended topology and the SQLite/Azure SQL and Keycloak/Entra
differences are documented above so the boundary is explicit. The local Compose path is the
primary demonstration. See [the roadmap](roadmap.md) for the phased path and the
exit check for each phase.

### Scale-out path

- Implement the Azure SQL provider for a shared store.
- Add distributed cache for cross-replica cache coherence.
- Add a distributed rate limiter.
- Make outbox relay claiming concurrency-safe or run a single relay with leader election.
- Push entitlement filtering/indexing closer to the data source as record volume grows;
  the current search filters after upstream matching because the synthetic set is 200
  records.
- The SQLite demo is single-writer; do not treat it as a horizontally scalable queue.

## Licensing

The repository is licensed under **Apache-2.0** ([LICENSE](../LICENSE)). Apache-2.0 was
chosen over MIT for its explicit patent grant and trademark clause.

Dependency policy:

1. Microsoft first-party packages where available.
2. Permissive third-party packages only: MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause,
   PostgreSQL, ISC.
3. No GPL/AGPL/LGPL, SSPL, RSAL, or commercial/source-available dependencies.
4. Enforced in CI with `nuget-license`; lock files are committed and restored with
   `--locked-mode`.
5. [`THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md) records the resolved dependency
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

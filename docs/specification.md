# API Showcase — Build Specification

Audience: an AI coding agent building this project.
This spec is authoritative. Where it says MUST / MUST NOT, do not
substitute your own defaults. Where it leaves a choice open, pick the
simpler option and record the decision in the README.

## Purpose

A public GitHub project demonstrating a secure mapping-layer API
gateway — the pattern used when one agency's applications consume
another agency's records through a versioned, authenticated,
audited contract. Synthetic data only. The project demonstrates
engineering judgment: every component must justify its operational
cost, and the README explains each decision and each deliberate
exclusion.

## Hard constraints

- Language/stack: C# on current .NET (LTS). ASP.NET Core minimal
  APIs or controllers — pick one, be consistent.
- License: Apache 2.0 for the repo (LICENSE file at root).
- Dependencies: Microsoft first-party preferred. Third-party only if
  permissively licensed (MIT, Apache 2.0, BSD). NO GPL/AGPL/LGPL
  dependencies. Add a CI check that fails on non-permissive
  dependency licenses.
- MUST NOT use: CQRS, mediator libraries (MediatR etc.), EF Core,
  PostgreSQL, Redis/Valkey, Dapr, webhooks. These exclusions are
  deliberate and documented in the README; do not reintroduce them
  as "best practice."
- Persistence: SQLite locally (audit log, outbox, correction
  requests); Azure SQL when deployed. Azure Container Apps has no
  durable local disk, and SQLite on Azure Files/SMB is not
  defensible (WAL does not work over SMB, locking is unreliable) —
  do not do it. Data access via Dapper or raw ADO.NET behind a
  small repository abstraction so the store switches by
  configuration, not code changes. Keep SQL dialect-neutral where
  practical; isolate the differences.
- Cache: .NET HybridCache (in-memory). No distributed cache.
- Local run: `docker compose up` brings up everything. Target
  containers: gateway, upstream, Keycloak. Nothing else.
- Deployment target: Azure Container Apps (scale-to-zero). Provide
  deployment config/scripts but local Compose is the primary path.

## Architecture

Three components:

1. **Upstream service** ("agency records system"). Owns synthetic
   personnel/exposure records in its OWN awkward data model: its own
   identifiers, coded values (e.g. exposure type as integer codes),
   dates in a non-ISO format, nested structures that don't match
   consumer needs. Read-only API. This awkwardness is intentional —
   do not clean it up.
2. **Gateway** (the showcase). Exposes a clean, versioned consumer
   API. Responsibilities:
   - Map upstream model → consumer model (anti-corruption layer).
   - Resolve identity: consumer-facing person ID ↔ upstream ID.
     Maintain the mapping explicitly; do not leak upstream IDs in
     consumer responses.
   - Authenticate callers (OAuth 2.0 JWT from Keycloak; mutual TLS
     on the gateway→upstream leg, and optionally client→gateway).
   - Authorize: scope checks AND resource-level entitlement checks.
   - Audit every record access (outbox pattern, see below).
   - Resilience on the upstream leg (Polly): timeouts, jittered
     retries on idempotent reads, circuit breaker, stale-cache
     fallback with staleness surfaced in the response.
3. **Identity provider.** Locally: Keycloak in Docker, dev-file
   store with realm import (no database needed locally), realm
   configured as code (import JSON in repo). Deployed to Azure:
   Microsoft Entra ID (first-party; Keycloak in production would
   need a real database, which this project deliberately avoids).
   The gateway validates JWTs from either issuer by configuration
   (issuer/audience) — IdP-agnostic validation is part of the
   demonstration. Client-credentials grant for service-to-service
   callers in both cases.

Flow inside the gateway stays explicit and linear:
endpoint → authentication (framework) → authorization (your code) →
mapping service → upstream client. No mediator, no handler pipeline.

## Domain model

Synthetic data: generate ~200 persons with exposure records.
Fields (consumer model): personId (gateway-issued), fullName,
dateOfBirth, servicePeriods[], exposures[] each with type (named
enum, e.g. BurnPit, AgentOrange, Asbestos, Radiation, Chemical),
location, startDate, endDate, confidence (Confirmed/Probable/
Possible). Upstream model represents the same facts with integer
codes, split name fields, epoch or MM/DD/YYYY dates, and its own
record IDs. Seed data generated deterministically (fixed seed) so
tests are stable. No real personal data anywhere.

## Consumer API (gateway)

Versioned: /v1 and /v2 side by side. v2 contains exactly one
breaking change vs v1 (e.g. exposures grouped by type instead of a
flat list), handled by running both versions concurrently. Document
the versioning policy in the README.

Endpoints (both versions unless noted):
- GET /v{n}/persons/{personId} — person summary.
- GET /v{n}/persons/{personId}/exposures — exposure list.
- GET /v{n}/persons?query= — search by name fragment (paginated).
- POST /v{n}/persons/{personId}/correction-requests — the ONE write.
  Consumer submits "this record looks wrong" with a reason. Stored
  locally via outbox; NEVER written through to upstream (upstream
  is read-only and not our data). Requires Idempotency-Key header;
  a retried submission with the same key MUST NOT create a second
  request. Returns 201 with request ID; replay returns the
  original response.
- GET /health/live, GET /health/ready — readiness reflects
  upstream and Keycloak reachability.

Errors: RFC 9457 problem details everywhere. Consistent shape for
400/401/403/404/409/429/502/503. Upstream failures map to 502/503
with correlation ID, never leak upstream internals or stack traces.

Rate limiting: per-client fixed window; 429 with Retry-After.

## Security requirements

- Keycloak realm as code: at least two clients —
  `records-reader` (scope records:read, entitled to a subset of
  persons) and `records-reader-limited` (same scope, entitled to a
  different/smaller subset) — plus one client with NO records scope
  to prove 403s. Entitlement is data-driven (which persons a client
  may read), enforced in gateway code, not just scopes.
- JWT validation via ASP.NET Core JwtBearer: issuer, audience,
  lifetime, signing keys from Keycloak discovery. No hand-rolled
  token parsing.
- Authorization failures: 403 for insufficient scope or
  entitlement; do not reveal whether a non-entitled person exists
  (404 vs 403 choice must be deliberate and documented).
- Mutual TLS gateway→upstream: local certificate authority
  (script in repo generates CA + service certs for dev). Upstream
  rejects connections without a valid client certificate. Document
  production certificate rotation in the README.
- Secrets: none in repo. Dev certs generated by script; Keycloak
  admin credentials via environment with dev defaults clearly
  marked dev-only.

## Audit + outbox

Every record access (success AND denied) writes an audit entry:
timestamp, client ID, person ID, endpoint, outcome, correlation ID.
Audit entry and any state change commit in ONE SQLite transaction;
a background relay publishes outbox rows (to a log/file sink for
the demo) and marks them sent. Correction requests use the same
outbox.

Fail-closed semantics (deliberate; README explains why):
- If the audit row cannot be committed, the request FAILS. No
  unlogged access to records — an unlogged access is a compliance
  failure, a refused request is an availability blip.
- Relay failure is different: if the background relay is down,
  requests proceed and outbox rows accumulate until it drains.
  Durability is synchronous; delivery is not.
- Denied access with a failed audit write: still deny (403),
  emit the audit failure to structured logs and alert. An audit
  failure must never convert a denial into a success, or a success
  into a silent one.
- The audit store is therefore a hard dependency: its health is
  part of the readiness check.

## Resilience (upstream leg, Polly)

- Per-request timeout (fail fast, ~2s).
- Retries: max 3, exponential backoff with jitter, idempotent GETs
  only.
- Circuit breaker: opens after repeated failures, half-open probe.
- Stale-cache fallback: if upstream is unreachable and a cached
  response exists, serve it with a header/field marking it stale
  and its age. Never serve stale silently.
- Upstream stub failure modes for tests: timeout, 500s, partial
  payload, schema drift (unexpected field / missing field).

## Observability

Structured logging (JSON) with correlation ID propagated
client→gateway→upstream. Health endpoints as above. OpenTelemetry
traces/metrics if low-cost; otherwise logging + health is enough —
do not add a metrics stack that needs extra containers.

## Testing

- Test framework: MSTest, chosen deliberately over the AI-default
  xUnit; README states this. Do not mix frameworks.
- Contract tests: consumer API responses validate against the
  OpenAPI spec.
- Integration tests: real Keycloak-issued tokens (test realm),
  simulated certificates for mTLS, stubbed upstream with the
  failure modes above. Tests MUST cover: 401 no token, 403 wrong
  scope, 403/404 non-entitled person, idempotent correction-request
  replay, audit entry written on denied access, circuit breaker
  opens, stale response marked stale.
- CI (GitHub Actions): build, test, dependency-license check.

## README requirements (half the project's value)

- Architecture diagram (Mermaid) and component responsibilities.
- Decision log: mapping layer vs pass-through; versioning policy;
  Keycloak + .NET validation split; mTLS scope; outbox for audit;
  read-only upstream + one local write; Container Apps vs AKS;
  SQLite/HybridCache now, named scale-out path.
- Deliberate exclusions with reasons: CQRS/mediator, webhooks,
  EF Core, PostgreSQL, Redis/Valkey, Dapr.
- Licensing section: Apache 2.0, dependency policy, CI enforcement.
- How to run: one command locally; how to get a token and call the
  API (curl examples); how certs are generated.
- Production gaps stated plainly: certificate rotation,
  distributed cache, secrets management. Environment differences
  stated plainly too: SQLite→Azure SQL and Keycloak→Entra ID
  between local and deployed, and why (no durable disk in
  Container Apps; Keycloak needs a database in production).

## Build sequence

Phase 1: repo skeleton, LICENSE, Compose (gateway + upstream +
Keycloak), synthetic data, OpenAPI contract, mapping layer, JWT
auth + scope/entitlement authorization, health endpoints.
Verify: docker compose up; token from Keycloak; authorized read
works; wrong-scope and non-entitled reads fail correctly.

Phase 2: mTLS with local CA, audit + outbox, correction-request
write with idempotency, Polly resilience + stale cache, rate
limiting, problem-details errors.
Verify: upstream rejects non-mTLS calls; denied access appears in
audit; replayed POST creates one request; killing upstream yields
marked-stale responses, then 503s when cache is cold.

Phase 3: tests (contract + integration), CI with license check,
README complete, Azure Container Apps deployment config.
Verify: CI green; README curl examples work verbatim.

## Non-goals

No UI. No real data. No user-facing login flows (service-to-service
only). No multi-tenancy beyond client entitlement. No attempt to
replicate any real government system — pattern only, synthetic
throughout.

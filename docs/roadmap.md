# Roadmap: from local showcase to deployed service

Status: **designed, not deployed.** The local Compose stack is the implementation.
This document is the phased path to production, with an exit check per phase.
No phase starts until the exit check of the previous phase passes.

The boundary that makes this possible already exists in code: `Gateway.Core` ports
(`IPersonDirectory`, `IEntitlementStore`, `IAuditWriter`, `ICorrectionWriter`,
`ICorrectionReader`, `IOutboxStore`, `IPersonCache`, `IUpstreamRecordSource`) hide the
provider. Azure work replaces implementations behind those ports. It does not redesign
the gateway.

## Phase 0 — Local showcase hardening (current)

- One-command demo, smoke script, versioned OpenAPI with bearer scheme for Scalar.
- Unit tests for scope claims, correlation, and health output; integration tests
  against real Keycloak, a real mTLS upstream, and direct SQLite assertions.

Exit check: `dotnet test` green for both test projects, `dotnet format
--verify-no-changes` clean, and `./scripts/smoke.sh` passes against Compose.

## Phase 1 — Azure SQL provider

- Implement the store ports over Azure SQL with Dapper and ADO.NET transactions.
  Keep the correction transaction all-or-nothing: correction, audit, outbox, and
  idempotency rows commit together, guarded by the same unique composite key.
- Ship migrations as reviewed, versioned scripts run by a one-off job. No startup
  auto-migration against a shared production database.
- Connect with managed identity. No connection-string secrets in configuration.

Exit check: the integration suite passes against a real SQL Server instance in CI
with the Azure SQL provider selected, and the SQLite suite still passes unchanged.

## Phase 2 — Azure Container Apps deployment

- One Container App for the gateway with the upstream as a sidecar, so mTLS stays
  at the application layer. ACA ingress terminates caller-facing TLS, which is why
  the sidecar shape matters.
- Certificates from Key Vault with overlapping revisions for rotation. Production
  mode maps no docs endpoints and returns only overall health status.
- Private networking for SQL, `AllowedHosts` set to the deployed FQDN.

Exit check: the smoke script passes against the deployed FQDN, including the mTLS
rejection check without a client certificate and 404s for `/openapi` and `/scalar`.

## Phase 3 — Microsoft Entra ID

- Register the gateway API and one app registration per caller client. Grant
  client-credentials tokens with the `Records.Read` and `Corrections.Write` app
  roles. `ScopeClaims` already normalizes Entra `scp` and `roles` claims and the
  `appid` claim alongside the local Keycloak shapes.
- Seed `client_entitlements` by Entra app ID. Issuer, audience, and metadata
  address stay configuration, so this phase changes deployment, not code paths.

Exit check: an Entra token reads an entitled record, a wrong-scope token gets 403,
a non-entitled record gets 404, and the local Keycloak stack still works unchanged.

## Phase 4 — Scale-out hardening

- Distributed L2 cache behind `IPersonCache`, and a distributed rate limiter.
  The in-memory versions are correct for one replica only.
- Make outbox relay claiming concurrency-safe, or run one relay with leader
  election. Delivery stays at-least-once with event IDs for dedupe.
- Periodic cleanup for expired idempotency keys, and a retention and archival
  policy for the audit log, including WORM storage where required.
- Push search paging and entitlement filtering toward the data source. The
  current search loads the upstream match set in full.

Exit check: two replicas serve coherent cache and rate-limit behavior, and two
relays cannot claim the same outbox row in a test.

## Phase 5 — Telemetry export

- Add an OpenTelemetry exporter behind configuration for traces and metrics.
  Structured JSON logs and W3C trace context already exist and stay the fallback.
- Alert on audit-store failures, outbox backlog age, and upstream circuit state.

Exit check: one request traces from gateway to upstream under one correlation ID
in the chosen backend, with no collector required for the local demo.

## Explicit non-goals

- No Bicep or Terraform in this repository until Phase 1 exists. Infrastructure
  files written before the provider would rot against an unbuilt design.
- No public demo deployment of synthetic health-record data. The deployed smoke
  check runs in the owner's subscription only.
- No consumer UI, no write-through to the upstream, and no real personal data at
  any phase.

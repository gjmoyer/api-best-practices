# API Showcase Gateway

[![CI](https://github.com/gjmoyer/api-best-practices/actions/workflows/ci.yml/badge.svg)](https://github.com/gjmoyer/api-best-practices/actions/workflows/ci.yml)

A .NET 10 gateway that turns 200 synthetic records into two versioned REST APIs.
It gives each caller access to specific people, translates legacy data formats,
and records every successful read in an audit log.

**What happens when the audit store fails?** An authorized read returns `503` without
disclosing the record. A caller who lacks the required scope still gets `403`.
The [integration tests](tests/Gateway.IntegrationTests/GatewayBehaviorTests.cs#L699)
exercise both cases by removing the audit table from a temporary database.

## Run the demo

With Docker Compose, OpenSSL, Bash, curl and Python 3 installed, run these commands
from the repository root. [Windows instructions and prerequisites](docs/local-demo.md)

```bash
./scripts/up.sh
./scripts/smoke.sh
```

The smoke test gets real Keycloak tokens, checks access decisions, submits a
correction and retries it with a trailing slash. It verifies that both responses
contain the same request ID and that a different reason returns `409`.

Explore [Scalar](http://localhost:8090/scalar) or request a record directly.

```bash
TOKEN=$(./scripts/get-token.sh records-reader)
curl -fsS http://localhost:8090/v1/persons/PER-000001 \
  -H "Authorization: Bearer $TOKEN" | python3 -m json.tool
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

Here’s how the [mapper](src/Gateway.Core/Upstream/UpstreamMapper.cs) and ID
directory transform the [first synthetic record](seed/upstream-persons.json#L4).

| Upstream field | Gateway response |
| --- | --- |
| Agency ID `A-100001` | Gateway-issued `PER-000001` |
| `Marcus`, `P.`, `Farrell` in separate fields | `Marcus P. Farrell` |
| Birth date `12/02/1970` | ISO date `1970-12-02` |
| Three exposures nested under a service period, with both epoch and text dates | Three exposures, latest end date `2020-07-06` |

For the exposure details, compare `/v1/persons/PER-000001/exposures` with
`/v2/persons/PER-000001/exposures`. Version 1 returns a flat list. Version 2
groups the same exposures by type. Stop the demo with `./scripts/down.sh`.

## Architecture

```mermaid
flowchart LR
    Caller[Service client] -->|Client credentials| Keycloak
    Caller -->|Bearer token| Gateway[ASP.NET Core gateway]
    Gateway -->|Discovery and signing keys| Keycloak
    Gateway -->|mTLS| Upstream[Synthetic records API]
    Gateway -->|Mappings and entitlements| Store[(SQLite)]
    Gateway -->|Audit, corrections and outbox| Store
    Store --> Relay[Outbox relay] --> Logs[Structured logs]
```

Compose runs three services on loopback. The gateway hosts the cache and relay.
The upstream owns the records. A correction creates a local request for review
and never modifies the upstream record.

## Decisions worth inspecting

| Question | Behavior | Evidence |
| --- | --- | --- |
| Can a caller discover a record it cannot read? | Missing scope returns `403`. Missing entitlement and missing records both return `404`. Search filters before pagination. | [Access policy](docs/adr/0005-403-vs-404.md) |
| Can two simultaneous retries create two corrections? | SQLite commits the correction, audit, outbox and replay response together. The key is scoped to client, versioned operation and person for 24 hours. | [Transaction](src/Gateway.Infrastructure/Persistence/Sqlite/SqliteGatewayStore.Corrections.cs) · [Concurrency test](tests/Gateway.IntegrationTests/GatewayBehaviorTests.cs#L731) |
| What if the upstream returns the wrong person? | The gateway rejects mismatched IDs and incomplete records with `502` before caching. | [Contract tests](tests/Gateway.IntegrationTests/GatewayBehaviorTests.cs#L554) |
| What happens during an outage? | Eligible failures can return a marked stale response. A missing record or upstream denial evicts the cached copy. | [Cache policy](src/Gateway.Core/Services/PersonQueryService.cs) · [Outage tests](tests/Gateway.IntegrationTests/GatewayBehaviorTests.cs#L487) |

## Verify the implementation

Use the [.NET 10 SDK](global.json) and a running Docker engine. The integration
suite launches its own Keycloak container and mTLS test server, so the Compose
stack can be stopped.

```bash
dotnet restore --locked-mode
dotnet test ApiShowcase.slnx -c Release --no-restore
dotnet format --verify-no-changes --no-restore
```

[CI](.github/workflows/ci.yml) requires at least 85% line coverage in each gateway
project. A separate job boots a clean Compose stack and exercises the Bash and
PowerShell demos.

## Further reading

- [Local demo](docs/local-demo.md) covers tokens, corrections, certificate checks and inspecting the audit log.
- [API contract](docs/api-contract.md) describes versions, headers, replay semantics and errors.
- [Engineering notes](docs/engineering.md) cover authentication, resilience, persistence, testing and dependency licensing.
- [Decision records](docs/adr/) explain the trade-offs behind the design.

The implemented runtime uses SQLite and one gateway replica. The [Azure roadmap](docs/roadmap.md)
describes planned work for Azure SQL, Container Apps and Entra ID. Multiple replicas
would also need shared caching, coordinated rate limits and outbox claiming.

[Apache 2.0 license](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

# ADR 0002: Fail-closed audit via a transactional outbox

## Context

The system must record every record access, including denied access. Losing an audit row
is a compliance failure; delaying a response is an availability problem. The write path
also needs to store correction requests reliably without writing them upstream.

## Decision

Every successful record access commits the audit row and an outbox row in the same SQLite
transaction before the response is sent. If that transaction fails, the request returns
503 and no record is served.

Denied access attempts to write the same audit/outbox rows. If the write fails, the
denial is still returned (403/404) and a critical structured log is emitted; an audit
failure never converts a denial into a success.

Correction requests commit the correction row, audit row, outbox row, and idempotency
record in one transaction.

The outbox relay runs off the request path. Relay downtime does not fail requests; rows
accumulate and are delivered at-least-once to a structured JSON log sink.

## Consequences

- The audit store is a hard readiness dependency.
- The request path pays one local transaction; the expensive relay work is asynchronous.
- The relay may duplicate after a crash between publish and mark; event IDs support dedupe.
- Production needs retention, archival/WORM storage, and SQL HA outside this demo.

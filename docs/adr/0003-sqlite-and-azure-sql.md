# ADR 0003: SQLite locally, Azure SQL deployed, Dapper behind a store boundary

## Context

The spec requires a local one-command demo and an Azure Container Apps deployment. ACA
has no durable local disk. SQLite on Azure Files/SMB is not defensible: WAL does not work
over SMB and locking is unreliable.

A full ORM would hide the small amount of SQL involved and make the provider boundary
less obvious.

## Decision

- Use SQLite locally (audit, outbox, corrections, idempotency, person mapping,
  entitlements) with WAL, busy timeout, foreign keys, and explicit embedded SQL
  migrations.
- Use Azure SQL when deployed, via the same small store boundary and Dapper/ADO.NET.
- Isolate provider differences (identity, paging, locking, timestamps) in the
  infrastructure layer.
- Keep the demo single-writer/single-replica. Document the scale-out path.
- Correction idempotency is enforced by a unique composite key
  (client + endpoint + person + key) inside a `BEGIN IMMEDIATE` transaction. There is no
  process-local semaphore; the same constraint shape carries to Azure SQL.

## Store shape

SQLite is implemented as one store class behind the small ports rather than one class per
table, split across partial files by port (directory and entitlements, migrations, audit,
corrections, outbox) so each port stays navigable. The cohesion is the transaction boundary: a correction request commits the
correction, audit, outbox, and idempotency rows on one connection, and the read paths share
the same connection setup. Splitting by table would duplicate connection/transaction
handling and make the single-transaction guarantee harder to preserve. The interfaces in
`Gateway.Core.Ports` remain the provider boundary, and the outbox relay depends on
`IOutboxStore` rather than the concrete store; Azure SQL replaces the implementation behind
them.

## Consequences

- Local development and integration tests are fast and require no database container.
- Azure SQL is a distinct migration/provider path, validated by deployment smoke rather
  than local tests.
- SQLite is not used as a horizontally scalable queue or multi-replica store.
- No EF Core, PostgreSQL, or generic repository abstraction.

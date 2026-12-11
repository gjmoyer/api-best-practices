# ADR 0006: Deliberate exclusions

## Context

A showcase project is tempted to add architectural decoration to appear sophisticated.
That is the opposite of the engineering judgment this project is meant to demonstrate.
Each excluded component has a real operational cost.

## Decision

Do not include:

- **CQRS, MediatR, handler pipelines.** The gateway flow is linear and small; a mediator
  would hide the call graph without adding value.
- **EF Core.** The store is a handful of explicit SQL statements and transactions.
  Dapper keeps the SQL visible and the provider boundary honest.
- **PostgreSQL, Redis/Valkey, Dapr, webhooks.** They add infrastructure without
  demonstrating the mapping/audit pattern. HybridCache is in-memory only.
- **A consumer UI.** OpenAPI and optional developer docs are the interface.
- **Real data or a real-system replica.** Synthetic only.

## Consequences

- Fewer moving parts in local Compose (gateway, upstream, Keycloak only).
- The README must state the production scale-out path instead of pretending the demo is
  horizontally scalable.
- Reviewers can see the trade-offs rather than a kitchen sink.

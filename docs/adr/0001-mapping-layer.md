# ADR 0001: Mapping layer, not pass-through

## Context

The upstream agency records system exposes identifiers, codes, date formats, and nested
structures that are unsuitable for consumer applications. A pass-through proxy would move
that instability to every consumer and would leak upstream identifiers.

## Decision

The gateway owns a canonical consumer contract and an explicit anti-corruption layer. It
resolves gateway-issued person IDs to upstream IDs, maps coded values to named enums,
normalizes dates, flattens nested service periods, and exposes `/v1` and `/v2` contracts.

The upstream model is not cleaned up at the source. The awkwardness is intentional.

## Consequences

- Consumers depend on a stable contract; upstream drift is contained in one mapping layer.
- Mapping must be tested against representative fixtures, including drift and partial
  payloads.
- The gateway must own a person-ID mapping table and entitlement metadata; the upstream
  remains the system of record.

# API contract

[Project overview](../README.md) · [Try these endpoints](local-demo.md)

## Versions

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

## Endpoints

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

Search validates `query` (minimum 2 characters), `page` (1–10,000), and `pageSize` (1–50,
default 20). Results are filtered by entitlement before pagination. Upstream IDs are
resolved to consumer IDs in one bulk directory lookup, not one query per match.

All `/v1` and `/v2` responses — person, exposures, search, correction — set
`Cache-Control: no-store` and `Pragma: no-cache`.

## Correction retries

Send a JSON body with a `reason` of 10–2,000 characters after trimming. The
`Idempotency-Key` header must match `^[A-Za-z0-9._:-]{1,128}$`. Use one key per
logical submission. Within 24 hours the same client, versioned operation, person
and key produce these outcomes.

| Request | Response |
| --- | --- |
| First submission | `201` and a relative `Location` for the new correction |
| Retry with the same trimmed reason | Same `201`, ID, body and location with `Idempotency-Replayed: true` |
| Retry with a different trimmed reason | `409` and `idempotency_key_conflict` |

Changing the case of a route literal or adding a trailing slash still selects the same
operation. A different person, major API version or expired key starts a new submission.

## Authorization and disclosure

- **403** — the caller lacks the endpoint's required scope (`records:read` for reads,
  `corrections:write` for corrections). No resource lookup occurs.
- **404** — the caller has the scope but is not entitled to that person. Returning 403
  would confirm that the record exists. Search silently omits non-entitled records.
- Both outcomes are audited best-effort as denied access. See
  [ADR 0005](adr/0005-403-vs-404.md).

## Error contract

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

The response header `X-Correlation-ID` matches the ID in the error body, including when
the upstream contract or audit store fails. Error statuses follow the table below.
On single-person reads, [eligible transient failures](engineering.md#cache-and-resilience)
can instead produce an explicitly marked stale response.

| Situation | Status |
|---|---|
| Validation | 400 |
| Missing/invalid JWT | 401 |
| Missing scope | 403 |
| Non-entitled or absent record | 404 |
| Idempotency conflict (same key, different trimmed reason) | 409 |
| Client rate limit | 429 + `Retry-After` |
| Invalid upstream contract / schema drift | 502 |
| Upstream 5xx without a fallback, or upstream 401/403 | 502 |
| Upstream 429 | 503 + `Retry-After: 1` |
| Timeout, outage or open circuit without a fallback, other upstream 4xx, or audit store failure | 503 |

A duplicate correction request that arrives while the original transaction is still in
progress waits on the SQLite write lock and then replays the committed `201`; SQLite does
not return `409` for an in-progress duplicate. The `409` above is for a different body with
the same idempotency key. See [Persistence](engineering.md#persistence).

Upstream internals, upstream IDs, stack traces, and raw upstream errors never appear in
consumer responses.

# ADR 0004: Keycloak locally, Entra ID deployed

## Context

The local demo must be self-contained and use real OAuth 2.0 client-credentials tokens.
Keycloak's dev-file store works locally without a database. In production, Keycloak
requires a real database; this project deliberately avoids adding one.

The deployed identity target should be Microsoft first-party and appropriate for an Azure
shop.

## Decision

- Local: Keycloak container, dev-file store, realm imported from a template with
  environment-substituted client secrets.
- Deployed: Microsoft Entra ID app registrations with client-credentials callers.
- The gateway validates JWTs using issuer, audience, metadata address, lifetime, and
  discovery signing keys. Claims normalization maps Keycloak `gateway_scopes`/`azp` and
  Entra roles/scp/app IDs into the same internal concepts.
- Entitlements are keyed by the normalized client ID, so the same table shape works for
  both providers.

## Consequences

- IdP selection is configuration, not application code.
- Entra app registration and role assignment remain deployment work.
- Keycloak is never deployed with its dev-file store as if it were production.

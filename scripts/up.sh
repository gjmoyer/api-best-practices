#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

if [[ ! -f .env ]]; then
  umask 077
  cat >.env <<EOF
KEYCLOAK_ADMIN_USERNAME=admin
KEYCLOAK_ADMIN_PASSWORD=$(openssl rand -hex 16)
RECORDS_READER_SECRET=$(openssl rand -hex 24)
RECORDS_READER_LIMITED_SECRET=$(openssl rand -hex 24)
RECORDS_NO_SCOPE_SECRET=$(openssl rand -hex 24)
EOF
  chmod 600 .env
  echo "Created .env with development-only secrets."
fi

./scripts/gen-certs.sh
./scripts/render-realm.sh

docker compose up --build -d

echo "Waiting for gateway readiness..."
ready=0
for _ in $(seq 1 120); do
  if curl -fsS "http://localhost:8090/health/ready" >/dev/null 2>&1; then
    ready=1
    break
  fi
  sleep 2
done

if [[ "$ready" != "1" ]]; then
  echo "Gateway did not become ready. Recent logs:" >&2
  docker compose logs --tail=120 >&2
  exit 1
fi

echo
echo "Gateway:  http://localhost:8090"
echo "OpenAPI:  http://localhost:8090/openapi/v1.json"
echo "Keycloak: http://localhost:8081 (dev-only realm: api-showcase)"
echo
echo "Get a token:   ./scripts/get-token.sh records-reader"
echo "Call the API:  curl -s http://localhost:8090/v1/persons/PER-000001 -H \"Authorization: Bearer \$TOKEN\""

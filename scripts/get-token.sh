#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

CLIENT="${1:-records-reader}"

if [[ ! -f .env ]]; then
  echo ".env is missing. Run scripts/up.sh first." >&2
  exit 1
fi

set -a
# shellcheck disable=SC1091
source .env
set +a

case "$CLIENT" in
  records-reader) SECRET="$RECORDS_READER_SECRET" ;;
  records-reader-limited) SECRET="$RECORDS_READER_LIMITED_SECRET" ;;
  records-writer) SECRET="$RECORDS_WRITER_SECRET" ;;
  records-no-scope) SECRET="$RECORDS_NO_SCOPE_SECRET" ;;
  *)
    echo "Unknown client '$CLIENT'. Use records-reader, records-reader-limited, records-writer, or records-no-scope." >&2
    exit 2
    ;;
esac

curl -fsS -X POST "http://localhost:8081/realms/api-showcase/protocol/openid-connect/token" \
  -H "Content-Type: application/x-www-form-urlencoded" \
  -d "grant_type=client_credentials" \
  -d "client_id=$CLIENT" \
  -d "client_secret=$SECRET" \
  | python3 -c 'import json, sys; print(json.load(sys.stdin)["access_token"])'

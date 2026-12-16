#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

BASE_URL="${GATEWAY_URL:-http://localhost:8090}"

status() {
  curl -s -o /dev/null -w '%{http_code}' "$@"
}

expect() {
  local name="$1"
  local expected="$2"
  local actual="$3"
  if [[ "$actual" != "$expected" ]]; then
    echo "FAIL: $name expected HTTP $expected, got $actual" >&2
    exit 1
  fi
  echo "ok: $name ($actual)"
}

READER="$(./scripts/get-token.sh records-reader)"
WRITER="$(./scripts/get-token.sh records-writer)"
LIMITED="$(./scripts/get-token.sh records-reader-limited)"
NOSCOPE="$(./scripts/get-token.sh records-no-scope)"

expect "readiness" 200 "$(status "$BASE_URL/health/ready")"
expect "openapi v1" 200 "$(status "$BASE_URL/openapi/v1.json")"
expect "openapi v2" 200 "$(status "$BASE_URL/openapi/v2.json")"
expect "scalar docs" 200 "$(status -L "$BASE_URL/scalar")"
expect "authorized read" 200 "$(status "$BASE_URL/v1/persons/PER-000001" -H "Authorization: Bearer $READER")"
expect "wrong scope" 403 "$(status "$BASE_URL/v1/persons/PER-000001" -H "Authorization: Bearer $NOSCOPE")"
expect "non-entitled" 404 "$(status "$BASE_URL/v1/persons/PER-000100" -H "Authorization: Bearer $LIMITED")"
expect "v2 exposures" 200 "$(status "$BASE_URL/v2/persons/PER-000001/exposures" -H "Authorization: Bearer $READER")"

KEY="smoke-$(date +%s)-$RANDOM"
BODY='{"reason":"The exposure location on this record is incorrect."}'

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
CORRECTION_URL="$BASE_URL/v1/persons/PER-000001/correction-requests"

submit_correction() {
  local name="$1" url="$2"
  curl -sS -D "$TMP/$name.headers" -o "$TMP/$name.json" -w '%{http_code}' "$url" \
    -H "Authorization: Bearer $WRITER" -H "Idempotency-Key: $KEY" \
    -H 'Content-Type: application/json' -d "$BODY"
}

expect "correction created" 201 "$(submit_correction created "$CORRECTION_URL")"
expect "read scope cannot write" 403 "$(status -X POST "$BASE_URL/v1/persons/PER-000001/correction-requests" \
  -H "Authorization: Bearer $READER" -H "Idempotency-Key: read-only-smoke-$KEY" \
  -H 'Content-Type: application/json' -d "$BODY")"
expect "correction replay" 201 "$(submit_correction replay "$CORRECTION_URL/")"
grep -Eiq '^Idempotency-Replayed:[[:space:]]*true[[:space:]]*$' "$TMP/replay.headers" || {
  echo "FAIL: missing Idempotency-Replayed header" >&2
  exit 1
}
python3 - "$TMP/created.json" "$TMP/replay.json" <<'PY'
import json
import sys
from pathlib import Path

created, replay = (json.loads(Path(file).read_text()) for file in sys.argv[1:])
if not created.get("requestId") or created["requestId"] != replay.get("requestId"):
    sys.exit("FAIL: correction replay did not return the original request ID")
print("ok: replay returned the original request ID")
PY

CONFLICT="$(status -X POST "$BASE_URL/v1/persons/PER-000001/correction-requests" \
  -H "Authorization: Bearer $WRITER" -H "Idempotency-Key: $KEY" \
  -H 'Content-Type: application/json' -d '{"reason":"A different reason entirely."}')"
expect "idempotency conflict" 409 "$CONFLICT"

echo "Smoke test passed."

#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

if [[ ! -f .env ]]; then
  echo ".env is missing. Run scripts/up.sh or copy .env.example to .env." >&2
  exit 1
fi

set -a
# shellcheck disable=SC1091
source .env
set +a

for name in RECORDS_READER_SECRET RECORDS_READER_LIMITED_SECRET RECORDS_WRITER_SECRET RECORDS_NO_SCOPE_SECRET; do
  if [[ -z "${!name:-}" ]]; then
    echo "$name is empty in .env." >&2
    exit 1
  fi
done

mkdir -p .generated
sed \
  -e "s|\${RECORDS_READER_SECRET}|${RECORDS_READER_SECRET}|g" \
  -e "s|\${RECORDS_READER_LIMITED_SECRET}|${RECORDS_READER_LIMITED_SECRET}|g" \
  -e "s|\${RECORDS_WRITER_SECRET}|${RECORDS_WRITER_SECRET}|g" \
  -e "s|\${RECORDS_NO_SCOPE_SECRET}|${RECORDS_NO_SCOPE_SECRET}|g" \
  deploy/keycloak/realm.template.json > .generated/realm.json

python3 -m json.tool .generated/realm.json >/dev/null
echo "Rendered Keycloak realm to .generated/realm.json"

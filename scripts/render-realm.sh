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

# Only the owner can traverse the directory on the host. Compose mounts
# the individual file so the non-root Keycloak user can read it on Linux.
umask 077
mkdir -p .generated
chmod 700 .generated
python3 - <<'PY'
import os
from pathlib import Path

template = Path("deploy/keycloak/realm.template.json").read_text()
for name in (
    "RECORDS_READER_SECRET",
    "RECORDS_READER_LIMITED_SECRET",
    "RECORDS_WRITER_SECRET",
    "RECORDS_NO_SCOPE_SECRET",
):
    template = template.replace("${" + name + "}", os.environ[name])

Path(".generated/realm.json").write_text(template)
PY

chmod 644 .generated/realm.json
python3 -m json.tool .generated/realm.json >/dev/null
echo "Rendered Keycloak realm to .generated/realm.json"

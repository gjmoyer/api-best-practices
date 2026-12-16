#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CERTS="$ROOT/certs"
FORCE="${1:-}"

if [[ -f "$CERTS/ca.crt" && "$FORCE" != "--force" ]]; then
  echo "Certificates already exist in $CERTS (use --force to regenerate)."
  exit 0
fi

command -v openssl >/dev/null 2>&1 || {
  echo "openssl is required." >&2
  exit 1
}

mkdir -p "$CERTS"
chmod 700 "$CERTS"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

cat >"$TMP/server.ext" <<'EOF'
basicConstraints=CA:FALSE
keyUsage=critical,digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
subjectAltName=DNS:upstream,DNS:localhost,IP:127.0.0.1
EOF

cat >"$TMP/client.ext" <<'EOF'
basicConstraints=CA:FALSE
keyUsage=critical,digitalSignature,keyEncipherment
extendedKeyUsage=clientAuth
subjectAltName=DNS:gateway,DNS:localhost
EOF

openssl req -x509 -newkey rsa:2048 -sha256 -nodes -days 3650 \
  -keyout "$CERTS/ca.key" -out "$CERTS/ca.crt" \
  -subj "/CN=API Showcase Dev CA" \
  -addext "basicConstraints=critical,CA:TRUE" \
  -addext "keyUsage=critical,keyCertSign,cRLSign"

openssl req -new -newkey rsa:2048 -sha256 -nodes \
  -keyout "$CERTS/upstream.key" -out "$TMP/upstream.csr" \
  -subj "/CN=upstream"

openssl x509 -req -in "$TMP/upstream.csr" -CA "$CERTS/ca.crt" -CAkey "$CERTS/ca.key" \
  -CAcreateserial -out "$CERTS/upstream.crt" -days 825 -sha256 -extfile "$TMP/server.ext"

openssl req -new -newkey rsa:2048 -sha256 -nodes \
  -keyout "$CERTS/gateway.key" -out "$TMP/gateway.csr" \
  -subj "/CN=gateway"

openssl x509 -req -in "$TMP/gateway.csr" -CA "$CERTS/ca.crt" -CAkey "$CERTS/ca.key" \
  -CAcreateserial -out "$CERTS/gateway.crt" -days 825 -sha256 -extfile "$TMP/client.ext"

# Development-only permissions: containers run as a non-root user and mount these read-only.
# The CA key is never mounted into a container, so it stays owner-only; only the
# leaf keys that containers actually read get the relaxed mode.
chmod 600 "$CERTS/ca.key"
chmod 644 "$CERTS"/*.crt "$CERTS/gateway.key" "$CERTS/upstream.key"
rm -f "$CERTS/ca.srl" "$CERTS"/*.csr

echo "Generated development certificates in $CERTS"

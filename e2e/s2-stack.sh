#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
sink_host="${S2_SINK_HOST:-172.36.0.1}"
mkdir -p e2e/.s2-certs
cert=e2e/.s2-certs/public.crt
if [ ! -f "$cert" ] || ! openssl x509 -in "$cert" -noout -text 2>/dev/null | grep -q "IP:${sink_host}"; then
  openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=bps2" \
    -addext "subjectAltName=DNS:bps2-minio,DNS:minio,DNS:bps2-webhook,DNS:webhook,IP:127.0.0.1,IP:${sink_host}" \
    -keyout e2e/.s2-certs/private.key -out "$cert" 2>/dev/null
fi
chmod 644 e2e/.s2-certs/private.key

export S2_SINK_HOST="$sink_host"
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-bps2}"
BUILD_ARG=""
docker image inspect "${COMPOSE_PROJECT_NAME}-api" >/dev/null 2>&1 || BUILD_ARG="--build"
DC="docker compose -p $COMPOSE_PROJECT_NAME -f docker-compose.yml -f e2e/compose/docker-compose.e2e-storage.yml -f e2e/compose/docker-compose.e2e-s2.yml"
$DC up -d $BUILD_ARG

echo "waiting for API at https://localhost:7473 ..."
for _ in $(seq 1 90); do
  [ "$(curl -sk -o /dev/null -w '%{http_code}' https://localhost:7473/api/auth/antiforgery)" = 200 ] && break; sleep 1
done

for _ in $(seq 1 30); do
  $DC exec -T -e MC_CONFIG_DIR=/tmp/mc minio sh -c \
    '/opt/bitnami/minio-client/bin/mc --insecure alias set s2 https://127.0.0.1:9000 "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" >/dev/null && /opt/bitnami/minio-client/bin/mc --insecure mb --ignore-existing s2/s2bucket >/dev/null' 2>/dev/null && break
  sleep 1
done

$DC exec -T -u 0 api install -d -m 0700 -o app -g app /app/e2e-storage
cd e2e
E2E_STATE_FILE=.state-s2.json PUBLIC_HOST=localhost E2E_BASE_URL=https://localhost:7473 E2E_API_URL=https://localhost:7473 bun seed.ts
echo "ready: UI https://localhost:7473  Mailpit http://127.0.0.1:8027  Webhook http://127.0.0.1:8028  Sink host ${sink_host}"

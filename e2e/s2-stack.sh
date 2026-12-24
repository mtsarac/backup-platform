#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p e2e/.s2-certs
if [ ! -f e2e/.s2-certs/public.crt ] || ! openssl x509 -in e2e/.s2-certs/public.crt -noout -text 2>/dev/null | grep -q "192.168.122.1"; then
  openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=bps2" \
    -addext "subjectAltName=DNS:bps2-minio,DNS:minio,DNS:bps2-webhook,DNS:webhook,IP:127.0.0.1,IP:192.168.122.1" \
    -keyout e2e/.s2-certs/private.key -out e2e/.s2-certs/public.crt 2>/dev/null
  chmod 644 e2e/.s2-certs/private.key
fi

export PUBLIC_HOST=localhost FRONTEND_PORT=7473 FRONTEND_HTTP_PORT=7474 POSTGRES_PORT=5436 POSTGRES_PASSWORD=postgres
BUILD_ARG=""
docker image inspect bpe2e-api:latest >/dev/null 2>&1 || BUILD_ARG="--build"
DC="docker compose -p bps2 -f docker-compose.yml -f e2e/compose/docker-compose.e2e-s2.yml -f e2e/compose/docker-compose.e2e-storage.yml"
$DC up -d $BUILD_ARG

echo "waiting for bps2 API at https://localhost:7473 ..."
for _ in $(seq 1 90); do
  [ "$(curl -sk -o /dev/null -w '%{http_code}' https://localhost:7473/api/auth/antiforgery)" = 200 ] && break; sleep 1
done

$DC exec -T \
  -e BACKUP_PLATFORM_BOOTSTRAP_LOGIN=admin -e BACKUP_PLATFORM_BOOTSTRAP_PASSWORD='PlatformAdmin123!' \
  -e BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME='Platform Admin' -e BACKUP_PLATFORM_BOOTSTRAP_EMAIL=admin@example.test \
  api dotnet BackupPlatform.Api.dll --bootstrap-user || echo "(bootstrap skipped: admin already exists)"

for _ in $(seq 1 30); do
  $DC exec -T -e MC_CONFIG_DIR=/tmp/mc minio sh -c \
    '/opt/bitnami/minio-client/bin/mc --insecure alias set s2 https://127.0.0.1:9000 "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" >/dev/null && /opt/bitnami/minio-client/bin/mc --insecure mb --ignore-existing s2/s2bucket >/dev/null' 2>/dev/null && break
  sleep 1
done

$DC exec -T -u 0 api install -d -m 0700 -o app -g app /app/e2e-storage
cd e2e
E2E_STATE_FILE=.state-s2.json PUBLIC_HOST=localhost E2E_BASE_URL=https://localhost:7473 E2E_API_URL=https://localhost:7473 bun seed.ts
echo "bps2 ready: UI https://localhost:7473  Mailpit http://127.0.0.1:8027  Webhook http://127.0.0.1:8028"

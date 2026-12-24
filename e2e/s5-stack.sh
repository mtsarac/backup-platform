#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
read -r worktree_id _ < <(printf '%s' "$(pwd -P)" | cksum)
port_base=$((20000 + worktree_id % 10000 * 3))
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-bps5-$worktree_id}"
export FRONTEND_PORT="${FRONTEND_PORT:-$port_base}" FRONTEND_HTTP_PORT="${FRONTEND_HTTP_PORT:-$((port_base + 1))}" POSTGRES_PORT="${POSTGRES_PORT:-$((port_base + 2))}"
export S5_NETWORK_PREFIX="${S5_NETWORK_PREFIX:-10.$((64 + (worktree_id / 256) % 64)).$((worktree_id % 256))}"
export PUBLIC_HOST=localhost POSTGRES_PASSWORD=postgres
export E2E_STATE_FILE=.state-s5.json E2E_BASE_URL="https://localhost:$FRONTEND_PORT" E2E_API_URL="https://localhost:$FRONTEND_PORT"
export E2E_MINIO_CONTAINER="$COMPOSE_PROJECT_NAME-minio" E2E_POSTGRES_CONTAINER="$COMPOSE_PROJECT_NAME-postgres"
DC=(docker compose -f docker-compose.yml -f e2e/compose/docker-compose.e2e-s5.yml -f e2e/compose/docker-compose.e2e-storage.yml)

case "${1:-up}" in
  env)
    printf '%s\n' "PUBLIC_HOST=$PUBLIC_HOST" "E2E_STATE_FILE=$E2E_STATE_FILE" "E2E_BASE_URL=$E2E_BASE_URL" "E2E_API_URL=$E2E_API_URL" "E2E_MINIO_CONTAINER=$E2E_MINIO_CONTAINER" "E2E_POSTGRES_CONTAINER=$E2E_POSTGRES_CONTAINER"
    exit
    ;;
  down) exec "${DC[@]}" down -v ;;
  up) ;;
  *) printf 'Usage: %s [up|env|down]\n' "$0" >&2; exit 2 ;;
esac
mkdir -p e2e/.s5-certs
[ -f e2e/.s5-certs/public.crt ] || {
  openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=minio" -addext "subjectAltName=DNS:minio" \
    -keyout e2e/.s5-certs/private.key -out e2e/.s5-certs/public.crt 2>/dev/null
  chmod 644 e2e/.s5-certs/private.key
}
"${DC[@]}" up -d --build
echo "waiting for API ..."
for _ in $(seq 1 90); do
  if curl -fsk -o /dev/null "$E2E_API_URL/api/auth/antiforgery"; then break; fi
  sleep 2
done
curl -fsk -o /dev/null "$E2E_API_URL/api/auth/antiforgery"
"${DC[@]}" exec -T \
  -e BACKUP_PLATFORM_BOOTSTRAP_LOGIN=admin -e BACKUP_PLATFORM_BOOTSTRAP_PASSWORD='PlatformAdmin123!' \
  -e BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME='Platform Admin' -e BACKUP_PLATFORM_BOOTSTRAP_EMAIL=admin@example.test \
  api dotnet BackupPlatform.Api.dll --bootstrap-user || echo "(bootstrap skipped: admin already exists)"
"${DC[@]}" exec -T -u 0 api install -d -m 0700 -o app -g app /app/e2e-storage
cd e2e
bun seed.ts

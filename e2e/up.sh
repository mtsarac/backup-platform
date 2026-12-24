#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
ENV_FILE="${E2E_ENV_FILE:-.env.e2e}"
[ -f "$ENV_FILE" ] || { cp .env.example "$ENV_FILE"; sed -i 's/^POSTGRES_PORT=.*/POSTGRES_PORT=5433/' "$ENV_FILE"; }
while IFS="=" read -r k v; do [[ "$k" =~ ^[A-Z_]+$ ]] && export "$k=$v"; done < "$ENV_FILE"
export E2E_FEATURE_WINDOWSVSS=true
export Backups__Storage__Central__AllTenants=true
DC="docker compose -p bpe2e --env-file $ENV_FILE -f docker-compose.yml -f e2e/compose/docker-compose.e2e-storage.yml"
$DC up -d --build ${BUILD_FLAGS:-}

host="${PUBLIC_HOST:-192.168.122.1}"
echo "waiting for API at https://$host:${FRONTEND_PORT:-5173} ..."
for _ in $(seq 1 90); do
  [ "$(curl -sk -o /dev/null -w '%{http_code}' "https://$host:${FRONTEND_PORT:-5173}/api/auth/antiforgery")" = 200 ] && break; sleep 2
done

$DC exec -T \
  -e BACKUP_PLATFORM_BOOTSTRAP_LOGIN="${BOOTSTRAP_ADMIN_LOGIN:-admin}" \
  -e BACKUP_PLATFORM_BOOTSTRAP_PASSWORD="${BOOTSTRAP_ADMIN_PASSWORD}" \
  -e BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME="${BOOTSTRAP_ADMIN_NAME:-Platform Admin}" \
  -e BACKUP_PLATFORM_BOOTSTRAP_EMAIL="${BOOTSTRAP_ADMIN_EMAIL:-admin@example.test}" \
  api dotnet BackupPlatform.Api.dll --bootstrap-user || echo "(bootstrap skipped: admin already exists)"

$DC exec -T -u 0 api install -d -m 0700 -o app -g app /app/e2e-storage
cd e2e
bun install --frozen-lockfile 2>/dev/null || bun install
E2E_BASE_URL="https://$host:${FRONTEND_PORT:-5173}" bun seed.ts
echo "Frontend https://$host:${FRONTEND_PORT:-5173}   run: cd e2e && bun run test"

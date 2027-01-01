#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
export PUBLIC_HOST=localhost FRONTEND_PORT=6273 FRONTEND_HTTP_PORT=6274 POSTGRES_PORT=5434 POSTGRES_PASSWORD=postgres
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-bps1}"
DC="docker compose -p $COMPOSE_PROJECT_NAME -f docker-compose.yml -f e2e/compose/docker-compose.e2e-storage.yml -f e2e/compose/docker-compose.e2e-auth.yml"
$DC up -d --build
echo "waiting for API ..."
for _ in $(seq 1 90); do
  [ "$(curl -sk -o /dev/null -w '%{http_code}' https://localhost:6273/api/auth/antiforgery)" = 200 ] && break; sleep 2
done
$DC exec -T postgres psql -U postgres -d backup_platform_dev -q -c 'TRUNCATE login_throttle_entries;'
$DC exec -T -u 0 api install -d -m 0700 -o app -g app /app/e2e-storage
cd e2e
E2E_STATE_FILE=.state-auth.json PUBLIC_HOST=localhost E2E_BASE_URL=https://localhost:6273 E2E_API_URL=https://localhost:6273 bun seed.ts
E2E_API_URL=https://localhost:6273 bun -e "
import { Api } from './api'
const p = await Api.signIn({ login: 'admin', password: 'PlatformAdmin123!' })
await p.call('PUT', '/api/platform/notification-transports/email', { enabled: true, host: 'mailpit', port: 1025, security: 'none', fromAddress: 'platform@e2e.test', fromName: 'E2E Platform' })
await p.dispose()"
echo "ready. Mailpit UI http://127.0.0.1:8026"

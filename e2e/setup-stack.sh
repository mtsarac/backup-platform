#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
export PUBLIC_HOST=localhost FRONTEND_PORT="${FRONTEND_PORT:-6373}" FRONTEND_HTTP_PORT="${FRONTEND_HTTP_PORT:-6374}" POSTGRES_PORT="${POSTGRES_PORT:-5444}" POSTGRES_PASSWORD=postgres
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-bps0}"
export E2E_STATE_FILE=.state-setup.json E2E_BASE_URL="https://localhost:$FRONTEND_PORT" E2E_API_URL="https://localhost:$FRONTEND_PORT"
DC=(docker compose -p "$COMPOSE_PROJECT_NAME" -f docker-compose.yml -f e2e/compose/docker-compose.e2e-storage.yml)

case "${1:-up}" in
  env)
    printf '%s\n' "COMPOSE_PROJECT_NAME=$COMPOSE_PROJECT_NAME" "PUBLIC_HOST=$PUBLIC_HOST" "E2E_STATE_FILE=$E2E_STATE_FILE" "E2E_BASE_URL=$E2E_BASE_URL" "E2E_API_URL=$E2E_API_URL"
    exit
    ;;
  down) exec "${DC[@]}" down -v --rmi local --remove-orphans ;;
  up) ;;
  *) printf 'Usage: %s [up|env|down]\n' "$0" >&2; exit 2 ;;
esac
"${DC[@]}" up -d --build
echo "waiting for API ..."
for _ in $(seq 1 90); do
  if curl -fsk -o /dev/null "$E2E_API_URL/api/auth/antiforgery"; then break; fi
  sleep 2
done
curl -fsk -o /dev/null "$E2E_API_URL/api/auth/antiforgery"
echo "fresh stack ready (setup pending): UI $E2E_BASE_URL"

#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
browser="${1:?browser (firefox or webkit) required}"
network="${2:?stack docker network required}"
frontend="${3:?frontend service name on that network required}"
shift 3
port="${PW_REMOTE_PORT:-19333}"
name="bp1161-${browser}-server"
docker run -d --rm --name "$name" --network "$network" --shm-size=1g \
  -p "127.0.0.1:${port}:9333" -v "$PWD:/work" \
  mcr.microsoft.com/playwright:v1.65.1-noble \
  /work/e2e/node_modules/.bin/playwright run-server --port 9333 --host 0.0.0.0 >/dev/null
trap 'docker rm -f "$name" >/dev/null 2>&1 || true' EXIT
ready=0
for _ in $(seq 1 60); do
  if [ "$(curl -s "http://127.0.0.1:${port}/" || true)" = "Running" ]; then
    ready=1
    break
  fi
  if [ "$(docker inspect -f '{{.State.Running}}' "$name" 2>/dev/null || true)" != "true" ]; then
    printf 'remote Playwright server %s stopped early\n' "$name" >&2
    docker logs "$name" 2>&1 | tail -20 >&2 || true
    exit 1
  fi
  sleep 0.5
done
if [ "$ready" -ne 1 ]; then
  printf 'remote Playwright server %s did not become ready\n' "$name" >&2
  exit 1
fi
export PW_TEST_CONNECT_WS_ENDPOINT="ws://127.0.0.1:${port}/"
state_file="${E2E_STATE_FILE:-.state.json}"
if [ -z "${E2E_API_URL:-}" ]; then
  state_path="$state_file"
  case "$state_path" in /*) ;; *) state_path="e2e/$state_path" ;; esac
  api_url="$(node -p "JSON.parse(require('fs').readFileSync(process.argv[1],'utf8')).apiUrl" "$state_path")"
  export E2E_API_URL="$api_url"
fi
(cd e2e && E2E_BASE_URL="https://${frontend}:443" bunx playwright test --project="$browser" "$@")

#!/usr/bin/env bash
set -uo pipefail
cd "$(dirname "$0")/.."
browsers=("$@")
if [[ ${#browsers[@]} -eq 0 ]]; then
  browsers=(chromium firefox webkit)
fi
for b in "${browsers[@]}"; do
  if [[ "$b" != chromium && "$b" != firefox && "$b" != webkit ]]; then
    printf 'unknown browser: %s (expected chromium, firefox or webkit)\n' "$b" >&2
    exit 2
  fi
done
cd e2e
bun install --frozen-lockfile
for b in "${browsers[@]}"; do
  if [[ "$b" != chromium ]]; then
    bunx playwright install "$b"
  fi
done
cd ..
failed=0
printf '\n=== starting S1 stack ===\n'
bash e2e/auth-stack.sh || failed=1
if [[ $failed -eq 0 ]]; then
  (cd e2e && E2E_MAILPIT_URL=http://127.0.0.1:8026 PUBLIC_HOST=localhost E2E_STATE_FILE=.state-auth.json E2E_BASE_URL=https://localhost:6273 E2E_API_URL=https://localhost:6273 bun -e "import { Api } from './api'; const p = await Api.signIn({ login: 'admin', password: 'PlatformAdmin123!' }); await p.call('PUT', '/api/platform/notification-transports/email', { enabled: true, host: 'bps1-mailpit', port: 1025, security: 'none', fromAddress: 'platform@e2e.test', fromName: 'E2E Platform' }); await p.dispose()") || true
  for b in "${browsers[@]}"; do
    printf '\n=== S1 on %s ===\n' "$b"
    if ! (cd e2e && env E2E_MAILPIT_URL=http://127.0.0.1:8026 PUBLIC_HOST=localhost E2E_STATE_FILE=.state-auth.json E2E_BASE_URL=https://localhost:6273 E2E_API_URL=https://localhost:6273 bunx playwright test --project="$b" tests/s1); then
      printf 'FAILED: S1 on %s\n' "$b"
      failed=1
    fi
  done
fi
docker compose -p bps1 -f docker-compose.yml -f e2e/compose/docker-compose.e2e-auth.yml down || true
printf '\n=== starting S2 stack ===\n'
printf '%s\n' 'POSTGRES_PASSWORD=postgres' 'POSTGRES_PORT=5443' 'PUBLIC_HOST=localhost' 'FRONTEND_PORT=7173' 'FRONTEND_HTTP_PORT=7174' 'BOOTSTRAP_ADMIN_PASSWORD=PlatformAdmin123!' > .env.e2e
bash e2e/up.sh || true
(cd e2e && PUBLIC_HOST=localhost E2E_BASE_URL=https://localhost:7173 E2E_API_URL=https://localhost:7173 bun seed.ts) || failed=1
for b in "${browsers[@]}"; do
  printf '\n=== S2 on %s ===\n' "$b"
  if ! (cd e2e && env PUBLIC_HOST=localhost E2E_STATE_FILE=.state.json E2E_BASE_URL=https://localhost:7173 E2E_API_URL=https://localhost:7173 bunx playwright test --project="$b" tests/s2/pages.spec.ts tests/s2/platform.spec.ts tests/s2/settings.spec.ts tests/s2/storage.spec.ts); then
    printf 'FAILED: S2 on %s\n' "$b"
    failed=1
  fi
done
docker compose -p bpe2e --env-file .env.e2e down || true
printf '\n=== starting S2-sinks stack ===\n'
sudo -n ip address add 192.168.122.1/32 dev lo 2>/dev/null || true
bash e2e/s2-stack.sh || failed=1
for b in "${browsers[@]}"; do
  printf '\n=== S2-sinks on %s ===\n' "$b"
  if ! (cd e2e && env PUBLIC_HOST=localhost E2E_STATE_FILE=.state-s2.json E2E_BASE_URL=https://localhost:7473 E2E_API_URL=https://localhost:7473 bunx playwright test --project="$b" tests/s2/s2-sinks.spec.ts); then
    printf 'FAILED: S2-sinks on %s\n' "$b"
    failed=1
  fi
done
docker compose -p bps2 -f docker-compose.yml -f e2e/compose/docker-compose.e2e-s2.yml down || true
printf '\n=== starting S5 stack ===\n'
bash e2e/s5-stack.sh || failed=1
for b in "${browsers[@]}"; do
  printf '\n=== S5 on %s ===\n' "$b"
  if ! (cd e2e && env PUBLIC_HOST=localhost E2E_STATE_FILE=.state-s5.json E2E_BASE_URL=https://localhost:7273 E2E_API_URL=https://localhost:7273 bunx playwright test --project="$b" tests/s5 tests/s5-real); then
    printf 'FAILED: S5 on %s\n' "$b"
    failed=1
  fi
done
docker compose -p bps5 -f docker-compose.yml -f e2e/compose/docker-compose.e2e-s5.yml down || true
if [[ $failed -ne 0 ]]; then
  printf '\nrun-browsers: failures reported above\n' >&2
  exit 1
fi
printf '\nrun-browsers: all requested browsers passed\n'

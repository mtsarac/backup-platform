#!/usr/bin/env bash
set -u
here=$(cd "$(dirname "$0")" && pwd)
guard="$here/check-no-images.sh"
failures=0

run() { printf '%s\n' "$@" | "$guard" >/tmp/check-no-images.out 2>&1; }

expect_pass() {
  if run "${@:2}"; then echo "ok   $1"; else echo "FAIL $1"; cat /tmp/check-no-images.out; failures=$((failures + 1)); fi
}

expect_fail() {
  if run "${@:2}"; then echo "FAIL $1 (accepted)"; failures=$((failures + 1)); else echo "ok   $1"; fi
}

expect_pass "no files" ""
expect_pass "source files" "backup-frontend/src/app.tsx" "README.md"
expect_pass "frontend public image" "backup-frontend/public/logo.png"
expect_pass "docs assets image" "docs/assets/diagram.webp"
expect_fail "png at root" "shot.png"
expect_fail "jpg in e2e" "e2e/screens/a.jpg"
expect_fail "jpeg in src" "backup-frontend/src/a.jpeg"
expect_fail "gif in docs" "docs/e2e/a.gif"
expect_fail "webp in backend" "backup-backend/a.webp"
expect_fail "uppercase extension" "e2e/A.PNG"
expect_fail "lookalike folder" "backup-frontend/public-old/a.png"
expect_fail "nested assets folder" "e2e/docs/assets/a.png"
expect_fail "one bad among good" "backup-frontend/public/logo.png" "e2e/a.png"
expect_fail "path with spaces" "e2e/my shot.png"

run "e2e/a.png"
grep -q "e2e/a.png" /tmp/check-no-images.out && echo "ok   message names the file" || { echo "FAIL message names the file"; failures=$((failures + 1)); }
grep -q "backup-frontend/public" /tmp/check-no-images.out && echo "ok   message names allowed folders" || { echo "FAIL message names allowed folders"; failures=$((failures + 1)); }

[ "$failures" -eq 0 ]

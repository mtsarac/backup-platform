#!/usr/bin/env bash
set -euo pipefail
script="$(cd "$(dirname "$0")" && pwd)/generate-changelog.py"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
git init -q
git config user.email test@example.com
git config user.name Test
commit() { echo "$1" >> log.txt; git add log.txt; git commit -qm "$1"; }
commit 'chore: initialize'
git tag v1.0.0
commit 'feat(api): add endpoint'
commit 'fix(ui): repair button'
commit 'perf(core): faster query'
commit 'refactor(core): tidy module'
commit 'chore: skip me'
commit 'docs: skip me too'
commit 'plain subject without type'
commit 'security: hide token'
git checkout -qb feature
commit 'feat: branch feature'
git checkout -q -
git merge -q --no-ff feature -m 'Merge branch feature'

h='###'
expected="## [1.1.0] - 2026-01-02

${h} Added
- api: add endpoint
- branch feature

${h} Changed
- core: faster query
- core: tidy module

${h} Fixed
- ui: repair button

${h} Security
- hide token"
actual=$(python3 "$script" --from v1.0.0 --to HEAD --version 1.1.0 --date 2026-01-02)
if [ "$actual" != "$expected" ]; then
  printf 'unexpected changelog:\n%s\n' "$actual" >&2
  printf 'expected:\n%s\n' "$expected" >&2
  exit 1
fi

git tag v1.1.0
previous=$(git describe --tags --abbrev=0 v1.1.0^)
if [ "$previous" != v1.0.0 ]; then
  echo "release workflow resolved previous tag $previous instead of v1.0.0" >&2
  exit 1
fi
workflow=$(python3 "$script" --from "$previous" --to v1.1.0 --version 1.1.0 --date 2026-01-02)
if [ "$workflow" != "$expected" ]; then
  echo 'release workflow output differs from the reviewed local section' >&2
  exit 1
fi

printf '# Changelog\n\n## [Unreleased]\n\n### Fixed\n- stale entry\n\n## [1.0.0] - 2025-12-01\n\n### Added\n- first release\n' > CHANGELOG.md
python3 "$script" --from v1.0.0 --to HEAD --write CHANGELOG.md --date 2026-01-02 >/dev/null
grep -Fqx '## [Unreleased]' CHANGELOG.md
grep -Fqx -- '- api: add endpoint' CHANGELOG.md
grep -Fqx -- '- first release' CHANGELOG.md
if grep -Fqx -- '- stale entry' CHANGELOG.md; then
  echo 'stale Unreleased entry was not replaced' >&2
  exit 1
fi
if grep -Fq '2026-01-02' CHANGELOG.md; then
  echo 'Unreleased section must not carry a date' >&2
  exit 1
fi

echo 'generate changelog passed'

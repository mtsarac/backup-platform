#!/usr/bin/env bash
set -euo pipefail
script="$(cd "$(dirname "$0")" && pwd)/generate-changelog.py"
repo="$(cd "$(dirname "$0")/../.." && pwd)"
real_notes="$(sed -n '/^## \[Unreleased\]/,/^## \[0/p' "$repo/CHANGELOG.md" | sed '$d')"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
git init -q --bare remote.git
git init -q
git config user.email test@example.com
git config user.name Test
git remote add origin "$work/remote.git"
commit() { echo "$1" >> log.txt; git add log.txt; git commit -qm "$1"; }
plan() {
  python3 "$script" --to HEAD --bump "$1" ${2:+--next-version "$2"} >out.txt 2>err.txt || return 1
  sed -n 's/^version: //p' err.txt
}
expect() {
  local bump="$1" expected="$2" exact="${3:-}" actual
  actual=$(plan "$bump" "$exact")
  if [ "$actual" != "$expected" ]; then
    printf 'bump %s gave %s, expected %s\n' "$bump" "$actual" "$expected" >&2
    exit 1
  fi
}
refuse() {
  local label="$1"
  shift
  if plan "$@" >/dev/null 2>&1; then
    echo "accepted $label" >&2
    exit 1
  fi
}
section_count() { grep -c "^## \[$1\]" CHANGELOG.md || true; }

commit 'chore: initialize'
git tag v0.4.1
git push -q origin HEAD:main --tags
commit 'feat(api): add endpoint'
expect auto 0.5.0
git tag v0.5.0
commit 'fix(ui): repair button'
expect auto 0.5.1
git tag v0.5.1
commit 'perf(core): faster query'
expect auto 0.5.2
git tag v0.5.2
commit 'fix: one'
commit 'feat: two'
expect auto 0.6.0
git tag v0.6.0
commit 'feat!: drop old'
expect auto 0.7.0
git tag v0.7.0
commit $'chore: tidy\n\nBREAKING CHANGE: config moves'
expect auto 0.8.0
git tag v0.8.0
commit 'chore: nothing'
commit 'docs: nothing'
commit 'chore(deps): bump lodash from 1 to 2'
commit 'Bump react from 18 to 19'
refuse 'maintenance-only release' auto
commit 'fix: something'
expect auto 0.8.1
git tag v0.8.1
commit 'feat: duplicate'
commit 'feat: duplicate'
expect auto 0.9.0
git tag v0.9.0
commit 'feat(core)!: scoped bang'
expect auto 0.10.0
git tag v0.10.0
commit 'fix!: breaking dependency'
expect auto 0.11.0
git tag v0.11.0
commit 'fix: base for overrides'
expect patch 0.11.1
expect minor 0.12.0
expect exact 0.12.5 0.12.5
refuse 'exact equal to the last tag' exact 0.11.0
refuse 'exact lower than the last tag' exact 0.10.0
refuse 'exact 1.0.0' exact 1.0.0
refuse 'exact with a prerelease suffix' exact 0.12.5-rc.1
refuse 'exact with a leading zero' exact 0.12.05
git tag v0.12.6
refuse 'exact equal to a local tag' exact 0.12.6
git tag -d v0.12.6 >/dev/null
git push -q origin HEAD:main --tags
git tag v0.12.7 "$(git rev-list --max-parents=0 HEAD)"
git push -q origin --tags
git tag -d v0.12.7 >/dev/null
refuse 'exact equal to a remote tag off main' exact 0.12.7

for tag in $(git tag --list); do git tag -d "$tag" >/dev/null; done
git tag v0.2.0
git tag v0.10.0
git tag v0.12.0-rc.1
git tag v0.013.0
numeric=$(plan minor)
if [ "$numeric" != 0.11.0 ]; then
  echo "numeric tag ordering gave $numeric, expected 0.11.0" >&2
  exit 1
fi
if [ "$(git cat-file -t v0.2.0)" != commit ]; then
  echo 'lightweight baseline is not a commit tag' >&2
  exit 1
fi

cd "$work"
git init -q fresh
cd fresh
git config user.email test@example.com
git config user.name Test
echo one > file.txt
git add file.txt
git commit -qm 'feat: first'
first=$(python3 "$script" --to HEAD --bump auto 2>err.txt)
if [ "$(sed -n 's/^version: //p' err.txt)" != 0.1.0 ]; then
  echo 'the first release is not 0.1.0' >&2
  exit 1
fi
if ! grep -Fq '## [0.1.0] - ' <<<"$first"; then
  echo 'the first release section is missing' >&2
  exit 1
fi

cd "$work"
git init -q cl
cd cl
git config user.email test@example.com
git config user.name Test
commit 'chore: initialize'
git tag v0.4.1
commit 'chore: bump tools'
commit 'chore(deps): bump lodash'
commit 'docs: explain'
commit 'feat(api): add endpoint'
commit 'fix(ui): repair button'
commit 'perf(core): faster query'
commit 'security: hide token'
commit 'chore!: remove old tool'
commit "feat: keep $(printf '\u2014') dash"
printf '# Changelog\n\n%s\n\n## [0.4.0] - 2025-12-01\n\n### Added\n- old release\n' "$real_notes" > CHANGELOG.md
dry=$(python3 "$script" --from v0.4.1 --to HEAD --version 0.5.0 --date 2026-01-02)
while IFS= read -r line; do
  case "$line" in
    '- '*) grep -Fqx -- "$line" <<<"$dry" || { echo "dry run is missing a curated entry: $line" >&2; exit 1; } ;;
  esac
done <<<"$real_notes"
first=$(grep -m1 -A1 '^### Changed$' <<<"$dry" | tail -n1)
if [ "$first" != '- storage: central storage is declared only by platform storage areas, and the central root, reserve and mount environment settings are removed' ]; then
  echo "curated entries do not lead their section: $first" >&2
  exit 1
fi
python3 "$script" --from v0.4.1 --to HEAD --version 0.5.0 --write CHANGELOG.md --date 2026-01-02 >/dev/null
section=$(python3 "$script" --extract 0.5.0 --file CHANGELOG.md)
if [ "$dry" != "$section" ]; then
  echo 'the dry run differs from what was written' >&2
  exit 1
fi
for line in '- api: add endpoint' '- keep - dash' '- core: faster query' '- **breaking:** remove old tool' '- Maintenance: 3 updates' '- ui: repair button' '- hide token'; do
  grep -Fqx -- "$line" <<<"$section" || { echo "missing changelog line: $line" >&2; exit 1; }
done
if grep -Fq -- '- bump tools' <<<"$section" || grep -Fq -- '- bump lodash' <<<"$section"; then
  echo 'maintenance commits got their own lines' >&2
  exit 1
fi
order=$(grep '^### ' <<<"$section" | paste -sd, -)
if [ "$order" != '### Added,### Changed,### Fixed,### Security' ]; then
  echo "unexpected group order: $order" >&2
  exit 1
fi
if ! grep -Fqx '## [Unreleased]' CHANGELOG.md; then
  echo 'the empty Unreleased heading was not restored' >&2
  exit 1
fi
while IFS= read -r line; do
  case "$line" in
    '- '*) grep -Fqx -- "$line" CHANGELOG.md || { echo "curated entry lost: $line" >&2; exit 1; } ;;
  esac
done <<<"$real_notes"
if grep -q "$(printf '\u2014')" CHANGELOG.md; then
  echo 'em dash written to the changelog' >&2
  exit 1
fi
second=$(python3 "$script" --from v0.4.1 --to HEAD --version 0.5.0 --write CHANGELOG.md --date 2026-01-03)
if [ "$second" != unchanged ] || [ "$(section_count 0.5.0)" != 1 ]; then
  echo 'rerun duplicated or rewrote the section' >&2
  exit 1
fi
sed -i 's/^- api: add endpoint$/- api: changed by hand/' CHANGELOG.md
third=$(python3 "$script" --from v0.4.1 --to HEAD --version 0.5.0 --write CHANGELOG.md --date 2026-01-03)
if [ "$third" != written ] || [ "$(section_count 0.5.0)" != 1 ]; then
  echo 'changed untagged section was not replaced in place' >&2
  exit 1
fi
if grep -Fqx -- '- api: changed by hand' CHANGELOG.md; then
  echo 'stale untagged content survived the replacement' >&2
  exit 1
fi
git tag v0.5.0
if python3 "$script" --from v0.4.1 --to HEAD --version 0.5.0 --write CHANGELOG.md >/dev/null 2>&1; then
  echo 'wrote a section for an already tagged version' >&2
  exit 1
fi

cd "$work"
git init -q noise
cd noise
git config user.email test@example.com
git config user.name Test
commit 'chore: initialize'
git tag v0.4.1
commit 'feat(frontend): migrate shares list to the shared data table'
commit 'fix(api): reject a blank share name'
commit 'fix(i18n): add the storage area audit label to the catalog'
commit 'fix(ci): run the guarded integration gate with two test threads (#864)'
commit 'ci: wait on a route both the pinned release and the current API serve (#864)'
commit 'test(e2e): record the paired claim runs in the quiet window'
commit 'feat(e2e): add the claim path load scenario'
commit 'fix(frontend): restore the cn import after the rebase'
commit 'fix(frontend): address the table review round'
commit 'chore(deps): bump lodash from 1 to 2'
commit 'fix(access): keep the abort cleanup inside the allowlisted stores (#854)'
commit 'fix(frontend): add the abort cleanup audit text to the catalog (#854)'
commit 'fix: regenerate the API contract and allow-list the upload grant store'
commit 'fix(audit): label the storage area audit action'
commit 'feat(storage): add the storage area record, catalog and platform create/list API (#916)'
notes=$(python3 "$script" --to HEAD --bump auto)
for line in '- frontend: migrate shares list to the shared data table' '- api: reject a blank share name' '- access: keep the abort cleanup inside the allowlisted stores (#854)' '- storage: add the storage area record, catalog and platform create/list API (#916)' '- Maintenance: 10 updates'; do
  grep -Fqx -- "$line" <<<"$notes" || { echo "missing planned line: $line" >&2; exit 1; }
done
for noisy in 'audit label to the catalog' 'guarded integration gate' 'pinned release and the current API' 'paired claim runs' 'claim path load scenario' 'cn import after the rebase' 'table review round' 'bump lodash' 'abort cleanup audit text' 'regenerate the API contract' 'label the storage area audit action'; do
  if grep -Fq -- "$noisy" <<<"$notes"; then
    echo "noisy subject kept: $noisy" >&2
    exit 1
  fi
done

echo 'generate changelog passed'

#!/usr/bin/env bash
set -euo pipefail
cut="$(cd "$(dirname "$0")" && pwd)/cut-release.py"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cat > "$work/gh" <<'STUB'
#!/usr/bin/env python3
import json
import os
import pathlib
import sys
args = sys.argv[1:]
state = pathlib.Path(os.environ['GH_STATE'])
with open(os.environ['GH_LOG'], 'a', encoding='utf-8') as log:
    log.write(' '.join(args) + '\n')
def env(name, default=''):
    return os.environ.get(name, default)
def flag(name):
    return args[args.index(name) + 1] if name in args else None
joined = ' '.join(args)
if args[0] == 'api':
    if '/nightly.yml/runs' in joined:
        print(env('FAKE_NIGHTLY_RUNS_AFTER' if (state / 'nightly-dispatched').exists() else 'FAKE_NIGHTLY_RUNS', '{"workflow_runs": []}'))
    elif '/release.yml/runs' in joined:
        print(env('FAKE_RELEASE_RUNS_AFTER' if (state / 'release-dispatched').exists() else 'FAKE_RELEASE_RUNS', '{"workflow_runs": []}'))
    elif 'actions/workflows/release.yml' in joined:
        print(env('FAKE_RELEASE_WORKFLOW', 'active'))
    elif 'actions/workflows/nightly.yml' in joined:
        print(env('FAKE_NIGHTLY_WORKFLOW', 'active'))
    else:
        print('{}')
    sys.exit(0)
if args[:2] == ['release', 'view']:
    mode = env('FAKE_RELEASE_VIEW', 'missing')
    if mode == 'missing':
        sys.exit(1)
    if 'isDraft,isPrerelease,assets' in joined:
        assets = [{'name': name} for name in env('FAKE_ASSETS').split(',') if name]
        print(json.dumps({'isDraft': False, 'isPrerelease': False, 'assets': assets}))
    else:
        print(json.dumps({'isDraft': mode == 'draft'}))
    sys.exit(0)
if args[:2] == ['release', 'download']:
    folder = pathlib.Path(flag('--dir'))
    folder.mkdir(parents=True, exist_ok=True)
    (folder / flag('--pattern')).write_text(env('FAKE_SUMS'), encoding='utf-8')
    sys.exit(0)
if args[:2] == ['workflow', 'run']:
    if args[2] == 'nightly.yml':
        (state / 'nightly-dispatched').touch()
    elif args[2] == 'release.yml':
        (state / 'release-dispatched').touch()
    if env('FAKE_DISPATCH_FAIL') == args[2]:
        sys.exit(1)
    sys.exit(0)
if args[:2] == ['run', 'view']:
    mapping = json.loads(env('FAKE_RUN_STATE', '{}'))
    status, conclusion = mapping.get(args[2], 'completed:success').split(':')
    print(json.dumps({'status': status, 'conclusion': conclusion}))
    sys.exit(0)
sys.exit(2)
STUB
chmod +x "$work/gh"

scenario() {
  rm -rf "$work/case"
  mkdir -p "$work/case/bin" "$work/case/state"
  cp "$work/gh" "$work/case/bin/gh"
  cd "$work/case"
  git init -q --bare remote.git
  git init -q repo
  cd repo
  git config user.email test@example.com
  git config user.name Test
  echo base > file.txt
  git add file.txt
  git commit -qm 'chore: initialize'
  git branch -M main
  git tag v0.4.1
  git remote add origin "$work/case/remote.git"
  git push -q -u origin main --tags
  printf '# Changelog\n\n## [Unreleased]\n\n## [0.4.0] - 2025-12-01\n\n### Added\n- old release\n' > CHANGELOG.md
  git add CHANGELOG.md
  git commit -qm 'docs: changelog'
  echo next >> file.txt
  git commit -qam 'feat: next'
  git push -q origin main
  export PATH="$work/case/bin:$PATH"
  export GH_LOG="$work/case/log" GH_STATE="$work/case/state" GITHUB_REPOSITORY=owner/repo
}
expect_ok() { "$@" >out 2>err || { cat err; echo "expected success: $*" >&2; exit 1; }; }
expect_fail() { if "$@" >out 2>err; then cat out; echo "expected failure: $*" >&2; exit 1; fi; }
assert_no_tag() { if grep -Fqx "$1" <<<"$(git tag --list)"; then echo "unexpected tag $1" >&2; exit 1; fi; }

scenario plan
info=$(python3 "$cut" plan --sha "$(git rev-parse HEAD)" --bump auto --require-main-head)
grep -Fq 'previous-tag: v0.4.1' <<<"$info"
grep -Fq 'version: 0.5.0' <<<"$info"
grep -Fq '## [0.5.0]' <<<"$info"
before=$(git rev-parse HEAD)
tags_before=$(git tag --list | wc -l)
python3 "$cut" plan --sha "$(git rev-parse HEAD)" --bump auto --require-main-head >/dev/null
[ "$(git rev-parse HEAD)" = "$before" ] || { echo 'plan changed HEAD' >&2; exit 1; }
[ "$(git tag --list | wc -l)" = "$tags_before" ] || { echo 'plan created a tag' >&2; exit 1; }
if [ -f "$GH_LOG" ] && grep -Fq 'workflow run' "$GH_LOG"; then echo 'plan dispatched a workflow' >&2; exit 1; fi
expect_fail python3 "$cut" plan --sha "$(git rev-parse HEAD~1)" --bump auto --require-main-head
expect_fail python3 "$cut" guard --ref refs/heads/other --actor owner --owner owner
expect_fail python3 "$cut" guard --ref refs/heads/main --actor someone --owner owner
expect_ok python3 "$cut" guard --ref refs/heads/main --actor owner --owner owner

scenario write
export GITHUB_OUTPUT="$work/case/output"
expect_ok python3 "$cut" write --sha "$(git rev-parse HEAD)" --bump auto
grep -Fq 'merged-sha=' "$GITHUB_OUTPUT"
grep -Fqx 'changed=true' "$GITHUB_OUTPUT"
grep -Fqx 'CHANGELOG.md' <(git diff --name-only HEAD~1 HEAD)
grep -Fq '## [0.5.0]' CHANGELOG.md
[ "$(git log -1 --format='%an <%ae>')" = 'mtsarac <mtsarac03@gmail.com>' ] || { echo 'wrong commit author' >&2; exit 1; }
[ "$(git --git-dir "$work/case/remote.git" log -1 --format=%s main)" = 'chore(release): v0.5.0' ] || { echo 'main was not fast-forwarded' >&2; exit 1; }
unset GITHUB_OUTPUT
expect_fail python3 "$cut" write --sha "$(git rev-parse HEAD~1)" --bump auto

scenario preflight
expect_ok python3 "$cut" preflight
expect_fail env FAKE_RELEASE_WORKFLOW=disabled_manually python3 "$cut" preflight
grep -Fq 'gh workflow enable release.yml' err
expect_fail env FAKE_NIGHTLY_WORKFLOW=disabled_manually python3 "$cut" preflight
grep -Fq 'gh workflow enable nightly.yml' err
git tag v0.5.0
printf '\n## [0.5.0] - 2026-01-02\n\n### Added\n- next\n' >> CHANGELOG.md
git add CHANGELOG.md
git commit -qm 'docs: section'
expect_fail env FAKE_RELEASE_VIEW=missing python3 "$cut" preflight
grep -Fq 'gh workflow run release.yml --ref v0.5.0 -f publish=true' err
expect_fail env FAKE_RELEASE_VIEW=draft python3 "$cut" preflight
expect_ok env FAKE_RELEASE_VIEW=published python3 "$cut" preflight

scenario nightly-reuse
expect_ok env FAKE_NIGHTLY_RUNS='{"workflow_runs":[{"id":1,"status":"completed","conclusion":"success","event":"schedule","html_url":"u"}]}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --timeout-minutes 1 --poll-seconds 0
if grep -Fq 'workflow run nightly.yml' "$GH_LOG"; then echo 'dispatched despite a successful Nightly' >&2; exit 1; fi

scenario nightly-green
expect_ok env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[{"id":11,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u11"}]}' FAKE_RUN_STATE='{"11":"completed:success"}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --timeout-minutes 1 --poll-seconds 0
grep -Fq 'workflow run nightly.yml' "$GH_LOG"

scenario nightly-missing
expect_fail env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[]}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --timeout-minutes 0 --poll-seconds 0
grep -Fq 'no matching run appeared' err

scenario nightly-overlap
expect_fail env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[{"id":11,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u11"},{"id":12,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u12"}]}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --timeout-minutes 1 --poll-seconds 0

scenario nightly-failed
expect_fail env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[{"id":11,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u11"}]}' FAKE_RUN_STATE='{"11":"completed:failure"}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --timeout-minutes 1 --poll-seconds 0
assert_no_tag v0.5.0

scenario nightly-timeout
expect_fail env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[{"id":11,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u11"}]}' FAKE_RUN_STATE='{"11":"in_progress:"}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --timeout-minutes 0 --poll-seconds 0
assert_no_tag v0.5.0

publish_env() {
  export FAKE_RELEASE_RUNS_AFTER='{"workflow_runs":[{"id":21,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","head_branch":"v0.5.0","html_url":"u21"}]}' FAKE_RUN_STATE='{"21":"completed:success"}' FAKE_RELEASE_VIEW=published FAKE_ASSETS='backup-a.zip,SHA256SUMS.txt' FAKE_SUMS='abc backup-a.zip'
}

scenario publish-success
publish_env
expect_ok python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fqx v0.5.0 <<<"$(git tag --list)"
[ -n "$(git --git-dir "$work/case/remote.git" tag --list v0.5.0)" ] || { echo 'tag was not pushed' >&2; exit 1; }
grep -Fq 'workflow run release.yml --repo owner/repo --ref v0.5.0 -f publish=true -f agent_version= -f published_version_floor=' "$GH_LOG"

scenario publish-existing-tag
git tag v0.5.0
expect_fail python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0

scenario publish-remote-tag
git tag v0.5.0
git push -q origin v0.5.0
git tag -d v0.5.0 >/dev/null
expect_fail python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0

scenario publish-lost-dispatch
expect_fail env FAKE_RELEASE_RUNS_AFTER='{"workflow_runs":[]}' python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 0 --poll-seconds 0
grep -Fq 'tag v0.5.0 is kept; resume with: gh workflow run release.yml --ref v0.5.0 -f publish=true' out
grep -Fqx v0.5.0 <<<"$(git tag --list)"

scenario publish-release-failure
expect_fail env FAKE_RELEASE_RUNS_AFTER='{"workflow_runs":[{"id":21,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","head_branch":"v0.5.0","html_url":"u21"}]}' FAKE_RUN_STATE='{"21":"completed:failure"}' python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fq 'resume with: gh workflow run release.yml --ref v0.5.0' out
grep -Fqx v0.5.0 <<<"$(git tag --list)"

scenario publish-bad-assets
expect_fail env FAKE_RELEASE_RUNS_AFTER='{"workflow_runs":[{"id":21,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","head_branch":"v0.5.0","html_url":"u21"}]}' FAKE_RUN_STATE='{"21":"completed:success"}' FAKE_RELEASE_VIEW=published FAKE_ASSETS='backup-a.zip,SHA256SUMS.txt' FAKE_SUMS='abc other.zip' python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fq 'SHA256SUMS.txt does not cover' err

echo 'cut release passed'

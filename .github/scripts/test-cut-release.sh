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
if args[:2] == ['pr', 'list']:
    if flag('--state') == 'merged':
        print(env('FAKE_MERGED_PRS', '[]'))
    else:
        print(env('FAKE_OPEN_PRS', '[]'))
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
  unset FAKE_MERGED_PRS FAKE_OPEN_PRS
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
merged_pr() {
  jq -cn --arg sha "$1" --arg tested "$2" --arg author "${3:-owner}" --arg branch "${4:-release/v0.5.0}" --argjson fork "${5:-false}" \
    '[{number: 7, url: "https://example.test/pull/7", headRefName: $branch, isCrossRepository: $fork, author: {login: $author}, mergeCommit: {oid: $sha}, body: ("Release v0.5.0\n\nTested commit: " + $tested)}]'
}
merge_release() {
  git checkout -q main
  git merge -q --no-ff "$1" -m 'Merge pull request #7 from mtsarac/release/v0.5.0'
  git push -q origin main
}

scenario plan
info=$(python3 "$cut" plan --sha "$(git rev-parse HEAD)" --bump auto --require-main-head)
grep -Fq 'previous-tag: v0.4.1' <<<"$info"
grep -Fq 'version: 0.5.0' <<<"$info"
grep -Fq '## [0.5.0]' <<<"$info"
grep -Fq 'gh workflow run release.yml --ref main -f publish=false' <<<"$info"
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

scenario write-branch
export GITHUB_OUTPUT="$work/case/output" GITHUB_STEP_SUMMARY="$work/case/summary"
tested=$(git rev-parse HEAD)
main_before=$(git --git-dir "$work/case/remote.git" rev-parse main)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
grep -Fq 'version=0.5.0' "$GITHUB_OUTPUT"
grep -Fq 'branch=release/v0.5.0' "$GITHUB_OUTPUT"
grep -Fq "tested-sha=$tested" "$GITHUB_OUTPUT"
[ "$(git --git-dir "$work/case/remote.git" rev-parse main)" = "$main_before" ] || { echo 'write moved main' >&2; exit 1; }
[ "$(git --git-dir "$work/case/remote.git" rev-parse release/v0.5.0)" = "$(git rev-parse HEAD)" ] || { echo 'release branch was not pushed' >&2; exit 1; }
[ "$(git log -1 --format='%an <%ae>')" = 'mtsarac <mtsarac03@gmail.com>' ] || { echo 'wrong commit author' >&2; exit 1; }
grep -Fq 'compare/main...release/v0.5.0?quick_pull=1&title=chore%28release%29%3A%20v0.5.0' out
grep -Fq "Tested%20commit%3A%20$tested" out
grep -Fq 'Open the release pull request for release/v0.5.0' "$GITHUB_STEP_SUMMARY"
if grep -Fq 'pr create' "$GH_LOG"; then echo 'write created a pull request' >&2; exit 1; fi
unset GITHUB_OUTPUT GITHUB_STEP_SUMMARY

scenario write-second-start
export GITHUB_OUTPUT="$work/case/output"
expect_ok python3 "$cut" write --sha "$(git rev-parse HEAD)" --bump auto
branch_before=$(git --git-dir "$work/case/remote.git" rev-parse release/v0.5.0)
expect_ok python3 "$cut" write --sha "$(git rev-parse HEAD~1)" --bump auto
[ "$(git --git-dir "$work/case/remote.git" rev-parse release/v0.5.0)" = "$branch_before" ] || { echo 'the second start moved the branch' >&2; exit 1; }
grep -Fq 'Open the release pull request for release/v0.5.0' out
unset GITHUB_OUTPUT

scenario write-branch-different
export GITHUB_OUTPUT="$work/case/output"
expect_ok python3 "$cut" write --sha "$(git rev-parse HEAD)" --bump auto
git checkout -q main
echo other >> file.txt
git commit -qam 'fix: other'
git push -q origin main
open_pr='[{"number": 7, "url": "https://example.test/pull/7", "isCrossRepository": false, "headRefName": "release/v0.5.0", "author": {"login": "owner"}}]'
expect_fail env FAKE_OPEN_PRS="$open_pr" python3 "$cut" write --sha "$(git rev-parse HEAD)" --bump auto
grep -Fq 'is open' err
expect_fail python3 "$cut" write --sha "$(git rev-parse HEAD)" --bump auto
grep -Fq 'delete it with: git push origin --delete release/v0.5.0' err
unset GITHUB_OUTPUT

scenario write-already-merged
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_ok python3 "$cut" write --sha "$merged" --bump auto
grep -Fq 'run Finish release' out
unset GITHUB_OUTPUT

scenario write-merged-not-changelog-only
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
git checkout -q main
git merge -q --no-ff "$changelog" -m 'Merge pull request #7 from mtsarac/release/v0.5.0'
echo extra > extra.txt
git add extra.txt
git commit -qm 'fix: extra'
merged=$(git rev-parse HEAD)
git push -q origin main
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_fail python3 "$cut" write --sha "$merged" --bump auto
grep -Fq 'sort it out by hand' err
unset GITHUB_OUTPUT

scenario resume
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=true' "$GITHUB_OUTPUT"
grep -Fq 'version=0.5.0' "$GITHUB_OUTPUT"
grep -Fq "sha=$merged" "$GITHUB_OUTPUT"
[ -z "$(git tag --list v0.5.0)" ] || { echo 'resume created a tag' >&2; exit 1; }
[ -z "$(git --git-dir "$work/case/remote.git" tag --list v0.5.0)" ] || { echo 'resume pushed a tag' >&2; exit 1; }

scenario resume-after-main-moved
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
echo later >> file.txt
git commit -qam 'fix: later'
git push -q origin main
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=true' "$GITHUB_OUTPUT"
grep -Fq 'version=0.5.0' "$GITHUB_OUTPUT"
unset GITHUB_OUTPUT

scenario resume-squash
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
git checkout -q main
git merge -q --squash "$changelog" >/dev/null
git commit -qm 'chore(release): v0.5.0 (#7)'
merged=$(git rev-parse HEAD)
git push -q origin main
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=true' "$GITHUB_OUTPUT"
unset GITHUB_OUTPUT

scenario resume-rebase
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
git checkout -q main
git cherry-pick "$changelog" >/dev/null
merged=$(git rev-parse HEAD)
git push -q origin main
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=true' "$GITHUB_OUTPUT"
unset GITHUB_OUTPUT

scenario resume-extra-commit
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
git checkout -q -B release/v0.5.0 "$changelog"
echo extra > extra.txt
git add extra.txt
git commit -qm 'docs: extra'
git push -q origin release/v0.5.0
git checkout -q main
git merge -q --no-ff release/v0.5.0 -m 'Merge pull request #7 from mtsarac/release/v0.5.0'
merged=$(git rev-parse HEAD)
git push -q origin main
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_fail python3 "$cut" resume --sha "$merged"
grep -Fq 'not only CHANGELOG.md' err
unset GITHUB_OUTPUT

scenario resume-tag-elsewhere
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
git tag -a v0.5.0 -m tag "$tested"
git push -q origin v0.5.0
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_fail python3 "$cut" resume --sha "$merged"
grep -Fq 'already exists at' err
unset GITHUB_OUTPUT

scenario resume-fork
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested" owner release/v0.5.0 true)
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=false' "$GITHUB_OUTPUT"
unset GITHUB_OUTPUT

scenario resume-other-author
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested" someone)
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=false' "$GITHUB_OUTPUT"
unset GITHUB_OUTPUT

scenario resume-none
export GITHUB_OUTPUT="$work/case/output"
expect_ok python3 "$cut" resume --sha "$(git rev-parse HEAD)"
grep -Fq 'resumed=false' "$GITHUB_OUTPUT"
if grep -Fq 'workflow run' "$GH_LOG"; then echo 'resume dispatched a workflow' >&2; exit 1; fi
unset GITHUB_OUTPUT

scenario resume-crlf-body
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
FAKE_MERGED_PRS=$(jq -cn --arg sha "$merged" --arg tested "$tested" '[{number: 7, url: "https://example.test/pull/7", headRefName: "release/v0.5.0", isCrossRepository: false, author: {login: "owner"}, mergeCommit: {oid: $sha}, body: ("Release v0.5.0\r\n\r\nTested commit: " + $tested + "\r\n")}]')
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=true' "$GITHUB_OUTPUT"
unset GITHUB_OUTPUT

scenario resume-tagged
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
git tag -a v0.5.0 -m tag "$merged"
git push -q origin v0.5.0
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=false' "$GITHUB_OUTPUT"
grep -Fq 'already tagged' out
unset GITHUB_OUTPUT

scenario resume-newer-merged
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
echo newer >> file.txt
git commit -qam 'fix: newer'
newer=$(git rev-parse HEAD)
git push -q origin main
FAKE_MERGED_PRS=$(jq -cn --arg sha "$merged" --arg tested "$tested" --arg newer "$newer" '[{number: 8, url: "https://example.test/pull/8", headRefName: "release/v0.5.0-2", isCrossRepository: false, author: {login: "owner"}, mergeCommit: {oid: $newer}, body: ("Release v0.5.0\n\nTested commit: " + $tested)}, {number: 7, url: "https://example.test/pull/7", headRefName: "release/v0.5.0", isCrossRepository: false, author: {login: "owner"}, mergeCommit: {oid: $sha}, body: ("Release v0.5.0\n\nTested commit: " + $tested)}]')
export FAKE_MERGED_PRS
expect_ok python3 "$cut" resume --sha "$merged"
grep -Fq 'resumed=false' "$GITHUB_OUTPUT"
grep -Fq 'a newer release' out
unset GITHUB_OUTPUT

scenario write-dirty-branch
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
git checkout -q -B release/v0.5.0
echo extra > extra.txt
git add extra.txt
git commit -qm 'docs: extra'
git push -q origin release/v0.5.0
git checkout -q main
expect_fail python3 "$cut" write --sha "$tested" --bump auto
grep -Fq 'changes CHANGELOG.md, extra.txt, not only CHANGELOG.md' err
unset GITHUB_OUTPUT

scenario write-content-different
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
git checkout -q -B release/v0.5.0
sed -i 's/^- next$/- changed/' CHANGELOG.md
git commit -qam 'docs: change'
git push -q --force origin release/v0.5.0
git checkout -q main
expect_fail python3 "$cut" write --sha "$tested" --bump auto
grep -Fq 'carries a different changelog' err
unset GITHUB_OUTPUT

scenario write-recut-after-merged
export GITHUB_OUTPUT="$work/case/output"
tested=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$tested" --bump auto
changelog=$(git rev-parse HEAD)
merge_release "$changelog"
merged=$(git rev-parse HEAD)
FAKE_MERGED_PRS=$(merged_pr "$merged" "$tested")
export FAKE_MERGED_PRS
echo newer >> file.txt
git commit -qam 'fix: newer'
git push -q origin main
newer=$(git rev-parse HEAD)
expect_ok python3 "$cut" write --sha "$newer" --bump auto
grep -Fq 'release/v0.5.0-2' out
[ -n "$(git --git-dir "$work/case/remote.git" rev-parse release/v0.5.0-2)" ] || { echo 'the new branch was not pushed' >&2; exit 1; }
unset GITHUB_OUTPUT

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
expect_ok env FAKE_NIGHTLY_RUNS='{"workflow_runs":[{"id":1,"status":"completed","conclusion":"success","event":"schedule","html_url":"u"}]}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
if grep -Fq 'workflow run nightly.yml' "$GH_LOG"; then echo 'dispatched despite a successful Nightly' >&2; exit 1; fi

scenario nightly-green
expect_ok env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[{"id":11,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u11"}]}' FAKE_RUN_STATE='{"11":"completed:success"}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fq 'workflow run nightly.yml --repo owner/repo --ref release-nightly/v0.5.0' "$GH_LOG"
if git --git-dir "$work/case/remote.git" show-ref --verify --quiet refs/heads/release-nightly/v0.5.0; then echo 'the helper branch was not deleted' >&2; exit 1; fi

scenario nightly-missing
expect_fail env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[]}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 0 --poll-seconds 0
grep -Fq 'no matching run appeared' err

scenario nightly-wait-active
expect_ok env FAKE_NIGHTLY_RUNS='{"workflow_runs":[{"id":31,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u31"}]}' FAKE_RUN_STATE='{"31":"completed:success"}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
if grep -Fq 'workflow run nightly.yml' "$GH_LOG"; then echo 'dispatched beside a running Nightly' >&2; exit 1; fi

scenario nightly-wait-failed
expect_fail env FAKE_NIGHTLY_RUNS='{"workflow_runs":[{"id":31,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u31"}]}' FAKE_RUN_STATE='{"31":"completed:failure"}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0

scenario nightly-failed
expect_fail env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[{"id":11,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u11"}]}' FAKE_RUN_STATE='{"11":"completed:failure"}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
assert_no_tag v0.5.0
if git --git-dir "$work/case/remote.git" show-ref --verify --quiet refs/heads/release-nightly/v0.5.0; then echo 'the helper branch was not deleted' >&2; exit 1; fi

scenario nightly-timeout
expect_fail env FAKE_NIGHTLY_RUNS_AFTER='{"workflow_runs":[{"id":11,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","html_url":"u11"}]}' FAKE_RUN_STATE='{"11":"in_progress:"}' python3 "$cut" nightly --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 0 --poll-seconds 0
assert_no_tag v0.5.0
if git --git-dir "$work/case/remote.git" show-ref --verify --quiet refs/heads/release-nightly/v0.5.0; then echo 'the helper branch was not deleted' >&2; exit 1; fi

publish_env() {
  local scripts assets sums
  scripts=$(dirname "$cut")
  assets=$(python3 -c 'import sys; sys.path.insert(0, sys.argv[1]); import release_assets; print(",".join(sorted(release_assets.required_names("0.5.0"))))' "$scripts")
  sums=$(python3 -c 'import sys; sys.path.insert(0, sys.argv[1]); import release_assets; print("\n".join("abc " + name for name in sorted(release_assets.required_names("0.5.0") - {"SHA256SUMS.txt"})))' "$scripts")
  export FAKE_RELEASE_RUNS_AFTER='{"workflow_runs":[{"id":21,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","head_branch":"v0.5.0","html_url":"u21"}]}' FAKE_RUN_STATE='{"21":"completed:success"}' FAKE_RELEASE_VIEW=published FAKE_ASSETS="$assets" FAKE_SUMS="$sums"
}

scenario publish-success
publish_env
expect_ok python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fqx v0.5.0 <<<"$(git tag --list)"
[ -n "$(git --git-dir "$work/case/remote.git" tag --list v0.5.0)" ] || { echo 'tag was not pushed' >&2; exit 1; }
grep -Fq 'workflow run release.yml --repo owner/repo --ref v0.5.0 -f publish=true -f agent_version= -f published_version_floor=' "$GH_LOG"

scenario publish-existing-tag
git tag v0.5.0 HEAD~1
expect_fail python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fq 'already exists locally at another commit' err

scenario publish-remote-tag
publish_env
git tag -a v0.5.0 -m tag
git push -q origin v0.5.0
tag_before=$(git --git-dir "$work/case/remote.git" rev-parse v0.5.0)
git tag -d v0.5.0 >/dev/null
expect_ok python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
[ "$(git --git-dir "$work/case/remote.git" rev-parse v0.5.0)" = "$tag_before" ] || { echo 'the tag was recreated' >&2; exit 1; }

scenario publish-second-start
publish_env
git tag v0.5.0
git push -q origin v0.5.0
tag_before=$(git --git-dir "$work/case/remote.git" rev-parse v0.5.0)
expect_ok env FAKE_RELEASE_RUNS='{"workflow_runs":[{"id":20,"status":"completed","conclusion":"success","event":"workflow_dispatch","head_branch":"v0.5.0","html_url":"u20"}]}' FAKE_RUN_STATE='{"20":"completed:success"}' python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
[ "$(git --git-dir "$work/case/remote.git" rev-parse v0.5.0)" = "$tag_before" ] || { echo 'the tag was recreated' >&2; exit 1; }
if grep -Fq 'workflow run release.yml' "$GH_LOG"; then echo 'dispatched a second Release' >&2; exit 1; fi

scenario publish-lost-dispatch
expect_fail env FAKE_RELEASE_RUNS_AFTER='{"workflow_runs":[]}' python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 0 --poll-seconds 0
grep -Fq 'tag v0.5.0 is kept; resume with: gh workflow run release.yml --ref v0.5.0 -f publish=true' out
grep -Fqx v0.5.0 <<<"$(git tag --list)"

scenario publish-release-failure
expect_fail env FAKE_RELEASE_RUNS_AFTER='{"workflow_runs":[{"id":21,"status":"in_progress","conclusion":null,"event":"workflow_dispatch","head_branch":"v0.5.0","html_url":"u21"}]}' FAKE_RUN_STATE='{"21":"completed:failure"}' python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fq 'resume with: gh workflow run release.yml --ref v0.5.0' out
grep -Fqx v0.5.0 <<<"$(git tag --list)"

scenario publish-bad-assets
publish_env
expect_fail env FAKE_SUMS='abc other.zip' python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fq 'SHA256SUMS.txt does not cover' err

scenario publish-missing-asset
publish_env
expect_fail env FAKE_ASSETS="${FAKE_ASSETS/,backup-agent-update-linux-arm64-0.5.0.tar.gz/}" python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fq 'is missing required assets' err
grep -Fq 'backup-agent-update-linux-arm64-0.5.0.tar.gz' err

scenario publish-wrong-asset-version
publish_env
expect_fail env FAKE_ASSETS="${FAKE_ASSETS/backup-agent-update-linux-arm64-0.5.0.tar.gz/backup-agent-update-linux-arm64-0.4.9.tar.gz}" FAKE_SUMS="${FAKE_SUMS/backup-agent-update-linux-arm64-0.5.0.tar.gz/backup-agent-update-linux-arm64-0.4.9.tar.gz}" python3 "$cut" publish --sha "$(git rev-parse HEAD)" --version 0.5.0 --timeout-minutes 1 --poll-seconds 0
grep -Fq 'is missing required assets' err
grep -Fq 'backup-agent-update-linux-arm64-0.5.0.tar.gz' err

echo 'cut release passed'

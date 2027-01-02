#!/usr/bin/env bash
set -euo pipefail
script="$(cd "$(dirname "$0")" && pwd)/publish-release.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/bin" "$work/files"
printf a > "$work/files/one.tar.gz"
printf b > "$work/files/two.zip"
printf '## notes\n' > "$work/notes.md"
sleep() { :; }
export -f sleep
cat > "$work/bin/gh" <<'STUB'
#!/usr/bin/env python3
import os
import pathlib
import sys
args = sys.argv[1:]
with open(os.environ['GH_LOG'], 'a', encoding='utf-8') as log:
    log.write(' '.join(args) + '\n')
if args[:2] == ['release', 'view']:
    mode = os.environ.get('FAKE_RELEASE', 'missing')
    if mode == 'missing':
        print('release not found', file=sys.stderr)
        sys.exit(1)
    if mode == 'error':
        print('HTTP 500: server error', file=sys.stderr)
        sys.exit(1)
    print('true' if mode == 'draft' else 'false' if mode == 'published' else mode)
    sys.exit(0)
if args[:2] == ['release', 'upload']:
    state = pathlib.Path(os.environ['GH_STATE'])
    count = int(state.read_text()) if state.exists() else 0
    state.write_text(str(count + 1))
    sys.exit(0 if count >= int(os.environ.get('FAKE_UPLOAD_FAILS', '0')) else 1)
sys.exit(0)
STUB
chmod +x "$work/bin/gh"
export PATH="$work/bin:$PATH" GITHUB_REPOSITORY=owner/repo GH_LOG="$work/log" GH_STATE="$work/state"
run_case() { rm -f "$GH_LOG" "$GH_STATE"; }

run_case
FAKE_UPLOAD_FAILS=2 bash "$script" v0.5.0 false "$work/files" "$work/notes.md"
grep -Fq 'release create v0.5.0 --repo owner/repo --draft --verify-tag --title v0.5.0 --notes-file' "$GH_LOG"
grep -Fq 'release edit v0.5.0 --repo owner/repo --draft=false' "$GH_LOG"
[ "$(grep -c 'release upload v0.5.0' "$GH_LOG")" = 4 ] || { echo 'expected one retry before success' >&2; exit 1; }

run_case
FAKE_RELEASE=draft bash "$script" v0.5.0 true "$work/files" "$work/notes.md"
grep -Fq 'release delete v0.5.0 --repo owner/repo --yes' "$GH_LOG"
grep -Fq -- '--prerelease' "$GH_LOG"
grep -Fq 'release edit v0.5.0 --repo owner/repo --draft=false' "$GH_LOG"

run_case
if FAKE_RELEASE=published bash "$script" v0.5.0 false "$work/files" "$work/notes.md" 2>"$work/err"; then
  echo 'accepted a published release' >&2
  exit 1
fi
grep -Fq 'already published and was not touched' "$work/err"
[ "$(wc -l < "$GH_LOG")" = 1 ] || { echo 'touched a published release' >&2; exit 1; }

run_case
if FAKE_RELEASE=True bash "$script" v0.5.0 false "$work/files" "$work/notes.md" 2>/dev/null; then
  echo 'accepted an unexpected draft state' >&2
  exit 1
fi
if grep -Fq 'release delete' "$GH_LOG"; then echo 'deleted without isDraft true' >&2; exit 1; fi

run_case
if FAKE_UPLOAD_FAILS=9 bash "$script" v0.5.0 false "$work/files" "$work/notes.md" 2>/dev/null; then
  echo 'accepted a failed upload' >&2
  exit 1
fi
[ "$(grep -c 'release upload v0.5.0' "$GH_LOG")" = 3 ] || { echo 'expected three upload attempts' >&2; exit 1; }
if grep -Fq 'release edit' "$GH_LOG"; then echo 'published a partial release' >&2; exit 1; fi

run_case
if FAKE_RELEASE=error bash "$script" v0.5.0 false "$work/files" "$work/notes.md" 2>/dev/null; then
  echo 'accepted a release lookup error' >&2
  exit 1
fi
if grep -Fq 'release create' "$GH_LOG"; then echo 'created a release after a lookup error' >&2; exit 1; fi
echo 'publish release passed'

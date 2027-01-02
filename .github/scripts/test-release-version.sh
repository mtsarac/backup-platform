#!/usr/bin/env bash
set -euo pipefail
script="$(dirname "$0")/resolve-release-version.sh"
resolve_version() {
  EVENT_NAME=workflow_dispatch REF_TYPE="$1" REF_NAME="$2" RUN_NUMBER=123 AGENT_VERSION="${4:-}" PUBLISHED_VERSION_FLOOR="${5:-}" PUBLISH="$3" GITHUB_OUTPUT="$output" GITHUB_STEP_SUMMARY=/dev/null bash "$script" >/dev/null 2>&1
}
output=$(mktemp)
trap 'rm -f "$output"' EXIT
resolve_version tag v0.3.0 true
grep -Fxq 'version=0.3.0' "$output"
grep -Fxq 'tag=v0.3.0' "$output"
grep -Fxq 'publish=true' "$output"
grep -Fxq 'components=["agent-win-x64","agent-linux-x64","agent-linux-arm64","agent-update-linux-x64","agent-update-linux-arm64","agent-update-win-x64","backend-linux-x64","frontend"]' "$output"
: > "$output"
resolve_version tag v0.3.0 false
grep -Fxq 'publish=false' "$output"
grep -Fxq 'components=["agent-win-x64","agent-linux-x64","agent-linux-arm64","agent-update-linux-x64","agent-update-linux-arm64","agent-update-win-x64","backend-linux-x64","frontend"]' "$output"
for ref in v1.0.0 0.3.0 v0.03.0 v0.3.0-rc.1; do
  if resolve_version tag "$ref" true; then echo "accepted invalid tag $ref" >&2; exit 1; fi
done
if resolve_version branch main true; then echo 'accepted publication from a branch' >&2; exit 1; fi
if resolve_version tag v0.3.0 true 0.3.0 0.0.0; then echo 'accepted mixed release and agent inputs' >&2; exit 1; fi
: > "$output"
resolve_version branch main false
grep -Fxq 'publish=false' "$output"
grep -Fxq 'tag=' "$output"
grep -Fxq 'components=["agent-win-x64","agent-linux-x64","agent-linux-arm64","agent-update-linux-x64","agent-update-linux-arm64","agent-update-win-x64","backend-linux-x64","frontend"]' "$output"
: > "$output"
resolve_version branch main false 0.3.0 0.0.0
grep -Fxq 'manual_agent=true' "$output"
grep -Fxq 'publish=false' "$output"
grep -Fxq 'components=["agent-update-linux-x64","agent-update-linux-arm64","agent-update-win-x64"]' "$output"
echo 'release version resolution passed'

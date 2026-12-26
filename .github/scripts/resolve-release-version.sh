#!/usr/bin/env bash
set -euo pipefail
if [[ "$PUBLISH" == true ]]; then
  if [[ "$EVENT_NAME" != workflow_dispatch || "$REF_TYPE" != tag || ! "$REF_NAME" =~ ^v0\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ || -n "$AGENT_VERSION" || -n "$PUBLISHED_VERSION_FLOOR" ]]; then
    echo '::error::Publishing requires a plain v0.minor.patch tag and no agent package inputs.' >&2
    exit 1
  fi
  version="${REF_NAME#v}"
  tag="$REF_NAME"
  publish=true
  prerelease=false
  components='["agent-win-x64","agent-linux-x64","agent-linux-arm64","agent-update-linux-x64","agent-update-linux-arm64","agent-update-win-x64","backend-linux-x64","frontend"]'
elif [[ -n "$AGENT_VERSION" || -n "$PUBLISHED_VERSION_FLOOR" ]]; then
  if [[ "$EVENT_NAME" != workflow_dispatch || "$REF_TYPE" != branch || "$REF_NAME" != main ]]; then
    echo '::error::Manual agent packages must be built from main.' >&2
    exit 1
  fi
  version="$(bash .github/scripts/validate-manual-agent-version.sh "$AGENT_VERSION" "$PUBLISHED_VERSION_FLOOR")"
  tag=""
  publish=false
  prerelease=true
  manual_agent=true
  components='["agent-update-linux-x64","agent-update-linux-arm64","agent-update-win-x64"]'
else
  version="0.0.0-dryrun.${RUN_NUMBER}"
  tag=""
  publish=false
  prerelease=true
fi
manual_agent="${manual_agent:-false}"
components="${components:-[\"agent-win-x64\",\"agent-linux-x64\",\"agent-linux-arm64\",\"backend-linux-x64\",\"frontend\"]}"
{
  echo "version=$version"
  echo "tag=$tag"
  echo "publish=$publish"
  echo "prerelease=$prerelease"
  echo "manual_agent=$manual_agent"
  echo "components=$components"
} >> "$GITHUB_OUTPUT"
echo "Version: $version" >> "$GITHUB_STEP_SUMMARY"

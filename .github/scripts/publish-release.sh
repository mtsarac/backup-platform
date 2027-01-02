#!/usr/bin/env bash
set -euo pipefail
tag="$1"
prerelease="$2"
files="$3"
notes="$4"
repo="${GITHUB_REPOSITORY}"
max_attempts=3
retry_seconds=10

if ! draft="$(gh release view "$tag" --repo "$repo" --json isDraft --jq .isDraft 2>&1)"; then
  if [[ "$draft" != 'release not found' ]]; then
    echo "$draft" >&2
    exit 1
  fi
  draft=""
fi
if [[ "$draft" == false ]]; then
  echo "Release $tag is already published; leaving it alone."
  exit 0
fi
if [[ "$draft" == true ]]; then
  gh release delete "$tag" --repo "$repo" --yes
fi
args=(--repo "$repo" --draft --verify-tag --title "$tag" --notes-file "$notes")
if [[ "$prerelease" == true ]]; then args+=(--prerelease); fi
gh release create "$tag" "${args[@]}"
for file in "$files"/*; do
  for ((attempt = 1; attempt <= max_attempts; attempt++)); do
    if gh release upload "$tag" "$file" --repo "$repo" --clobber; then break; fi
    if ((attempt == max_attempts)); then
      echo "upload of $file failed after $max_attempts attempts" >&2
      exit 1
    fi
    sleep $((attempt * retry_seconds))
  done
done
gh release edit "$tag" --repo "$repo" --draft=false

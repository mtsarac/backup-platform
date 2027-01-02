#!/usr/bin/env bash
set -euo pipefail
tag="$1"
prerelease="$2"
files_dir="$3"
notes="$4"
repo="${GITHUB_REPOSITORY}"
max_attempts=3
retry_seconds=10
lookup_error="$(mktemp)"
trap 'rm -f "$lookup_error"' EXIT

if is_draft="$(gh release view "$tag" --repo "$repo" --json isDraft --jq .isDraft 2>"$lookup_error")"; then
  if [[ "$is_draft" == true ]]; then
    gh release delete "$tag" --repo "$repo" --yes
  elif [[ "$is_draft" == false ]]; then
    echo "Release $tag is already published and was not touched." >&2
    exit 1
  else
    echo "Release $tag returned unexpected isDraft value '$is_draft'; refusing to continue." >&2
    exit 1
  fi
elif [[ "$(cat "$lookup_error")" != 'release not found' ]]; then
  cat "$lookup_error" >&2
  exit 1
fi
args=(--repo "$repo" --draft --verify-tag --title "$tag" --notes-file "$notes")
if [[ "$prerelease" == true ]]; then args+=(--prerelease); fi
gh release create "$tag" "${args[@]}"
for file in "$files_dir"/*; do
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

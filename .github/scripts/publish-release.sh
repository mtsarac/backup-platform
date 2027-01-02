#!/usr/bin/env bash
set -euo pipefail
tag="$1"
prerelease="$2"
files="$3"
notes="$4"
repo="${GITHUB_REPOSITORY}"

draft="$(gh release view "$tag" --repo "$repo" --json isDraft --jq .isDraft 2>/dev/null || true)"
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
  for attempt in 1 2 3; do
    if gh release upload "$tag" "$file" --repo "$repo" --clobber; then break; fi
    if [[ "$attempt" == 3 ]]; then
      echo "upload of $file failed after 3 attempts" >&2
      exit 1
    fi
    sleep $((attempt * 10))
  done
done
gh release edit "$tag" --repo "$repo" --draft=false

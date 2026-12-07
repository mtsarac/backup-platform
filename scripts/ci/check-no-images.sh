#!/usr/bin/env bash
set -eu
bad=()
shopt -s nocasematch
while IFS= read -r file; do
  [ -n "$file" ] || continue
  case "$file" in
    backup-frontend/public/* | docs/assets/*) continue ;;
    *.png | *.jpg | *.jpeg | *.gif | *.webp) bad+=("$file") ;;
  esac
done
if [ "${#bad[@]}" -gt 0 ]; then
  echo "Image files must not be committed outside backup-frontend/public and docs/assets:" >&2
  printf '  %s\n' "${bad[@]}" >&2
  echo "Keep screenshots and other evidence out of git (store them locally, for example under /tmp)." >&2
  exit 1
fi

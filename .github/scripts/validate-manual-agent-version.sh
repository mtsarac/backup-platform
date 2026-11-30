#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 2 ]; then
  echo "usage: $0 <version> <published-version-floor>" >&2
  exit 2
fi
version=$1
floor=$2
pattern='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'
if ! [[ $version =~ $pattern && $floor =~ $pattern ]]; then
  echo 'version and floor must be plain major.minor.patch versions' >&2
  exit 2
fi
if [[ $version == "$floor" ]] || [[ $(printf '%s\n%s\n' "$version" "$floor" | sort -V | tail -1) != "$version" ]]; then
  echo 'version must be greater than the published version floor' >&2
  exit 2
fi
printf '%s\n' "$version"

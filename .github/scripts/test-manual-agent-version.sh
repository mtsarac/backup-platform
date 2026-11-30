#!/usr/bin/env bash
set -euo pipefail
script="$(dirname "$0")/validate-manual-agent-version.sh"
for pair in '1.0.5 1.0.4' '1.10.0 1.9.99' '2.0.0 1.99.99' '0.0.1 0.0.0'; do
  read -r version floor <<< "$pair"
  [[ $(bash "$script" "$version" "$floor") == "$version" ]]
done
for pair in '1.0.4 1.0.4' '1.0.3 1.0.4' '1.9.99 1.10.0' '01.0.5 1.0.4' '1.0 1.0.0' '1.0.5-rc.1 1.0.4' '1.0.5+meta 1.0.4' '1.0.5 01.0.4'; do
  read -r version floor <<< "$pair"
  if bash "$script" "$version" "$floor" >/dev/null 2>&1; then
    echo "accepted invalid version $version with floor $floor" >&2
    exit 1
  fi
done
echo 'manual package version validation passed'

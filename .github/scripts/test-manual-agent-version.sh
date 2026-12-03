#!/usr/bin/env bash
set -euo pipefail
script="$(dirname "$0")/validate-manual-agent-version.sh"
for pair in '0.3.1 0.3.0' '0.10.0 0.9.99' '0.0.1 0.0.0' '0.3.0 0.0.0'; do
  read -r version floor <<< "$pair"
  [[ $(bash "$script" "$version" "$floor") == "$version" ]]
done
for pair in '0.3.0 0.3.0' '0.2.9 0.3.0' '0.9.99 0.10.0' '00.3.1 0.3.0' '0.3 0.0.0' '0.3.1-rc.1 0.3.0' '0.3.1+meta 0.3.0' '0.3.1 00.3.0' '1.0.11 1.0.10' '1.1.0 0.3.0' '0.3.1 1.0.10'; do
  read -r version floor <<< "$pair"
  if bash "$script" "$version" "$floor" >/dev/null 2>&1; then
    echo "accepted invalid version $version with floor $floor" >&2
    exit 1
  fi
done
echo 'manual package version validation passed'

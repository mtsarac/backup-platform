#!/usr/bin/env bash
set +x
set -euo pipefail
# shellcheck source=scripts/lib/common.sh
source "$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../lib" && pwd)/common.sh"
BP_MSSQL_PROFILE=windows load_local_env
require_command python3
require_command docker
run_redacted python3 -u "$REPO_ROOT/scripts/windows/a1-windows-drive-acceptance.py" "$@"

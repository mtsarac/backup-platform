#!/usr/bin/env bash
set +x
set -euo pipefail
source "$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../lib" && pwd)/common.sh"

checkout_root="$(git rev-parse --show-toplevel 2>/dev/null || printf '%s\n' "$REPO_ROOT")"
orig_args=("$@")
full=false
base_ref=
build_args=()

while (($#)); do
    case "$1" in
        --full) full=true ;;
        --no-build) build_args+=(--no-build) ;;
        --base)
            (($# >= 2)) && [[ -n $2 && $2 != -* ]] || fail '--base needs a git ref.'
            base_ref=$2
            shift ;;
        -h|--help)
            printf '%s\n' \
                'Usage: run-integration.sh [--full] [--base REF] [--no-build]' \
                'Runs integration test slices affected by paths changed since REF (default origin/main or main).' \
                '--full runs the entire integration-tests project.' \
                '--no-build reuses existing Release build output.'
            exit 0 ;;
        *) fail "Unknown option: $1" ;;
    esac
    shift
done

cmd_display="scripts/integration/run-integration.sh"
if ((${#orig_args[@]})); then
    cmd_display+=" ${orig_args[*]}"
fi

add_filters() {
    local token
    for token in "$@"; do
        if [[ -z "${seen_filters[$token]:-}" ]]; then
            seen_filters["$token"]=1
            filter_tokens+=("$token")
        fi
    done
}

declare -A seen_filters=()
filter_tokens=()
run_all=false

if [[ $full == true ]]; then
    run_all=true
else
    if [[ -z $base_ref ]]; then
        if git -C "$checkout_root" rev-parse --verify --quiet origin/main >/dev/null; then
            base_ref=origin/main
        else
            base_ref=main
        fi
    fi
    git -C "$checkout_root" rev-parse --verify --quiet "$base_ref" >/dev/null || fail "Base ref not found: $base_ref"
    mapfile -t changed_paths < <(
        {
            git -C "$checkout_root" -c core.quotePath=false diff --name-only "${base_ref}...HEAD"
            git -C "$checkout_root" -c core.quotePath=false diff --name-only
            git -C "$checkout_root" -c core.quotePath=false diff --cached --name-only
            git -C "$checkout_root" -c core.quotePath=false ls-files --others --exclude-standard
        } | awk 'NF && !seen[$0]++'
    )
    for path in "${changed_paths[@]}"; do
        case "$path" in
            backup-backend/tests/unit-tests/*|\
            backup-backend/tests/architecture-tests/*|\
            backup-backend/tests/agent-tests/*|\
            backup-backend/tests/windows-tests/*|\
            backup-backend/tests/windows-test-probe/*|\
            backup-backend/src/agent/platform-windows/*|\
            backup-backend/deploy/windows/*|\
            backup-backend/*.md)
                continue ;;
            backup-backend/tests/integration-tests/*Tests.cs)
                mapfile -t resolved_classes < <(
                    python3 -c '
import pathlib, re, sys
root, rel = pathlib.Path(sys.argv[1]), sys.argv[2]
target = root / rel
it_root = root / "backup-backend/tests/integration-tests"
if not target.is_file():
    print(pathlib.Path(rel).stem)
    sys.exit(0)
text = target.read_text(encoding="utf-8")
decls = re.findall(r"public\s+((?:(?:sealed|abstract|partial)\s+)*)class\s+(\w+)", text)
if not decls:
    print(target.stem)
    sys.exit(0)
all_cs = [(p, p.read_text(encoding="utf-8")) for p in it_root.rglob("*.cs")]
abstract_names = set()
for _, content in all_cs:
    for mods, cname in re.findall(r"public\s+((?:(?:sealed|abstract|partial)\s+)*)class\s+(\w+)", content):
        if "abstract" in mods.split():
            abstract_names.add(cname)
out = []
for _, cname in decls:
    if cname in abstract_names:
        for _, content in all_cs:
            for mods, sub in re.findall(rf"public\s+((?:(?:sealed|partial)\s+)*)class\s+(\w+)\s*:\s*[^{{\n]*\b{re.escape(cname)}\b", content):
                if sub not in abstract_names and sub not in out:
                    out.append(sub)
    elif cname not in out:
        out.append(cname)
for c in (out or [target.stem]):
    print(c)
' "$checkout_root" "$path"
                )
                for cls_name in "${resolved_classes[@]}"; do
                    add_filters "FullyQualifiedName~${cls_name}"
                done ;;
            backup-backend/tests/integration-tests/*)
                run_all=true ;;
            backup-backend/src/providers/backup/postgresql/*)
                add_filters "FullyQualifiedName~PostgreSql" ;;
            backup-backend/src/providers/backup/mssql/*)
                add_filters "FullyQualifiedName~MsSql" "FullyQualifiedName~BackupPipelineSmoke" ;;
            backup-backend/src/providers/backup/file-system/*)
                add_filters "FullyQualifiedName~BackupOrchestrationApiTests" "FullyQualifiedName~RestoreTaskApiTests" "FullyQualifiedName~RestorePreparationApiTests" ;;
            backup-backend/src/providers/storage/sftp/*)
                add_filters "FullyQualifiedName~Sftp" "FullyQualifiedName~StorageConnection" ;;
            backup-backend/src/providers/storage/google-drive/*)
                add_filters "FullyQualifiedName~GoogleDrive" "FullyQualifiedName~StorageConnection" ;;
            backup-backend/src/providers/storage/central/*)
                add_filters "FullyQualifiedName~Central" "FullyQualifiedName~StorageConnection" ;;
            backup-backend/src/providers/storage/local/*)
                add_filters "FullyQualifiedName~LocalStorageProvider" "FullyQualifiedName~ManualReplicaRepairIntegrationTests" "FullyQualifiedName~StorageConnection" ;;
            backup-backend/src/providers/storage/s3/*|backup-backend/src/providers/storage/smb/*)
                add_filters "FullyQualifiedName~NetworkStorageApi" "FullyQualifiedName~StorageConnection" "FullyQualifiedName~ExternalReplicaDeletion" ;;
            backup-backend/src/modules/notifications/*|\
            backup-backend/src/core/domain/Notifications/*|\
            backup-backend/src/core/infrastructure/Notifications/*|\
            backup-backend/src/hosts/api/Notifications/*)
                add_filters "FullyQualifiedName~Notification" ;;
            backup-backend/src/modules/managed-service/*|\
            backup-backend/src/core/infrastructure/ManagedService/*|\
            backup-backend/src/hosts/api/Quota/*)
                add_filters "FullyQualifiedName~ManagedService" "FullyQualifiedName~Quota" "FullyQualifiedName~PlanAdministration" "FullyQualifiedName~StandardPackages" "FullyQualifiedName~Subscription" "FullyQualifiedName~BackupDeletion" ;;
            backup-backend/src/modules/identity/*|\
            backup-backend/src/core/application/Identity/*|\
            backup-backend/src/core/domain/Identity/*|\
            backup-backend/src/core/infrastructure/Identity/*)
                add_filters "FullyQualifiedName~EmailRecovery" "FullyQualifiedName~PasswordPolicyAndForcedChange" "FullyQualifiedName~SecurityNotification" "FullyQualifiedName~AuthIntegrationTests" "FullyQualifiedName~PasskeyIntegrationTests" "FullyQualifiedName~TotpAndRecoveryIntegrationTests" "FullyQualifiedName~SessionLifecycleIntegrationTests" "FullyQualifiedName~LoginThrottleIntegrationTests" "FullyQualifiedName~UserBootstrapTests" "FullyQualifiedName~IdentityAuditSafetyIntegrationTests" ;;
            backup-backend/src/agent/direct-download/*|\
            backup-backend/src/core/application/Downloads/*|\
            backup-backend/src/core/contracts/Downloads/*|\
            backup-backend/src/core/domain/Downloads/*|\
            backup-backend/src/core/infrastructure/Downloads/*|\
            backup-backend/src/hosts/api/Downloads/*)
                add_filters "FullyQualifiedName~Download" "FullyQualifiedName~ArtifactAccess" "FullyQualifiedName~BackupShare" "FullyQualifiedName~ShareRevocation" "FullyQualifiedName~ShareAndDownloadHistory" "FullyQualifiedName~ManualReplicaRepairIntegrationTests" ;;
            backup-backend/src/core/application/Restores/*|\
            backup-backend/src/core/contracts/Restores/*|\
            backup-backend/src/core/domain/Restores/*|\
            backup-backend/src/core/infrastructure/Restores/*|\
            backup-backend/src/hosts/api/Restores/*)
                add_filters "FullyQualifiedName~Restore" "FullyQualifiedName~ArtifactKeyEndpoint" ;;
            backup-backend/src/core/application/Discovery/*|\
            backup-backend/src/core/contracts/Discovery/*|\
            backup-backend/src/core/domain/Discovery/*|\
            backup-backend/src/core/infrastructure/Discovery/*|\
            backup-backend/src/agent/core/Discovery/*|\
            backup-backend/src/agent/platform-linux/Discovery/*)
                add_filters "FullyQualifiedName~Discovery" ;;
            backup-backend/src/modules/agents/*|\
            backup-backend/src/agent/core/Identity/*|\
            backup-backend/src/agent/platform-linux/Identity/*)
                add_filters "FullyQualifiedName~Agent" ;;
            backup-backend/src/core/infrastructure/Scheduling/*)
                add_filters "FullyQualifiedName~Scheduling" "FullyQualifiedName~QuartzFixedDelayMigrationTests" ;;
            backup-backend/src/core/encryption/*|backup-backend/src/tools/*)
                add_filters "FullyQualifiedName~TenantWrapKey" "FullyQualifiedName~RecoveryKey" "FullyQualifiedName~EncryptedDownload" "FullyQualifiedName~PlatformEncryptionStatus" ;;
            backup-backend/*)
                run_all=true ;;
            *)
                continue ;;
        esac
    done
    if [[ $run_all == false && ${#filter_tokens[@]} -eq 0 ]]; then
        printf 'Local integration: command=`%s` passed=0 failed=0 (no integration tests affected) duration=0.0s\n' "$cmd_display"
        exit 0
    fi
fi

load_local_env
require_command dotnet

if [[ -n "${BACKUP_PLATFORM_TEST_MSSQL_HOST:-}" && -z "${BACKUP_PLATFORM_TEST_MSSQL_STAGING_SERVER_DIR:-}" ]]; then
    unset BACKUP_PLATFORM_TEST_MSSQL_HOST BACKUP_PLATFORM_TEST_MSSQL_PORT BACKUP_PLATFORM_TEST_MSSQL_USER BACKUP_PLATFORM_TEST_MSSQL_PASSWORD
fi
if [[ -z "${BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY:-}" && -d "/usr/lib/postgresql/18/bin" ]]; then
    export BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY="/usr/lib/postgresql/18/bin"
fi
if [[ -z "${BACKUP_PLATFORM_TEST_POSTGRES_OLD_TOOLS_DIRECTORY:-}" && -d "/usr/lib/postgresql/16/bin" ]]; then
    export BACKUP_PLATFORM_TEST_POSTGRES_OLD_TOOLS_DIRECTORY="/usr/lib/postgresql/16/bin"
fi

for pg_tool in pg_dump pg_restore; do
    if [[ -n "${BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY:-}" ]]; then
        pg_tool_path="${BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY}/${pg_tool}"
        [[ -x ${pg_tool_path}.exe ]] && pg_tool_path="${pg_tool_path}.exe"
        [[ -x $pg_tool_path ]] || fail "PostgreSQL client tool missing: ${pg_tool} not found in BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY=${BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY}. Install PostgreSQL 18 client tools (pg_dump and pg_restore) on PATH or set BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY to a directory containing them."
    else
        pg_tool_path="$(command -v "$pg_tool" || true)"
        [[ -n $pg_tool_path ]] || fail "PostgreSQL client tool missing: ${pg_tool} not found on PATH. Install PostgreSQL 18 client tools (pg_dump and pg_restore) on PATH or set BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY to a directory containing them."
    fi
    pg_tool_version="$("$pg_tool_path" --version 2>/dev/null || true)"
    if [[ $pg_tool_version =~ \(PostgreSQL\)[[:space:]]([0-9]+) ]]; then
        pg_tool_major="${BASH_REMATCH[1]}"
    else
        fail "Could not determine $pg_tool version from '${pg_tool_version}'. Install a runnable PostgreSQL 18 pg_dump and pg_restore."
    fi
    (( pg_tool_major >= 18 )) || fail "${pg_tool} ${pg_tool_version} is too old: integration tests run against PostgreSQL 18. Install PostgreSQL 18 or newer pg_dump and pg_restore, or set BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY to a PostgreSQL 18 tools directory."
done

filter_expr=
if [[ $run_all == false ]]; then
    IFS='|' filter_expr="${filter_tokens[*]}"
    unset IFS
fi
if [[ $(uname -s) == Linux ]]; then
    linux_exclusion='FullyQualifiedName!~MsSqlWindowsAuthenticationIntegrationTests'
    if [[ -n $filter_expr ]]; then
        filter_expr="(${filter_expr})&${linux_exclusion}"
    else
        filter_expr=$linux_exclusion
    fi
fi

make_runtime_dir
results_dir=$RUNTIME_DIR
test_args=(tests/integration-tests -c Release "${build_args[@]}")
[[ -z $filter_expr ]] || test_args+=(--filter "$filter_expr")
test_args+=(-- xUnit.MaxParallelThreads="${BP_TEST_THREADS:-4}")

start_ns="$(python3 -c 'import time; print(time.monotonic_ns())')"
cd -- "$checkout_root/backup-backend"
set +e
run_redacted dotnet test --logger "trx;LogFileName=result.trx" --results-directory "$results_dir" "${test_args[@]}"
dotnet_status=$?
python3 "$REPO_ROOT/scripts/lib/assert-test-results.py" "$results_dir/result.trx"
verify_status=$?
set -e
end_ns="$(python3 -c 'import time; print(time.monotonic_ns())')"

python3 -c '
import sys, xml.etree.ElementTree as ET
from pathlib import Path
trx_path, cmd_display, start_ns, end_ns, failed_run = Path(sys.argv[1]), sys.argv[2], int(sys.argv[3]), int(sys.argv[4]), int(sys.argv[5])
duration = (end_ns - start_ns) / 1_000_000_000
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
if not trx_path.is_file():
    print(f"Local integration: command=`{cmd_display}` passed=0 failed=1 duration={duration:.1f}s", file=sys.stderr)
    sys.exit(failed_run or 1)
root = ET.parse(trx_path).getroot()
results = root.findall("t:Results/t:UnitTestResult", ns)
passed = sum(1 for r in results if r.attrib.get("outcome") == "Passed")
skipped = sum(1 for r in results if r.attrib.get("outcome") == "NotExecuted")
failed = len(results) - passed - skipped
summary = f"Local integration: command=`{cmd_display}` passed={passed} failed={failed}"
if skipped:
    summary += f" skipped={skipped}"
summary += f" duration={duration:.1f}s"
print(summary)
if failed_run != 0:
    sys.exit(failed_run)
' "$results_dir/result.trx" "$cmd_display" "$start_ns" "$end_ns" "$(( dotnet_status != 0 ? dotnet_status : verify_status ))"

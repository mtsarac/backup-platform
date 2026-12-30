#!/usr/bin/env bash
set +x
set -euo pipefail
source "$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../lib" && pwd)/common.sh"

checkout_root="$(git rev-parse --show-toplevel 2>/dev/null || printf '%s\n' "$REPO_ROOT")"
orig_args=("$@")
full=false
base_ref=
build_args=()
select_only=false
exclude_args=()
only_part=
parts_mode=false
kept_results=

while (($#)); do
    case "$1" in
        --full) full=true ;;
        --no-build) build_args+=(--no-build) ;;
        --select-only) select_only=true ;;
        --exclude)
            (($# >= 2)) && [[ -n $2 ]] || fail '--exclude needs a test filter.'
            exclude_args+=("$2")
            shift ;;
        --part)
            (($# >= 2)) && [[ $2 =~ ^[1-9]/[1-9]$ && ${2%/*} -le ${2#*/} ]] || fail '--part needs N/TOTAL, for example 2/4.'
            only_part=$2
            parts_mode=true
            shift ;;
        --results)
            (($# >= 2)) && [[ -n $2 && $2 != -* ]] || fail '--results needs a directory.'
            kept_results=$2
            shift ;;
        --base)
            (($# >= 2)) && [[ -n $2 && $2 != -* ]] || fail '--base needs a git ref.'
            base_ref=$2
            shift ;;
        -h|--help)
            printf '%s\n' \
                'Usage: run-integration.sh [--full] [--part N/TOTAL] [--results DIR] [--base REF] [--no-build] [--select-only] [--exclude FILTER]' \
                'Runs integration test slices affected by paths changed since REF (default origin/main or main).' \
                '--full runs the entire integration-tests project.' \
                'A full run, requested or escalated, is divided by measured class time into parts; each part is one test process so separate machines can share the run.' \
                '--part runs one matrix part of that plan; TOTAL is the matrix size and must not be smaller than the plan.' \
                '--results keeps the result files in DIR.' \
                '--no-build reuses existing Release build output.' \
                '--select-only prints the resolved selection without running tests.' \
                '--exclude adds a dotnet test filter exclusion, for example FullyQualifiedName!~SomeTests.'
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

integration_slices_for_path() {
    local path=$1
    case "$path" in
        backup-backend/tests/unit-tests/*|\
        backup-backend/tests/architecture-tests/*|\
        backup-backend/tests/agent-tests/*|\
        backup-backend/tests/windows-tests/*|\
        backup-backend/tests/windows-test-probe/*|\
        backup-backend/src/agent/platform-windows/*|\
        backup-backend/deploy/windows/*|\
        backup-backend/*.md)
            printf 'ignore\n' ;;
        backup-backend/tests/integration-tests/*Tests.cs)
            integration_test_file_slices "$path" ;;
        backup-backend/tests/integration-tests/*)
            printf 'all\n' ;;
        backup-backend/src/providers/backup/postgresql/*)
            printf 'filter\tFullyQualifiedName~PostgreSql\n' ;;
        backup-backend/src/providers/backup/mssql/*)
            printf 'filter\tFullyQualifiedName~MsSql\n'
            printf 'filter\tFullyQualifiedName~BackupPipelineSmoke\n' ;;
        backup-backend/src/providers/backup/file-system/*)
            printf 'filter\tFullyQualifiedName~BackupOrchestrationApiTests\n'
            printf 'filter\tFullyQualifiedName~RestoreTaskApiTests\n'
            printf 'filter\tFullyQualifiedName~RestorePreparationApiTests\n' ;;
        backup-backend/src/providers/storage/sftp/*)
            printf 'filter\tFullyQualifiedName~Sftp\n'
            printf 'filter\tFullyQualifiedName~StorageConnection\n' ;;
        backup-backend/src/providers/storage/google-drive/*)
            printf 'filter\tFullyQualifiedName~GoogleDrive\n'
            printf 'filter\tFullyQualifiedName~StorageConnection\n' ;;
        backup-backend/src/providers/storage/central/*)
            printf 'filter\tFullyQualifiedName~Central\n'
            printf 'filter\tFullyQualifiedName~StorageConnection\n' ;;
        backup-backend/src/providers/storage/local/*)
            printf 'filter\tFullyQualifiedName~LocalStorageProvider\n'
            printf 'filter\tFullyQualifiedName~ManualReplicaRepairIntegrationTests\n'
            printf 'filter\tFullyQualifiedName~StorageConnection\n' ;;
        backup-backend/src/providers/storage/s3/*|backup-backend/src/providers/storage/smb/*)
            printf 'filter\tFullyQualifiedName~NetworkStorageApi\n'
            printf 'filter\tFullyQualifiedName~StorageConnection\n'
            printf 'filter\tFullyQualifiedName~ExternalReplicaDeletion\n' ;;
        backup-backend/src/providers/storage/ftp/*)
            printf 'filter\tFullyQualifiedName~Ftp\n'
            printf 'filter\tFullyQualifiedName~StorageConnection\n'
            printf 'filter\tFullyQualifiedName~ExternalReplicaDeletion\n' ;;
        backup-backend/src/modules/notifications/*|\
        backup-backend/src/core/domain/Notifications/*|\
        backup-backend/src/core/infrastructure/Notifications/*|\
        backup-backend/src/hosts/api/Notifications/*)
            printf 'filter\tFullyQualifiedName~Notification\n' ;;
        backup-backend/src/modules/managed-service/*|\
        backup-backend/src/core/infrastructure/ManagedService/*|\
        backup-backend/src/hosts/api/Quota/*)
            printf 'filter\tFullyQualifiedName~ManagedService\n'
            printf 'filter\tFullyQualifiedName~Quota\n'
            printf 'filter\tFullyQualifiedName~PlanAdministration\n'
            printf 'filter\tFullyQualifiedName~StandardPackages\n'
            printf 'filter\tFullyQualifiedName~Subscription\n'
            printf 'filter\tFullyQualifiedName~BackupDeletion\n' ;;
        backup-backend/src/modules/identity/*|\
        backup-backend/src/core/application/Identity/*|\
        backup-backend/src/core/domain/Identity/*|\
        backup-backend/src/core/infrastructure/Identity/*)
            printf 'filter\tFullyQualifiedName~EmailRecovery\n'
            printf 'filter\tFullyQualifiedName~PasswordPolicyAndForcedChange\n'
            printf 'filter\tFullyQualifiedName~SecurityNotification\n'
            printf 'filter\tFullyQualifiedName~AuthIntegrationTests\n'
            printf 'filter\tFullyQualifiedName~PasskeyIntegrationTests\n'
            printf 'filter\tFullyQualifiedName~TotpAndRecoveryIntegrationTests\n'
            printf 'filter\tFullyQualifiedName~SessionLifecycleIntegrationTests\n'
            printf 'filter\tFullyQualifiedName~LoginThrottleIntegrationTests\n'
            printf 'filter\tFullyQualifiedName~PlatformSetupIntegrationTests\n'
            printf 'filter\tFullyQualifiedName~IdentityAuditSafetyIntegrationTests\n' ;;
        backup-backend/src/agent/direct-download/*|\
        backup-backend/src/core/application/Downloads/*|\
        backup-backend/src/core/contracts/Downloads/*|\
        backup-backend/src/core/domain/Downloads/*|\
        backup-backend/src/core/infrastructure/Downloads/*|\
        backup-backend/src/hosts/api/Downloads/*)
            printf 'filter\tFullyQualifiedName~Download\n'
            printf 'filter\tFullyQualifiedName~ArtifactAccess\n'
            printf 'filter\tFullyQualifiedName~BackupShare\n'
            printf 'filter\tFullyQualifiedName~ShareRevocation\n'
            printf 'filter\tFullyQualifiedName~ShareAndDownloadHistory\n'
            printf 'filter\tFullyQualifiedName~ManualReplicaRepairIntegrationTests\n' ;;
        backup-backend/src/core/application/Restores/*|\
        backup-backend/src/core/contracts/Restores/*|\
        backup-backend/src/core/domain/Restores/*|\
        backup-backend/src/core/infrastructure/Restores/*|\
        backup-backend/src/hosts/api/Restores/*)
            printf 'filter\tFullyQualifiedName~Restore\n'
            printf 'filter\tFullyQualifiedName~ArtifactKeyEndpoint\n' ;;
        backup-backend/src/core/application/Discovery/*|\
        backup-backend/src/core/contracts/Discovery/*|\
        backup-backend/src/core/domain/Discovery/*|\
        backup-backend/src/core/infrastructure/Discovery/*|\
        backup-backend/src/agent/core/Discovery/*|\
        backup-backend/src/agent/platform-linux/Discovery/*)
            printf 'filter\tFullyQualifiedName~Discovery\n' ;;
        backup-backend/src/modules/agents/*|\
        backup-backend/src/agent/core/Identity/*|\
        backup-backend/src/agent/platform-linux/Identity/*)
            printf 'filter\tFullyQualifiedName~Agent\n' ;;
        backup-backend/src/core/infrastructure/Scheduling/*)
            printf 'filter\tFullyQualifiedName~Scheduling\n' ;;
        backup-backend/src/core/encryption/*|backup-backend/src/tools/*)
            printf 'filter\tFullyQualifiedName~TenantWrapKey\n'
            printf 'filter\tFullyQualifiedName~RecoveryKey\n'
            printf 'filter\tFullyQualifiedName~EncryptedDownload\n'
            printf 'filter\tFullyQualifiedName~PlatformEncryptionStatus\n' ;;
        backup-backend/src/core/infrastructure/Persistence/*|\
        backup-backend/src/core/contracts/*|\
        backup-backend/src/hosts/api/Security/*|\
        backup-backend/src/core/infrastructure/Secrets/*|\
        backup-backend/src/providers/secret/*)
            printf 'all\n' ;;
        backup-backend/src/modules/agents/*|\
        backup-backend/src/agent/*)
            printf 'filter\tFullyQualifiedName~Agent\n' ;;
        backup-backend/src/core/*|\
        backup-backend/src/hosts/*|\
        backup-backend/src/modules/*|\
        backup-backend/src/providers/*)
            printf 'all\n' ;;
        scripts/integration/run-integration.sh|\
        scripts/integration/test-run-integration.py|\
        scripts/integration/integration-parts.py|\
        scripts/lib/common.sh|\
        scripts/lib/assert-test-results.py)
            printf 'all\n' ;;
        backup-backend/src/*)
            printf 'fail\tGuarded path has no integration slice: %s. Add it to integration_slices_for_path.\n' "$path" ;;
        backup-backend/*)
            printf 'all\n' ;;
    esac
}

integration_test_file_slices() {
    local path=$1 classes class_name
    if ! classes=$(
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
    ); then
        printf 'fail\tCould not resolve integration test classes for %s\n' "$path"
        return 0
    fi
    if [[ -z $classes ]]; then
        printf 'fail\tNo integration test classes resolved for %s\n' "$path"
        return 0
    fi
    while IFS= read -r class_name; do
        printf 'filter\tFullyQualifiedName~%s\n' "$class_name"
    done <<< "$classes"
}

collect_changed_paths() {
    local output
    if ! output=$(
        {
            git -C "$checkout_root" -c core.quotePath=false diff --name-only "$merge_base" || exit 1
            git -C "$checkout_root" -c core.quotePath=false diff --name-only || exit 1
            git -C "$checkout_root" -c core.quotePath=false diff --cached --name-only || exit 1
            git -C "$checkout_root" -c core.quotePath=false ls-files --others --exclude-standard || exit 1
        } | awk 'NF && !seen[$0]++'
    ); then
        fail "Could not list changed paths from merge base $merge_base (base $base_ref)"
    fi
    changed_paths=()
    if [[ -n $output ]]; then
        mapfile -t changed_paths <<< "${output%$'\n'}"
    fi
}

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
    git -C "$checkout_root" rev-parse --verify --quiet "${base_ref}^{commit}" >/dev/null || fail "Base ref not found: $base_ref"
    head_sha="$(git -C "$checkout_root" rev-parse --verify --quiet HEAD)" || fail "Repository has no HEAD commit to compare with $base_ref"
    merge_base="$(git -C "$checkout_root" merge-base "$base_ref" "$head_sha")" || fail "Cannot resolve a merge base between $base_ref and HEAD; fetch the full history and retry"
    collect_changed_paths
    if [[ $merge_base != "$head_sha" && ${#changed_paths[@]} -eq 0 ]]; then
        fail "Selector resolved merge base $merge_base but listed no changed paths; refusing to report nothing affected"
    fi
    for path in "${changed_paths[@]}"; do
        while IFS=$'\t' read -r action value; do
            case "$action" in
                all) run_all=true ;;
                filter) add_filters "$value" ;;
                ignore) ;;
                fail) fail "$value" ;;
            esac
        done < <(integration_slices_for_path "$path")
    done
    if [[ $select_only == false && $run_all == false && ${#filter_tokens[@]} -eq 0 ]]; then
        printf 'Local integration: command=`%s` passed=0 failed=0 (no integration tests affected) duration=0.0s\n' "$cmd_display"
        exit 0
    fi
fi

if [[ $select_only == true ]]; then
    if [[ $run_all == true ]]; then
        printf 'Integration selection: full\n'
    elif ((${#filter_tokens[@]})); then
        IFS='|' selection="${filter_tokens[*]}"
        unset IFS
        printf 'Integration selection: filter=%s\n' "$selection"
    else
        printf 'Integration selection: none\n'
    fi
    exit 0
fi

if [[ ${build_args[*]:-} == *--no-build* ]]; then
    assembly="$checkout_root/backup-backend/tests/integration-tests/bin/Release/net10.0/BackupPlatform.IntegrationTests.dll"
    if [[ -f $assembly ]]; then
        newer_source="$(find "$checkout_root/backup-backend/src" "$checkout_root/backup-backend/tests/integration-tests" \
            \( -name '*.cs' -o -name '*.csproj' \) -newer "$assembly" -print -quit 2>/dev/null || true)"
        [[ -z $newer_source ]] || fail "Refusing --no-build: the integration test assembly is stale, ${newer_source#"$checkout_root"/} is newer than ${assembly#"$checkout_root"/}. Rebuild first or drop --no-build."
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
        filter_expr="(${filter_expr})&(${linux_exclusion})"
    else
        filter_expr=$linux_exclusion
    fi
fi
for exclusion in "${exclude_args[@]}"; do
    if [[ -n $filter_expr ]]; then
        filter_expr="(${filter_expr})&(${exclusion})"
    else
        filter_expr="(${exclusion})"
    fi
done

if [[ -n $kept_results ]]; then
    mkdir -p -- "$kept_results"
    results_dir="$(cd -- "$kept_results" && pwd)"
else
    make_runtime_dir
    results_dir=$RUNTIME_DIR
fi

elapsed_since() {
    python3 -c 'import sys, time; print(f"{(time.monotonic_ns() - int(sys.argv[1])) / 1e9:.1f}")' "$1"
}

monotonic_ns() {
    python3 -c 'import time; print(time.monotonic_ns())'
}

run_in_parts() {
    local parts_tool="$REPO_ROOT/scripts/integration/integration-parts.py" filter_args=() part_count part part_start part_status=0 status
    [[ -z $filter_expr ]] || filter_args=(--filter "$filter_expr")
    if ((${#build_args[@]} == 0)); then
        run_redacted dotnet build tests/integration-tests -c Release
    fi
    if ! dotnet test tests/integration-tests -c Release --no-build --list-tests "${filter_args[@]}" > "$results_dir/listed.txt" 2> "$results_dir/list-errors.txt"; then
        run_redacted cat "$results_dir/listed.txt" "$results_dir/list-errors.txt"
        fail 'Could not list the integration tests.'
    fi
    part_count="$(python3 "$parts_tool" plan "$results_dir/listed.txt" tests/integration-tests "$filter_expr" "$results_dir")"
    local parts_to_run=() summary_args=() matrix_total
    if [[ -n $only_part ]]; then
        matrix_total=${only_part#*/}
        (( matrix_total >= part_count )) || fail "--part $only_part asks for fewer parts than the plan needs ($part_count)."
        if (( ${only_part%/*} > part_count )); then
            printf 'Integration part %s: no tests, the plan has %s parts.\n' "$only_part" "$part_count"
            printf 'no tests\n' > "$results_dir/no-tests"
            exit 0
        fi
        parts_to_run=("${only_part%/*}")
        summary_args=("${only_part%/*}")
    else
        mapfile -t parts_to_run < <(seq "$part_count")
    fi
    for part in "${parts_to_run[@]}"; do
        printf 'Integration part %s/%s\n' "$part" "$part_count"
        part_start="$(monotonic_ns)"
        rm -rf -- "$results_dir/part-$part" "$results_dir/part-$part.rss"
        set +e
        run_redacted python3 "$parts_tool" measure "$results_dir/part-$part.rss" \
            dotnet test tests/integration-tests -c Release --no-build \
            --logger "trx;LogFileName=result.trx" --results-directory "$results_dir/part-$part" \
            --filter "$(< "$results_dir/part-$part.filter")" -- xUnit.MaxParallelThreads="${BP_TEST_THREADS:-4}"
        status=$?
        printf '%s' "$status" > "$results_dir/part-$part.status"
        if ((status == 0)); then
            python3 "$REPO_ROOT/scripts/lib/assert-test-results.py" "$results_dir/part-$part/result.trx"
            status=$?
        fi
        set -e
        ((status == 0)) || part_status=$status
        elapsed_since "$part_start" > "$results_dir/part-$part.seconds"
    done
    python3 "$parts_tool" summary "$results_dir" "$cmd_display" "$(elapsed_since "$start_ns")" "$part_status" "${summary_args[@]}"
}

start_ns="$(monotonic_ns)"
cd -- "$checkout_root/backup-backend"
if [[ $run_all == true || $parts_mode == true ]]; then
    run_in_parts
    exit
fi

test_args=(tests/integration-tests -c Release "${build_args[@]}")
[[ -z $filter_expr ]] || test_args+=(--filter "$filter_expr")
test_args+=(-- xUnit.MaxParallelThreads="${BP_TEST_THREADS:-4}")
set +e
run_redacted dotnet test --logger "trx;LogFileName=result.trx" --results-directory "$results_dir" "${test_args[@]}"
dotnet_status=$?
python3 "$REPO_ROOT/scripts/lib/assert-test-results.py" "$results_dir/result.trx"
verify_status=$?
set -e
end_ns="$(monotonic_ns)"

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

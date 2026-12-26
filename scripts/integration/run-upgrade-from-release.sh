#!/usr/bin/env bash
set +x
set -euo pipefail
source "$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../lib" && pwd)/common.sh"

script_path="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)/$(basename -- "${BASH_SOURCE[0]}")"
pin_file="${PIN_FILE:-${REPO_ROOT}/scripts/integration/previous-release.env}"
fixture_file="${REPO_ROOT}/scripts/integration/upgrade-fixture.sql"
backend_dir="${REPO_ROOT}/backup-backend"
bootstrap_login=upgrade-admin
bootstrap_email=upgrade@example.test
bootstrap_password='Upgrade-Password-123!'
bootstrap_name='Upgrade Admin'
seeded_tenant_name='Upgrade Seeded Tenant'

detect=0
database_phase=0
head_ref=
changed_paths_file=
release_dir=
force=0
api_pid=

usage() {
    printf '%s\n' \
        'Usage: run-upgrade-from-release.sh [--detect] [--force] [--release-dir DIR]' \
        'Upgrades a disposable PostgreSQL database from the pinned previous release to this checkout.' \
        '--detect prints run=true|false for the current event and writes it to GITHUB_OUTPUT when set.' \
        '--force makes --detect print run=true regardless of the event and ref.' \
        '--release-dir reuses an already downloaded backend release archive directory.'
}

while (($#)); do
    case "$1" in
        --detect) detect=1 ;;
        --force) force=1 ;;
        --base) (($# >= 2)) && [[ -n $2 && $2 != -* ]] || fail '--base needs a git ref.' 2; base_ref=$2; shift ;;
        --changed-paths) (($# >= 2)) && [[ -n $2 && $2 != -* ]] || fail '--changed-paths needs a file.' 2; changed_paths_file=$2; shift ;;
        --head) (($# >= 2)) && [[ -n $2 && $2 != -* ]] || fail '--head needs a git ref.' 2; head_ref=$2; shift ;;
        --release-dir) (($# >= 2)) && [[ -n $2 && $2 != -* ]] || fail '--release-dir needs a directory.' 2; release_dir=$2; shift ;;
        --database-phase) database_phase=1 ;;
        -h|--help) usage; exit 0 ;;
        *) fail "Unknown option: $1" 2 ;;
    esac
    shift
done

read_pin() {
    [[ -f $pin_file ]] || fail "The previous release pin is missing: ${pin_file#"$REPO_ROOT"/}"
    # shellcheck disable=SC1090
    source "$pin_file"
    if [[ -z ${PREVIOUS_RELEASE_VERSION:-} && -z ${PREVIOUS_RELEASE_COMMIT:-} ]]; then
        previous_version=
        previous_commit=
        previous_tag=
        return 0
    fi
    [[ ${PREVIOUS_RELEASE_VERSION:-} =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || fail 'PREVIOUS_RELEASE_VERSION must be a plain semantic version without v.'
    [[ ${PREVIOUS_RELEASE_COMMIT:-} =~ ^[0-9a-f]{40}$ ]] || fail 'PREVIOUS_RELEASE_COMMIT must be a full 40 character commit SHA.'
    previous_version=$PREVIOUS_RELEASE_VERSION
    previous_commit=$PREVIOUS_RELEASE_COMMIT
    previous_tag="v${previous_version}"
}

emit_run() {
    if [[ -n ${GITHUB_OUTPUT:-} ]]; then
        printf 'run=%s\n' "$1" >> "$GITHUB_OUTPUT"
    else
        printf 'run=%s\n' "$1"
    fi
}

is_persistence_path() {
    local path=$1
    case "$path" in
        backup-backend/src/core/infrastructure/*|\
        backup-backend/src/core/domain/*|\
        backup-backend/src/core/application/*|\
        backup-backend/src/core/contracts/*|\
        backup-backend/src/hosts/api/*|\
        backup-backend/src/modules/*|\
        backup-backend/src/providers/*|\
        backup-backend/docker-entrypoint.sh|\
        backup-backend/Directory.Packages.props|\
        backup-backend/Directory.Build.props|\
        backup-backend/Directory.Build.targets|\
        backup-backend/dotnet-tools.json|\
        backup-backend/BackupPlatform.sln|\
        scripts/integration/run-upgrade-from-release.sh|\
        scripts/integration/upgrade-fixture.sql|\
        scripts/integration/previous-release.env|\
        .github/workflows/ci.yml)
            return 0 ;;
    esac
    [[ $path == backup-backend/*.csproj || $path == backup-backend/*/packages.lock.json ]] && return 0
    return 1
}

detect_run() {
    if [[ -z $previous_version ]]; then
        if (( force )); then
            printf 'There is no supported previous release until v0.5 is published.\n' >&2
            return 1
        fi
        printf 'There is no supported previous release until v0.5 is published.\n'
        emit_run false
        return 0
    fi
    if (( force )); then emit_run true; return 0; fi
    local event=${EVENT_NAME:-} changed path
    base_ref=${base_ref:-${BASE_SHA:-}}
    head_ref=${head_ref:-${HEAD_SHA:-}}
    if [[ -n $changed_paths_file ]]; then
        changed=$(< "$changed_paths_file")
    elif [[ -n $base_ref ]]; then
        git -C "$REPO_ROOT" rev-parse --verify --quiet "$base_ref^{commit}" >/dev/null || fail "Base ref not found: $base_ref"
        head_ref=${head_ref:-HEAD}
        changed=$(git -C "$REPO_ROOT" diff --name-only "$base_ref" "$head_ref")
    else
        case "$event" in
            schedule) emit_run true; return 0 ;;
            workflow_dispatch)
                if [[ ${REF:-} == refs/heads/main ]]; then emit_run true; else emit_run false; fi
                return 0 ;;
            pull_request) fail 'A pull request needs the base and head commit: --base SHA --head SHA.' ;;
            *) emit_run false; return 0 ;;
        esac
    fi
    while IFS= read -r path; do
        [[ -n $path ]] || continue
        if is_persistence_path "$path"; then emit_run true; return 0; fi
    done <<< "$changed"
    emit_run false
}

free_port() {
    python3 -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])'
}

api_environment() {
    local connection=$1 port=$2 secure=${3:-0} cert
    api_scheme=http
    api_curl=()
    if (( secure )); then
        api_scheme=https
        api_curl=(-k)
        cert="${runtime}/kestrel"
        mkdir -p "$cert"
        openssl req -x509 -newkey rsa:2048 -nodes -keyout "${cert}/key.pem" -out "${cert}/cert.pem" \
            -days 1 -subj '/CN=127.0.0.1' -addext 'subjectAltName=IP:127.0.0.1' > /dev/null 2>&1
        openssl pkcs12 -export -out "${cert}/api.pfx" -inkey "${cert}/key.pem" -in "${cert}/cert.pem" \
            -passout pass:upgrade > /dev/null 2>&1
    fi
    api_env=(
        "ASPNETCORE_ENVIRONMENT=Development"
        "ASPNETCORE_URLS=${api_scheme}://127.0.0.1:${port}"
        "BACKUP_PLATFORM_CONNECTION_STRING=${connection}"
        "Secrets__DataProtection__KeysDirectory=${runtime}/dp-keys"
        "Encryption__PlatformRecoveryKitDirectory=${runtime}/recovery-kit"
        "AgentSecurity__Mtls__IssuerDirectory=${runtime}/agent-ca"
        "GoogleDrive__StagingDirectory=${runtime}/gdrive-staging"
        "Authentication__Passkeys__RelyingPartyId=localhost"
        "Authentication__Passkeys__Origins__0=${api_scheme}://127.0.0.1:${port}"
    )
    if (( secure )); then
        api_env+=(
            "ASPNETCORE_Kestrel__Certificates__Default__Path=${cert}/api.pfx"
            "ASPNETCORE_Kestrel__Certificates__Default__Password=upgrade"
        )
    fi
    mkdir -p "${runtime}/dp-keys" "${runtime}/recovery-kit" "${runtime}/agent-ca" "${runtime}/gdrive-staging" "${runtime}/central"
}

start_api() {
    local log=$1
    shift
    env "${api_env[@]}" "$@" > "$log" 2>&1 &
    api_pid=$!
}

stop_api() {
    if [[ -n ${api_pid:-} ]] && kill -0 "$api_pid" 2>/dev/null; then
        kill "$api_pid" 2>/dev/null || true
        wait "$api_pid" 2>/dev/null || true
    fi
    api_pid=
}

cleanup_all() {
    local status=$?
    stop_api
    cleanup_runtime "$status"
}

wait_ready() {
    local port=$1 pid=$2 code
    for _ in $(seq 1 120); do
        code=$(curl "${api_curl[@]}" -s -o /dev/null -w '%{http_code}' "${api_scheme}://127.0.0.1:${port}/api/features" || true)
        [[ $code == 200 ]] && return 0
        kill -0 "$pid" 2>/dev/null || return 1
        sleep 1
    done
    return 1
}

show_log_and_fail() {
    local log=$1 message=$2
    tail -40 "$log" >&2 || true
    fail "$message"
}

database_connection() {
    printf '%s;Database=%s' "$BACKUP_PLATFORM_TEST_CONNECTION_STRING" "$1"
}

psql_database() {
    local database=$1
    shift
    docker exec -i "$POSTGRES_CONTAINER" psql --username postgres --dbname "$database" "$@"
}

database_phase() {
    local database=upgrade_test connection runtime_connection old_log current_log old_port current_port
    local expected_old expected_current expected_final actual actual_quartz expected_quartz smoke
    : "${RELEASE_ROOT:?}" "${OLD_SOURCE:?}" "${CURRENT_SQL:?}" "${API_DLL:?}" "${POSTGRES_CONTAINER:?}" "${BACKUP_PLATFORM_TEST_CONNECTION_STRING:?}" "${UPGRADE_RUNTIME:?}"
    runtime=$UPGRADE_RUNTIME
    trap cleanup_all EXIT
    connection=$(database_connection "$database")
    docker exec "$POSTGRES_CONTAINER" createdb --username postgres "$database"
    docker exec "$POSTGRES_CONTAINER" psql --username postgres --dbname postgres --set ON_ERROR_STOP=1 --quiet --command \
        "DO \$\$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'backup_platform_runtime') THEN CREATE ROLE backup_platform_runtime LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS NOREPLICATION PASSWORD 'upgrade-runtime'; END IF; END \$\$;"
    docker exec "$POSTGRES_CONTAINER" psql --username postgres --dbname "$database" --set ON_ERROR_STOP=1 --quiet --command \
        "GRANT CONNECT ON DATABASE \"$database\" TO backup_platform_runtime;"
    runtime_connection=$(printf '%s' "$connection" | sed -E 's/Username=postgres/Username=backup_platform_runtime/; s/Password=[^;]*/Password=upgrade-runtime/')

    printf 'Applying %s migrations from the pinned release source.\n' "$previous_tag"
    (
        cd "${OLD_SOURCE}/backup-backend"
        BACKUP_PLATFORM_CONNECTION_STRING="$connection" dotnet tool run dotnet-ef database update \
            --context PlatformDbContext --project src/core/infrastructure --startup-project src/core/infrastructure \
            --configuration Release --no-build
    )

    expected_old=$(grep -oE "MigrationId\" = '[^']+'" "${RELEASE_ROOT}/sql/migrations.sql" | sed -E "s/.*'([^']+)'.*/\1/" | sort -u)
    actual=$(
        psql_database "$database" --tuples-only --no-align --command \
            'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";'
    )
    [[ $actual == "$expected_old" ]] || fail "The ${previous_tag} database history does not match the migrations recorded by its release script."
    printf 'The %s database has its complete migration history.\n' "$previous_tag"

    api_environment "$connection" "$(free_port)"
    env "${api_env[@]}" \
        BACKUP_PLATFORM_BOOTSTRAP_LOGIN="$bootstrap_login" \
        BACKUP_PLATFORM_BOOTSTRAP_EMAIL="$bootstrap_email" \
        BACKUP_PLATFORM_BOOTSTRAP_PASSWORD="$bootstrap_password" \
        BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME="$bootstrap_name" \
        "${RELEASE_ROOT}/bin/BackupPlatform.Api" --bootstrap-user

    psql_database "$database" --set ON_ERROR_STOP=1 --quiet --file - < "$fixture_file"

    old_log="${runtime}/previous-release-api.log"
    old_port=$(free_port)
    api_environment "$connection" "$old_port"
    start_api "$old_log" "${RELEASE_ROOT}/bin/BackupPlatform.Api"
    wait_ready "$old_port" "$api_pid" || show_log_and_fail "$old_log" "The ${previous_tag} API did not start on the migrated database."
    curl -sf "http://127.0.0.1:${old_port}/api/features" > /dev/null || show_log_and_fail "$old_log" "The ${previous_tag} API did not answer a read request."
    stop_api
    printf 'The %s API started and answered a read request on the seeded database.\n' "$previous_tag"

    expected_current=$(grep -oE "MigrationId\" = '[^']+'" "$CURRENT_SQL" | sed -E "s/.*'([^']+)'.*/\1/" | sort -u)
    printf 'Applying this checkout migrations.\n'
    psql_database "$database" --set ON_ERROR_STOP=1 --quiet < "$CURRENT_SQL"

    expected_final=$(printf '%s\n%s\n' "$expected_old" "$expected_current" | sort -u)
    actual=$(
        psql_database "$database" --tuples-only --no-align --command \
            'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";'
    )
    [[ $actual == "$expected_final" ]] || fail 'The upgraded database history is not the previous release history plus this checkout migrations.'

    (
        cd "$backend_dir"
        BACKUP_PLATFORM_CONNECTION_STRING="$connection" dotnet tool run dotnet-ef migrations list --context PlatformDbContext \
            --project src/core/infrastructure --startup-project src/core/infrastructure --configuration Release --no-build \
            --connection "$connection"
    ) > "${runtime}/migrations-list.txt" || { cat "${runtime}/migrations-list.txt" >&2; fail 'The migration list check could not run.'; }
    if grep -q '(Pending)' "${runtime}/migrations-list.txt"; then
        cat "${runtime}/migrations-list.txt" >&2
        fail 'The upgraded database still has pending migrations.'
    fi

    (
        cd "$backend_dir"
        BACKUP_PLATFORM_CONNECTION_STRING="$connection" dotnet tool run dotnet-ef migrations has-pending-model-changes \
            --context PlatformDbContext --project src/core/infrastructure --startup-project src/core/infrastructure \
            --configuration Release --no-build
    )

    expected_quartz=$(grep -oE '^CREATE TABLE quartz\.[a-z_]+' "${backend_dir}/src/core/infrastructure/Scheduling/Schema/quartz-4.7.sql" | awk '{print $3}' | sed 's/^quartz\.//' | sort)
    actual_quartz=$(psql_database "$database" --tuples-only --no-align --command \
        "SELECT table_name FROM information_schema.tables WHERE table_schema = 'quartz' ORDER BY table_name;")
    [[ $actual_quartz == "$expected_quartz" ]] || fail 'The upgraded database does not have every Quartz schema table.'

    psql_database "$database" --set ON_ERROR_STOP=1 --quiet --command \
        "INSERT INTO storage_areas (\"Id\", \"Name\", \"NormalizedName\", \"RootDirectory\", \"VolumeIdentity\", \"Enabled\", \"MountCheckRequired\", \"CreatedAt\", \"UpdatedAt\") VALUES ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', 'Upgrade Central', 'upgrade central', '${runtime}/central', 'device:upgrade', true, false, now(), now()) ON CONFLICT DO NOTHING;"
    current_log="${runtime}/current-api.log"
    current_port=$(free_port)
    api_environment "$runtime_connection" "$current_port" 1
    start_api "$current_log" dotnet "$API_DLL"
    wait_ready "$current_port" "$api_pid" || show_log_and_fail "$current_log" 'This checkout API did not start on the upgraded database.'

    smoke=$(
        psql_database "$database" --set ON_ERROR_STOP=1 --tuples-only --no-align --command \
            "SELECT t.\"Name\" FROM tenants t JOIN audit_events a ON a.\"TargetId\" = t.\"Id\"::text WHERE t.\"Id\" = '11111111-1111-1111-1111-111111111111';"
    )
    [[ $smoke == "$seeded_tenant_name" ]] || fail 'The startup query smoke did not read the seeded tenant and its audit event.'

    local base="${api_scheme}://127.0.0.1:${current_port}" jar="${runtime}/cookies.txt" token login_code created_code created_id
    token=$(curl "${api_curl[@]}" -sf -c "$jar" "${base}/api/auth/antiforgery" | jq -r '.requestToken')
    login_code=$(curl "${api_curl[@]}" -s -o "${runtime}/login.json" -w '%{http_code}' -b "$jar" -c "$jar" \
        -H "X-CSRF-TOKEN: ${token}" -H 'Content-Type: application/json' \
        -d "{\"loginIdentifier\":\"${bootstrap_login}\",\"password\":\"${bootstrap_password}\",\"rememberMe\":false}" \
        "${base}/api/auth/login")
    [[ $login_code == 200 || $login_code == 204 ]] || { cat "${runtime}/login.json" >&2; fail "The previous release administrator could not sign in to this checkout (HTTP ${login_code})."; }
    token=$(curl "${api_curl[@]}" -sf -b "$jar" -c "$jar" "${base}/api/auth/antiforgery" | jq -r '.requestToken')
    curl "${api_curl[@]}" -sf -b "$jar" "${base}/api/platform/tenants?pageSize=100" > "${runtime}/tenants.json"
    jq -e --arg name "$seeded_tenant_name" '.items[] | select(.name == $name)' "${runtime}/tenants.json" > /dev/null \
        || fail 'The API did not read the tenant seeded by the previous release.'
    created_code=$(curl "${api_curl[@]}" -s -o "${runtime}/created-tenant.json" -w '%{http_code}' -b "$jar" -c "$jar" \
        -H "X-CSRF-TOKEN: ${token}" -H 'Content-Type: application/json' \
        -d '{"name":"Upgrade Created Tenant"}' "${base}/api/platform/tenants")
    [[ $created_code == 201 ]] || { cat "${runtime}/created-tenant.json" >&2; fail "The API could not write a tenant on the upgraded database (HTTP ${created_code})."; }
    created_id=$(jq -r '.tenantId' "${runtime}/created-tenant.json")
    curl "${api_curl[@]}" -sf -b "$jar" "${base}/api/platform/tenants/${created_id}" > /dev/null \
        || fail 'The API could not read back the tenant it wrote on the upgraded database.'
    stop_api
    printf 'Upgrade from %s passed: history, pending migrations, model drift, Quartz objects, startup, read and write.\n' "$previous_tag"
}

main() {
    local asset commit
    read_pin
    if (( detect )); then detect_run; return 0; fi
    [[ -n $previous_version ]] || fail 'There is no supported previous release until v0.5 is published.'
    if (( database_phase )); then database_phase; return 0; fi

    make_runtime_dir
    runtime=$RUNTIME_DIR
    trap cleanup_all EXIT

    commit=$(git -C "$REPO_ROOT" rev-parse --verify --quiet "refs/tags/${previous_tag}^{commit}" || true)
    if [[ -z $commit ]]; then
        git -C "$REPO_ROOT" fetch --force --no-tags origin "refs/tags/${previous_tag}:refs/tags/${previous_tag}" > /dev/null 2>&1 || true
        commit=$(git -C "$REPO_ROOT" rev-parse --verify --quiet "refs/tags/${previous_tag}^{commit}" || true)
    fi
    [[ -n $commit ]] || fail "The pinned previous release ${previous_tag} is unavailable in this checkout. Fetch tags and history (git fetch --tags)."
    [[ $commit == "$previous_commit" ]] || fail "The tag ${previous_tag} points at ${commit}, not the pinned commit ${previous_commit}. Update scripts/integration/previous-release.env at release rollover."

    asset="backup-backend-linux-x64-${previous_version}.tar.gz"
    if [[ -n $release_dir ]]; then
        release_dir=$(cd "$release_dir" && pwd)
    else
        release_dir="${runtime}/release"
        mkdir -p "$release_dir"
        local repo_args=()
        [[ -n ${GITHUB_REPOSITORY:-} ]] && repo_args=(--repo "$GITHUB_REPOSITORY")
        if ! gh release download "$previous_tag" "${repo_args[@]}" --pattern "$asset" --dir "$release_dir"; then
            fail "The release artifact ${asset} is unavailable from ${previous_tag}. Publish the backend release package or correct the pin."
        fi
        if gh release download "$previous_tag" "${repo_args[@]}" --pattern SHA256SUMS.txt --clobber --dir "$release_dir" > /dev/null 2>&1; then
            ( cd "$release_dir" && grep " ${asset}\$" SHA256SUMS.txt | sha256sum --check - ) \
                || fail "The release artifact ${asset} does not match its published checksum."
        fi
    fi

    RELEASE_ROOT="${release_dir}/backup-backend-linux-x64-${previous_version}"
    if [[ ! -f "${release_dir}/${asset}" ]]; then
        fail "The release artifact ${asset} is missing from ${release_dir}."
    fi
    tar -xzf "${release_dir}/${asset}" -C "$release_dir"
    [[ -x "${RELEASE_ROOT}/bin/BackupPlatform.Api" ]] || fail "The release artifact ${asset} has no runnable bin/BackupPlatform.Api."
    [[ -f "${RELEASE_ROOT}/sql/migrations.sql" ]] || fail "The release artifact ${asset} has no sql/migrations.sql."
    export RELEASE_ROOT

    OLD_SOURCE="${runtime}/previous-source"
    mkdir -p "$OLD_SOURCE"
    git -C "$REPO_ROOT" archive "$previous_commit" | tar -x -C "$OLD_SOURCE" \
        || fail "The pinned commit ${previous_commit} of ${previous_tag} could not be read from this checkout."
    export OLD_SOURCE

    printf 'Building %s migrations and this checkout.\n' "$previous_tag"
    (
        cd "${OLD_SOURCE}/backup-backend"
        dotnet restore BackupPlatform.sln --locked-mode > /dev/null
        dotnet tool restore > /dev/null
        dotnet build src/core/infrastructure/BackupPlatform.Infrastructure.csproj -c Release --no-restore > /dev/null
    )
    (
        cd "$backend_dir"
        dotnet restore BackupPlatform.sln --locked-mode > /dev/null
        dotnet tool restore > /dev/null
        dotnet build src/hosts/api/BackupPlatform.Api.csproj -c Release --no-restore > /dev/null
        BACKUP_PLATFORM_CONNECTION_STRING='Host=unused;Database=unused' dotnet tool run dotnet-ef migrations script \
            --context PlatformDbContext --idempotent --configuration Release --no-build \
            --project src/core/infrastructure --startup-project src/core/infrastructure \
            --output "${runtime}/current-migrations.sql" > /dev/null
    )
    CURRENT_SQL="${runtime}/current-migrations.sql"
    export CURRENT_SQL

    api_dlls=("${backend_dir}"/src/hosts/api/bin/Release/*/BackupPlatform.Api.dll)
    [[ -f ${api_dlls[0]:-} ]] || fail 'The API build output was not found.'
    API_DLL=${api_dlls[0]}
    export API_DLL

    "$REPO_ROOT/scripts/database/with-disposable-databases.sh" --postgres-only -- \
        env RELEASE_ROOT="$RELEASE_ROOT" OLD_SOURCE="$OLD_SOURCE" CURRENT_SQL="$CURRENT_SQL" API_DLL="$API_DLL" \
        UPGRADE_RUNTIME="$runtime" \
        "$script_path" --database-phase
}

main "$@"

#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 3 ]; then
  echo "usage: $0 <agent-win-x64|agent-linux-x64|agent-linux-arm64|agent-update-linux-x64|agent-update-linux-arm64|agent-update-win-x64|backend-linux-x64|frontend> <version> <output-dir>" >&2
  exit 2
fi
component="$1"
version="$2"
mkdir -p "$3"
output="$(cd "$3" && pwd)"

if ! [[ "${version}" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
  echo "version '${version}' is not a semantic version (no leading v, no build metadata)" >&2
  exit 2
fi

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
backend="${repo}/backup-backend"
templates="${backend}/deploy/release"
name="backup-${component}-${version}"
work="$(mktemp -d)"
trap 'rm -rf "${work}"' EXIT
stage="${work}/${name}"
mkdir -p "${stage}"

publish() {
  local project="$1" rid="$2"
  shift 2
  local trust=()
  if [[ "$project" == src/hosts/agent/* && -n "${AGENT_UPDATE_TRUST_FILE:-}" ]]; then
    trust=("-p:AgentUpdateTrustFile=${AGENT_UPDATE_TRUST_FILE}")
  fi
  dotnet publish "${backend}/${project}" -c Release -r "${rid}" --self-contained true \
    -p:Version="${version}" -p:ContinuousIntegrationBuild=true -p:SatelliteResourceLanguages=en "${trust[@]}" "$@" -o "${stage}/bin"
  rm -f "${stage}/bin/appsettings.Development.json"
}

check_version() {
  dotnet run "${repo}/.github/scripts/check-assembly-version.cs" -- "$1" "${version}"
}

readme() {
  sed "s/@VERSION@/${version}/g" "${templates}/$1" > "${stage}/README.txt"
}

case "${component}" in
  agent-win-x64)
    publish src/hosts/agent/BackupPlatform.Agent.Host.csproj win-x64 -p:AgentPlatform=Windows
    check_version "${stage}/bin/BackupPlatform.Agent.Host.dll"
    cp "${backend}/deploy/windows/install.ps1" "${backend}/deploy/windows/Uninstall-BackupAgentService.ps1" "${stage}/"
    if [[ -n "${AGENT_UPDATE_TRUST_FILE:-}" ]]; then cp "${AGENT_UPDATE_TRUST_FILE}" "${stage}/trusted-update-keys.json"; fi
    mkdir "${stage}/config"
    cp "${templates}/agent.settings.example.json" "${stage}/config/"
    readme README-agent-windows.txt
    archive=zip
    ;;
  agent-linux-x64|agent-linux-arm64)
    publish src/hosts/agent/BackupPlatform.Agent.Host.csproj "${component#agent-}" -p:AgentPlatform=Linux
    check_version "${stage}/bin/BackupPlatform.Agent.Host.dll"
    mkdir "${stage}/config" "${stage}/install"
    cp "${backend}/deploy/linux/install-agent.sh" "${backend}/deploy/linux/uninstall-agent.sh" "${backend}/deploy/linux/backup-platform-agent.service" "${backend}/deploy/linux/agent-environment.example" "${stage}/install/"
    if [[ -n "${AGENT_UPDATE_TRUST_FILE:-}" ]]; then cp "${AGENT_UPDATE_TRUST_FILE}" "${stage}/install/trusted-update-keys.json"; fi
    cp "${templates}/agent.settings.example.json" "${stage}/config/"
    readme README-agent-linux.txt
    archive=tar
    ;;
  agent-update-linux-x64|agent-update-linux-arm64)
    publish src/hosts/agent/BackupPlatform.Agent.Host.csproj "${component#agent-update-}" -p:AgentPlatform=Linux
    check_version "${stage}/bin/BackupPlatform.Agent.Host.dll"
    python3 "${repo}/.github/scripts/archive-agent-update.py" "${stage}/bin" "${output}/${name}.tar.gz"
    echo "${output}/${name}.tar.gz"
    exit 0
    ;;
  agent-update-win-x64)
    publish src/hosts/agent/BackupPlatform.Agent.Host.csproj win-x64 -p:AgentPlatform=Windows
    check_version "${stage}/bin/BackupPlatform.Agent.Host.dll"
    python3 "${repo}/.github/scripts/archive-agent-update.py" "${stage}/bin" "${output}/${name}.zip"
    echo "${output}/${name}.zip"
    exit 0
    ;;
  backend-linux-x64)
    publish src/hosts/api/BackupPlatform.Api.csproj linux-x64
    mkdir "${stage}/sql" "${stage}/config"
    (
      cd "${backend}"
      dotnet tool restore >/dev/null
      BACKUP_PLATFORM_CONNECTION_STRING='Host=unused;Database=unused' \
        dotnet ef migrations script --context PlatformDbContext --idempotent --configuration Release \
        --project src/core/infrastructure --output "${stage}/sql/migrations.sql" \
        -- -p:ContinuousIntegrationBuild=true >/dev/null
    )
    cp "${backend}/.env.example" "${stage}/config/backend.env.example"
    readme README-backend.txt
    archive=tar
    ;;
  frontend)
    (
      cd "${repo}/backup-frontend"
      bun install --frozen-lockfile
      bun run build
    )
    cp -r "${repo}/backup-frontend/dist" "${stage}/dist"
    readme README-frontend.txt
    archive=tar
    ;;
  *)
    echo "unknown component '${component}'" >&2
    exit 2
    ;;
esac

if [ "${archive}" = zip ]; then
  (cd "${work}" && zip -qr -X "${output}/${name}.zip" "${name}")
  echo "${output}/${name}.zip"
else
  tar -C "${work}" --sort=name --owner=0 --group=0 --numeric-owner -czf "${output}/${name}.tar.gz" "${name}"
  echo "${output}/${name}.tar.gz"
fi

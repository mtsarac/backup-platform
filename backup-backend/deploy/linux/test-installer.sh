#!/usr/bin/env bash
set -euo pipefail
[[ ${BACKUP_AGENT_DISPOSABLE_HOST:-} = 1 && ${EUID} -eq 0 ]] || { printf 'Run only on a disposable systemd VM.\n' >&2; exit 1; }
[[ ! -e /opt/backup-platform-agent && ! -e /var/lib/backup-platform-agent/identity ]] || { printf 'Refusing a host with an existing agent.\n' >&2; exit 1; }
script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [[ ${1:-} == --online && $# -eq 3 ]]; then
  server=$2 token=$3
  bash "$script_dir/install-agent.sh" --server "$server" --token "$token"
  identity=/var/lib/backup-platform-agent/identity/agent-identity.json
  before=$(sha256sum "$identity")
  systemctl stop backup-platform-agent.service
  unused=11111111111111111111111111111111.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
  marker=$(mktemp -d)
  trap 'rm -rf -- "$marker"' EXIT
  printf '#!/bin/sh\nexit 99\n' > "$marker/curl"
  chmod +x "$marker/curl"
  PATH="$marker:$PATH" bash "$script_dir/install-agent.sh" --server "$server" --token "$unused"
  [[ $(sha256sum "$identity") == "$before" ]]
  systemctl is-active --quiet backup-platform-agent.service
  invocation=$(systemctl show backup-platform-agent.service --property InvocationID --value)
  if PATH="$marker:$PATH" bash "$script_dir/install-agent.sh" --server https://different.invalid --token "$unused"; then
    printf 'A different server was unexpectedly accepted.\n' >&2; exit 1
  fi
  [[ $(sha256sum "$identity") == "$before" ]]
  [[ $(systemctl show backup-platform-agent.service --property InvocationID --value) == "$invocation" ]]
  systemctl is-active --quiet backup-platform-agent.service
  printf 'Online installer acceptance passed: clean enrollment, same-server rerun, different-server refusal.\n'
  exit 0
fi
[[ $# -eq 1 ]] || { printf 'Usage: test-installer.sh /absolute/publish | --online https://server token\n' >&2; exit 1; }
bash "$script_dir/install-agent.sh" "$1" 0.0.1
[[ $(readlink /opt/backup-platform-agent/current) = releases/0.0.1 ]]
[[ $(systemctl show backup-platform-agent.service --property User --value) = backup-agent ]]
[[ $(systemctl show backup-platform-agent.service --property Restart --value) = always ]]
[[ $(stat -c '%a' /var/lib/backup-platform-agent/identity) = 700 ]]
[[ $(stat -c '%U' /var/lib/backup-platform-agent/identity) = backup-agent ]]
[[ $(stat -c '%a' /etc/backup-platform-agent/agent.env) = 640 ]]
[[ ! -e /var/lib/backup-platform-agent/identity/agent-identity.json ]]
runuser -u backup-agent -- touch /var/lib/backup-platform-agent/staging/preserve-across-upgrade
bash "$script_dir/install-agent.sh" "$1" 0.0.2
[[ $(readlink /opt/backup-platform-agent/current) = releases/0.0.2 ]]
[[ -f /var/lib/backup-platform-agent/staging/preserve-across-upgrade ]]
[[ -x /opt/backup-platform-agent/releases/0.0.1/BackupPlatform.Agent.Host ]]
if bash "$script_dir/install-agent.sh" "$1" 0.0.2; then printf 'Existing release was unexpectedly replaced.\n' >&2; exit 1; fi
[[ -x /usr/local/sbin/backup-platform-agent-uninstall ]]
bash "$script_dir/uninstall-agent.sh"
[[ ! -e /etc/systemd/system/backup-platform-agent.service && -d /opt/backup-platform-agent/releases/0.0.2 && -d /var/lib/backup-platform-agent/identity ]]
bash "$script_dir/install-agent.sh" "$1" 0.0.3
[[ $(readlink /opt/backup-platform-agent/current) = releases/0.0.3 ]]
bash "$script_dir/uninstall-agent.sh" --remove-identity
[[ ! -e /opt/backup-platform-agent && ! -e /var/lib/backup-platform-agent/identity && -f /var/lib/backup-platform-agent/staging/preserve-across-upgrade ]]
printf 'Installer acceptance passed: unprivileged service, secure store, atomic version switch, preserved state, no enrollment side effect, uninstall with and without identity purge.\n'

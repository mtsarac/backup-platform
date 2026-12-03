#!/usr/bin/env bash
# Stops and removes the Backup Platform agent service. Run as root. Counterpart of deploy/windows/Uninstall-BackupAgentService.ps1.
#   uninstall-agent.sh                   remove the service; identity, releases, state and configuration stay, so the same agent can be reinstalled
#   uninstall-agent.sh --remove-identity also removes identity, mTLS credentials, update staging and /opt/backup-platform-agent
# Backups, staging, other configuration and the backup-agent account are preserved
set -euo pipefail
usage() { printf 'Usage (root): bash uninstall-agent.sh [--remove-identity] [--instance NAME]\n' >&2; exit 1; }
purge=0
instance=''
while (( $# )); do
  case "$1" in
    --remove-identity) (( ! purge )) || usage; purge=1; shift ;;
    --instance) [[ -z "$instance" && $# -ge 2 && "$2" =~ ^[a-z0-9][a-z0-9-]{0,15}$ ]] || usage; instance=$2; shift 2 ;;
    *) usage ;;
  esac
done
(( EUID == 0 )) || { printf 'Run this script as root (sudo bash).\n' >&2; exit 1; }
name=backup-platform-agent${instance:+-$instance}
unit=$name.service
state=/var/lib/$name
base=/opt/$name
config=/etc/$name
# Validate every purge target before touching the service, like the Windows script.
if (( purge )); then
  for path in "$state" "$state/identity" "$state/updates" "$base" "$config" "$config/mtls-pfx.pass" "/etc/systemd/system/$unit.d" "/etc/systemd/system/$unit.d/mtls.conf"; do
    [[ ! -L "$path" ]] || { printf 'Refusing to remove through a symbolic link: %s. Nothing was changed.\n' "$path" >&2; exit 1; }
  done
fi
if [[ -e /etc/systemd/system/$unit ]] || systemctl cat "$unit" >/dev/null 2>&1; then
  systemctl disable --now "$unit" 2>/dev/null || systemctl stop "$unit"
fi
rm -f "/etc/systemd/system/$unit"
if (( purge )); then
  rm -f -- "/etc/systemd/system/$unit.d/mtls.conf" "$config/mtls-pfx.pass"
fi
systemctl daemon-reload
systemctl reset-failed "$unit" 2>/dev/null || true
if (( purge )); then
  rm -rf -- "$state/identity" "$state/updates" "$base"
  printf 'Backup agent removed. Identity explicitly purged; revoke the agent in the web UI and use a new enrollment token.\n'
else
  printf 'Backup agent removed. Identity and releases preserved for reinstall. Use --remove-identity only to explicitly erase enrollment.\n'
fi

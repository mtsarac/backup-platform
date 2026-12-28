#!/usr/bin/env bash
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
dropin_dir=/etc/systemd/system/$unit.d
if (( purge )); then
  for path in "$state" "$state/identity" "$state/updates" "$state/restored" "$state/storage" "$base" "$config" "$config/mtls-pfx.pass" "$dropin_dir" "$dropin_dir/mtls.conf" "$dropin_dir/disk-folder.conf"; do
    [[ ! -L "$path" ]] || { printf 'Refusing to remove through a symbolic link: %s. Nothing was changed.\n' "$path" >&2; exit 1; }
  done
fi
if [[ -e /etc/systemd/system/$unit ]] || systemctl cat "$unit" >/dev/null 2>&1; then
  systemctl disable --now "$unit" 2>/dev/null || systemctl stop "$unit"
fi
rm -f "/etc/systemd/system/$unit" "$dropin_dir/disk-folder.conf"
if (( purge )); then
  rm -f -- "$dropin_dir/mtls.conf" "$config/mtls-pfx.pass"
fi
[[ -d "$dropin_dir" && -z "$(ls -A "$dropin_dir")" ]] && rmdir -- "$dropin_dir" || true
systemctl daemon-reload
systemctl reset-failed "$unit" 2>/dev/null || true
if (( purge )); then
  rm -rf -- "$state/identity" "$state/updates" "$base"
  printf 'Backup agent removed. Identity explicitly purged; revoke the agent in the web UI and use a new enrollment token.\n'
else
  printf 'Backup agent removed. Identity and releases preserved for reinstall. Use --remove-identity only to explicitly erase enrollment.\n'
fi

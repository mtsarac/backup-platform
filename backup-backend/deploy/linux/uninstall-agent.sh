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
account=backup-agent${instance:+-$instance}
unit=$name.service
state=/var/lib/$name
base=/opt/$name
config=/etc/$name
dropin_dir=/etc/systemd/system/$unit.d
if (( purge )); then
  for path in "$state" "$state/identity" "$state/updates" "$state/restored" "$state/storage" "$base" "$config" "$config/mtls-pfx.pass" "$dropin_dir" "$dropin_dir/mtls.conf" "$dropin_dir/write-roots.conf"; do
    [[ ! -L "$path" ]] || { printf 'Refusing to remove through a symbolic link: %s. Nothing was changed.\n' "$path" >&2; exit 1; }
  done
fi
if [[ -e /etc/systemd/system/$unit ]] || systemctl cat "$unit" >/dev/null 2>&1; then
  systemctl disable --now "$unit" 2>/dev/null || systemctl stop "$unit"
fi
write_roots_conf="$dropin_dir/write-roots.conf"
if [[ -f "$write_roots_conf" ]]; then
  python3 - "$account" "$name" "$write_roots_conf" <<'PY' || true
import os, re, subprocess, sys
account, unit, conf = sys.argv[1:]
flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
for line in open(conf, encoding='utf-8'):
    if not line.startswith('ReadWritePaths='): continue
    for path in re.findall(r'"((?:\\.|[^"\\])*)"', line):
        path = path.replace('\\"', '"').replace('\\\\', '\\')
        if path.startswith('-'): path = path[1:]
        if path in (f'/opt/{unit}', f'/var/lib/{unit}'): continue
        fd = None
        try:
            fd = os.open('/', flags)
            for part in path.strip('/').split('/'):
                next_fd = os.open(part, flags, dir_fd=fd)
                os.close(fd)
                fd = next_fd
            subprocess.run(['setfacl', '-x', 'u:' + account, '/proc/self/fd/' + str(fd)],
                check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, pass_fds=(fd,))
            os.close(fd)
            fd = None
        except Exception:
            if fd is not None: os.close(fd)
PY
fi
rm -f "/etc/systemd/system/$unit" "$write_roots_conf"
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

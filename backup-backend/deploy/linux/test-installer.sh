#!/usr/bin/env bash
set -euo pipefail
[[ ${BACKUP_AGENT_DISPOSABLE_HOST:-} = 1 && ${EUID} -eq 0 ]] || { printf 'Run only on a disposable systemd VM.\n' >&2; exit 1; }
[[ ! -e /opt/backup-platform-agent && ! -e /var/lib/backup-platform-agent/identity ]] || { printf 'Refusing a host with an existing agent.\n' >&2; exit 1; }
[[ ! -e /etc/backup-platform-agent/mtls-pfx.pass && ! -e /etc/systemd/system/backup-platform-agent.service.d/mtls.conf ]] || { printf 'Refusing existing mTLS configuration.\n' >&2; exit 1; }
script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [[ ${1:-} == --online && $# -eq 3 ]]; then
  server=$2 token=$3
  bash "$script_dir/install-agent.sh" --server "$server" --token "$token"
  [[ -f /var/lib/backup-platform-agent/identity/client-certificate.pfx ]]
  [[ $(stat -c '%u:%a' /etc/backup-platform-agent/mtls-pfx.pass) == 0:600 ]]
  [[ -f /etc/systemd/system/backup-platform-agent.service.d/mtls.conf ]]
  python3 - "$server" <<'PY'
import json, pathlib, subprocess, sys, urllib.error, urllib.request, uuid
store = pathlib.Path('/var/lib/backup-platform-agent/identity')
identity = json.loads((store / 'agent-identity.json').read_text())
credential = identity['Current']
request = urllib.request.Request(sys.argv[1].rstrip('/') + '/api/agent/me')
request.add_header('Authorization', 'BackupAgent ' + uuid.UUID(credential['CredentialId']).hex + '.' + credential['Secret'])
try:
    urllib.request.urlopen(request)
    raise AssertionError('Bearer authentication unexpectedly succeeded')
except urllib.error.HTTPError as error:
    assert error.code == 401, error.code
password = pathlib.Path('/etc/backup-platform-agent/mtls-pfx.pass').read_text()
config = f'cert = "{store}/client-certificate.pfx:{password}"\ncert-type = "P12"\n'
result = subprocess.run(['curl', '--fail', '--silent', '--config', '-', sys.argv[1].rstrip('/') + '/api/agent/me'], input=config, text=True, capture_output=True, check=True)
assert json.loads(result.stdout)['agentId'].lower() == identity['AgentId'].lower()
PY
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
install -d /etc/systemd/system/backup-platform-agent.service.d
printf 'test\n' > /etc/systemd/system/backup-platform-agent.service.d/mtls.conf
printf 'preserve\n' > /etc/systemd/system/backup-platform-agent.service.d/installer-test.conf
install -m 0600 /dev/null /etc/backup-platform-agent/mtls-pfx.pass
bash "$script_dir/uninstall-agent.sh" --remove-identity
[[ ! -e /opt/backup-platform-agent && ! -e /var/lib/backup-platform-agent/identity && -f /var/lib/backup-platform-agent/staging/preserve-across-upgrade ]]
[[ ! -e /etc/systemd/system/backup-platform-agent.service.d/mtls.conf && ! -e /etc/backup-platform-agent/mtls-pfx.pass ]]
[[ -f /etc/systemd/system/backup-platform-agent.service.d/installer-test.conf ]]
rm /etc/systemd/system/backup-platform-agent.service.d/installer-test.conf
printf 'Installer acceptance passed: unprivileged service, secure store, atomic version switch, preserved state, no enrollment side effect, uninstall with and without identity purge.\n'

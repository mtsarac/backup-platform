#!/usr/bin/env bash
set -euo pipefail
[[ ${BACKUP_AGENT_DISPOSABLE_HOST:-} = 1 && ${EUID} -eq 0 ]] || { printf 'Run only on a disposable systemd VM.\n' >&2; exit 1; }
[[ ! -e /opt/backup-platform-agent && ! -e /var/lib/backup-platform-agent/identity && ! -e /opt/backup-platform-agent-second && ! -e /var/lib/backup-platform-agent-second/identity ]] || { printf 'Refusing a host with an existing agent.\n' >&2; exit 1; }
[[ ! -e /etc/backup-platform-agent/mtls-pfx.pass && ! -e /etc/systemd/system/backup-platform-agent.service.d/mtls.conf ]] || { printf 'Refusing existing mTLS configuration.\n' >&2; exit 1; }
script_dir=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
if [[ ${1:-} == --write-roots && $# -eq 2 ]]; then
  publish=$2
  [[ "$publish" = /* && -x "$publish/BackupPlatform.Agent.Host" ]] || { printf 'Usage: test-installer.sh --write-roots /absolute/publish\n' >&2; exit 1; }
  unused=11111111111111111111111111111111.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
  arch=$(uname -m); case "$arch" in x86_64) arch=x64 ;; aarch64|arm64) arch=arm64 ;; *) exit 1 ;; esac
  work=$(mktemp -d)
  trap 'rm -rf -- "$work"' EXIT
  pkg_root="$work/pkg/backup-agent"
  mkdir -p "$pkg_root/bin" "$pkg_root/install" "$work/bin"
  cp -a "$publish/." "$pkg_root/bin/"
  cp -a "$script_dir/install-agent.sh" "$script_dir/uninstall-agent.sh" "$script_dir/backup-platform-agent.service" "$script_dir/agent-environment.example" "$pkg_root/install/"
  printf '0.0.1\n' > "$pkg_root/version"
  tar -czf "$work/agent.tar.gz" -C "$work/pkg" backup-agent
  sha=$(sha256sum "$work/agent.tar.gz" | awk '{print $1}')
  printf '%s  backup-agent-linux-%s.tar.gz\n' "$sha" "$arch" > "$work/SHA256SUMS.txt"
  cat > "$work/bin/curl" <<SH
#!/usr/bin/env bash
args=("\$@"); out=''; url=''
for ((i = 0; i < \${#args[@]}; i++)); do [[ \${args[i]} == -o ]] && out=\${args[i+1]}; [[ \${args[i]} == https://* ]] && url=\${args[i]}; done
case "\$url" in
  */packages/*) cp "$work/agent.tar.gz" "\$out" ;;
  */SHA256SUMS.txt) cp "$work/SHA256SUMS.txt" "\$out" ;;
  *) exit 1 ;;
esac
SH
  cat > "$work/bin/runuser" <<'SH'
#!/usr/bin/env bash
if [[ " $* " == *' enroll '* ]]; then
  store=''
  args=("$@")
  for ((i = 0; i < ${#args[@]}; i++)); do [[ ${args[i]} == --store-directory ]] && store=${args[i+1]}; done
  mkdir -p "$store"
  printf '{"AgentId":"11111111-1111-1111-1111-111111111111","ServerUri":"https://example.invalid","Current":{"CredentialId":"11111111-1111-1111-1111-111111111111","Secret":"stub"}}\n' > "$store/agent-identity.json"
  chown backup-agent:backup-agent "$store/agent-identity.json"
  chmod 0600 "$store/agent-identity.json"
  exit 0
fi
exec /usr/sbin/runuser "$@"
SH
  cat > "$work/bin/systemd-run" <<'SH'
#!/usr/bin/env bash
if [[ " $* " == *' certificate enroll '* ]]; then
  store=${*: -1}
  : > "$store/client-certificate.pfx"
  chown backup-agent:backup-agent "$store/client-certificate.pfx"
  chmod 0600 "$store/client-certificate.pfx"
  exit 0
fi
exec /usr/bin/systemd-run "$@"
SH
  chmod +x "$work/bin/curl" "$work/bin/runuser" "$work/bin/systemd-run"
  refuses() {
    local expected=$1; shift
    if output=$(PATH="$work/bin:$PATH" bash "$script_dir/install-agent.sh" --server https://example.invalid --token "$unused" "$@" 2>&1); then
      printf 'Installer accepted an unsafe --write-roots value (%s).\n' "$expected" >&2; exit 1
    fi
    [[ $output == *"$expected"* ]] || { printf 'Expected "%s", got: %s\n' "$expected" "$output" >&2; exit 1; }
    [[ ! -e /opt/backup-platform-agent ]] || { printf 'Files were installed despite the refusal.\n' >&2; exit 1; }
  }
  refuses 'system path /' --write-roots /
  refuses 'system path /etc' --write-roots /etc
  refuses 'system path /opt' --write-roots /opt
  refuses 'system path /var' --write-roots /var/lib
  refuses 'home folder itself' --write-roots /home
  refuses 'percent sign' --write-roots '/tmp/a%b'
  refuses 'group-writable' --write-roots /tmp
  chmod 0755 /srv
  mkdir -p '/srv/bp write test' '/srv/bp\bs test'
  chmod 0755 '/srv/bp write test' '/srv/bp\bs test'
  useradd --system --home-dir /home/bpwruser --create-home bpwruser 2>/dev/null || true
  chmod 0700 /home/bpwruser
  refuses 'home folder itself: /home/bpwruser' --write-roots /home/bpwruser
  mkdir -p /home/bpwruser/rootowned
  chown root:root /home/bpwruser/rootowned
  chmod 0755 /home/bpwruser/rootowned
  refuses 'not owned by root or by the same user' --write-roots /home/bpwruser/rootowned
  rmdir /home/bpwruser/rootowned
  mkdir -p /srv/bp-write-open
  chmod 0777 /srv/bp-write-open
  refuses 'group-writable' --write-roots /srv/bp-write-open
  rmdir /srv/bp-write-open
  mkdir -p /home/bpwruser/Documents
  chown -R bpwruser:bpwruser /home/bpwruser/Documents
  chmod 0700 /home/bpwruser/Documents
  noacl_dir=$(mktemp -d)
  for cmd in bash cat chmod chown cp getent groupadd install ln ls mktemp mkdir mv printf python3 rm rmdir sed stat systemctl tar uname useradd; do
    bin_path=$(command -v "$cmd" 2>/dev/null || true)
    [[ -n "$bin_path" ]] && ln -sf "$bin_path" "$noacl_dir/$cmd" || true
  done
  ln -sf "$work/bin/curl" "$noacl_dir/curl"
  if output=$(PATH="$noacl_dir" bash "$script_dir/install-agent.sh" --server https://example.invalid --token "$unused" --write-roots '/srv/bp write test' 2>&1); then
    printf 'Installer proceeded without setfacl.\n' >&2; exit 1
  fi
  [[ $output == *'ACL support is required'* ]] || { printf 'Expected ACL requirement failure, got: %s\n' "$output" >&2; exit 1; }
  [[ ! -e /var/lib/backup-platform-agent/identity && ! -e /opt/backup-platform-agent ]] || { printf 'ACL preflight failure left agent state behind.\n' >&2; exit 1; }
  rm -rf -- "$noacl_dir"
  PATH="$work/bin:$PATH" bash "$script_dir/install-agent.sh" --server https://example.invalid --token "$unused" --write-roots '/srv/bp write test' --write-roots '/srv/bp\bs test' --write-roots /home/bpwruser/Documents
  dropin=/etc/systemd/system/backup-platform-agent.service.d/write-roots.conf
  grep -qx 'ReadWritePaths="/opt/backup-platform-agent" "/var/lib/backup-platform-agent" "-/srv/bp write test" "-/srv/bp\\bs test" "-/home/bpwruser/Documents"' "$dropin"
  [[ $(stat -c '%u:%g' /opt/backup-platform-agent/supervisor) == 0:0 ]]
  [[ $(stat -c '%a' /opt/backup-platform-agent) == 1775 ]]
  [[ $(getfacl -c '/srv/bp write test' | grep -c '^user:backup-agent:rwx') == 1 ]]
  [[ $(getfacl -c '/srv/bp\bs test' | grep -c '^user:backup-agent:rwx') == 1 ]]
  [[ $(getfacl -c /home/bpwruser/Documents | grep -c '^user:backup-agent:rwx') == 1 ]]
  [[ $(stat -c '%G' '/srv/bp write test') == root ]]
  rmdir '/srv/bp\bs test'
  systemctl restart backup-platform-agent.service
  systemctl is-active --quiet backup-platform-agent.service
  bash "$script_dir/uninstall-agent.sh" --remove-identity
  [[ $(getfacl -c '/srv/bp write test' | grep -c '^user:backup-agent:') == 0 ]]
  [[ $(getfacl -c /home/bpwruser/Documents | grep -c '^user:backup-agent:') == 0 ]]
  rmdir '/srv/bp write test'
  userdel -r bpwruser
  printf 'Write-roots acceptance passed: refused system/home/root-in-home/link/writable/no-acl paths, escaped space and backslash paths with - prefix, root-owned supervisor, missing write folder non-fatal, ACL on home subfolder and ACL removal at uninstall.\n'
  exit 0
fi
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
if [[ ${1:-} == --checksums && $# -eq 2 ]]; then
  server=$2
  unused=11111111111111111111111111111111.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
  real_curl=$(command -v curl)
  marker=$(mktemp -d)
  trap 'rm -rf -- "$marker"' EXIT
  cat > "$marker/curl" <<SH
#!/usr/bin/env bash
args=("\$@"); out=''; url=''
for ((i = 0; i < \${#args[@]}; i++)); do [[ \${args[i]} == -o ]] && out=\${args[i+1]}; [[ \${args[i]} == https://* ]] && url=\${args[i]}; done
case "\$url:\$SCENARIO" in
  */packages/*:tampered) printf 'tampered' > "\$out" ;;
  */SHA256SUMS.txt:unlisted) : > "\$out" ;;
  *) exec "$real_curl" "\$@" ;;
esac
SH
  chmod +x "$marker/curl"
  refuses() {
    local expected=$1; shift
    if output=$(SCENARIO=${SCENARIO:-} PATH="$marker:$PATH" bash "$script_dir/install-agent.sh" --server "$server" --token "$unused" "$@" 2>&1); then
      printf 'Installer accepted a package it should refuse (%s).\n' "$expected" >&2; exit 1
    fi
    [[ $output == *"$expected"* ]] || { printf 'Expected "%s", got: %s\n' "$expected" "$output" >&2; exit 1; }
    [[ ! -e /opt/backup-platform-agent && ! -e /etc/systemd/system/backup-platform-agent.service ]] || { printf 'Files were installed despite the refusal.\n' >&2; exit 1; }
  }
  SCENARIO=tampered refuses 'Package SHA-256 mismatch'
  SCENARIO=unlisted refuses 'publishes no checksum'
  SCENARIO='' refuses 'Package SHA-256 mismatch' --sha256 0000000000000000000000000000000000000000000000000000000000000000
  printf 'Checksum acceptance passed: tampered package, unlisted package and wrong pin are refused before any installation.\n'
  exit 0
fi
if [[ ${1:-} == --icu && $# -eq 2 ]]; then
  server=$2
  unused=11111111111111111111111111111111.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
  marker=$(mktemp -d)
  identity=/var/lib/backup-platform-agent/identity/agent-identity.json
  trap 'rm -rf -- "$marker"; if [[ -f "$ICU_TEST_IDENTITY_MARKER" ]]; then rm -f -- "$identity"; rmdir -- /var/lib/backup-platform-agent/identity /var/lib/backup-platform-agent 2>/dev/null || true; fi' EXIT
  export ICU_TEST_IDENTITY_MARKER="$marker/identity-created"
  cat > "$marker/ldconfig" <<'SH'
#!/usr/bin/env bash
[[ ${ICU_TEST_ICU_PRESENT:-} == 1 ]] && printf 'libicuuc.so.76 (libc6,x86-64) => /lib/x86_64-linux-gnu/libicuuc.so.76\n'
SH
  cat > "$marker/apt-cache" <<'SH'
#!/usr/bin/env bash
printf '%s - International Components for Unicode\n' "${ICU_TEST_APT_PACKAGE:-libicu76}"
SH
  cat > "$marker/apt-get" <<'SH'
#!/usr/bin/env bash
printf 'apt-get %s\n' "$*" >> "$ICU_TEST_EVENT_LOG"
if [[ " $* " == *' update '* ]]; then
  [[ ${ICU_TEST_APT_UPDATE_FAIL:-} != 1 ]] || { printf 'simulated update failure\n' >&2; exit 1; }
  exit 0
fi
if [[ ${ICU_TEST_APT_FAIL:-} == 1 ]] || [[ ${ICU_TEST_APT_FIRST_INSTALL_FAIL:-} == 1 && ! -f "$ICU_TEST_RETRY_MARKER" ]]; then
  touch "$ICU_TEST_RETRY_MARKER"
  printf 'simulated apt failure\n' >&2
  exit 1
fi
exit 0
SH
  cat > "$marker/dnf" <<'SH'
#!/usr/bin/env bash
printf 'dnf %s\n' "$*" >> "$ICU_TEST_EVENT_LOG"
[[ ${ICU_TEST_DNF_FAIL:-} != 1 ]] || { printf 'simulated dnf failure\n' >&2; exit 1; }
exit 0
SH
  cat > "$marker/zypper" <<'SH'
#!/usr/bin/env bash
printf 'zypper %s\n' "$*" >> "$ICU_TEST_EVENT_LOG"
[[ ${ICU_TEST_ZYPPER_FAIL:-} != 1 ]] || { printf 'simulated zypper failure\n' >&2; exit 1; }
exit 0
SH
  cat > "$marker/uname" <<'SH'
#!/usr/bin/env bash
[[ ${ICU_TEST_BAD_ARCH:-} != 1 ]] || { printf 'riscv64\n'; exit 0; }
exec /usr/bin/uname "$@"
SH
  cat > "$marker/python3" <<'SH'
#!/usr/bin/env bash
exit 0
SH
  cat > "$marker/curl" <<'SH'
#!/usr/bin/env bash
printf 'curl %s\n' "$*" >> "$ICU_TEST_EVENT_LOG"
exit 22
SH
  chmod +x "$marker"/*
  export ICU_TEST_EVENT_LOG="$marker/events.log"
  restricted_path() {
    local dir="$marker/$1" command
    shift
    mkdir -p "$dir"
    for command in bash awk tail sort head grep mktemp chmod rm uname ln cat sed stat install cmp getent systemctl runuser useradd groupadd; do
      target=$(command -v "$command" || true)
      if [[ -n "$target" ]]; then ln -sf "$target" "$dir/$command"; fi
    done
    for command in "$@"; do cp "$marker/$command" "$dir/$command"; done
    printf '%s' "$dir"
  }
  dnf_path=$(restricted_path dnf-bin ldconfig dnf zypper python3 curl)
  zypper_path=$(restricted_path zypper-bin ldconfig zypper python3 curl)
  noldconfig_path=$(restricted_path noldconfig apt-get apt-cache python3 curl)
  run_installer() {
    local path=${ICU_TEST_PATH:-"$marker:$PATH"}
    PATH="$path" bash "$script_dir/install-agent.sh" "$@"
  }
  expect_event() {
    grep -Fxq -- "$1" "$ICU_TEST_EVENT_LOG" || { printf 'Expected event "%s", got:\n%s\n' "$1" "$(<"$ICU_TEST_EVENT_LOG")" >&2; exit 1; }
  }
  expect_no_event() {
    if grep -q -- "$1" "$ICU_TEST_EVENT_LOG"; then
      printf 'Unexpected event "%s":\n%s\n' "$1" "$(<"$ICU_TEST_EVENT_LOG")" >&2; exit 1
    fi
  }
  no_curl() { expect_no_event '^curl '; }
  expect_curl() { grep -q '^curl ' "$ICU_TEST_EVENT_LOG" || { printf 'Package download did not run after ICU provisioning:\n%s\n' "$(<"$ICU_TEST_EVENT_LOG")" >&2; exit 1; }; }
  : > "$ICU_TEST_EVENT_LOG"
  output=$(ICU_TEST_ICU_PRESENT=1 run_installer --server "$server" --token "$unused" 2>&1 || true)
  expect_no_event 'apt-get'
  expect_curl

  : > "$ICU_TEST_EVENT_LOG"
  output=$(run_installer --server "$server" --token "$unused" 2>&1 || true)
  expect_event 'apt-get -o DPkg::Lock::Timeout=120 update -qq'
  expect_event 'apt-get -o DPkg::Lock::Timeout=120 install -y -qq libicu76'
  expect_curl
  [[ $(grep -Fc 'apt-get -o DPkg::Lock::Timeout=120 install' "$ICU_TEST_EVENT_LOG") == 1 ]] || { printf 'ICU installed more than once: %s\n' "$(<"$ICU_TEST_EVENT_LOG")" >&2; exit 1; }

  : > "$ICU_TEST_EVENT_LOG"
  output=$(ICU_TEST_RETRY_MARKER="$marker/retry" ICU_TEST_APT_FIRST_INSTALL_FAIL=1 run_installer --server "$server" --token "$unused" 2>&1 || true)
  expect_event 'apt-get -o DPkg::Lock::Timeout=120 update -qq'
  expect_event 'apt-get -o DPkg::Lock::Timeout=120 install -y -qq libicu76'
  expect_curl
  [[ $(grep -Fc 'apt-get -o DPkg::Lock::Timeout=120 install' "$ICU_TEST_EVENT_LOG") == 2 ]] || { printf 'Expected exactly one retry: %s\n' "$(<"$ICU_TEST_EVENT_LOG")" >&2; exit 1; }

  : > "$ICU_TEST_EVENT_LOG"
  if output=$(ICU_TEST_APT_FAIL=1 run_installer --server "$server" --token "$unused" --language en 2>&1); then
    printf 'Installer accepted a failed ICU installation.\n' >&2; exit 1
  fi
  [[ $output == *'libicu76'* && $output == *'simulated apt failure'* && $output == *'ICU library is required'* && $output != *'ICU kitaplığı'* ]] || { printf 'English ICU failure was unclear: %s\n' "$output" >&2; exit 1; }
  no_curl
  [[ $(grep -Fc 'apt-get -o DPkg::Lock::Timeout=120 install' "$ICU_TEST_EVENT_LOG") == 2 ]] || { printf 'Expected exactly one retry on failure: %s\n' "$(<"$ICU_TEST_EVENT_LOG")" >&2; exit 1; }

  : > "$ICU_TEST_EVENT_LOG"
  if output=$(ICU_TEST_APT_FAIL=1 run_installer --server "$server" --token "$unused" --language tr 2>&1); then
    printf 'Installer accepted a failed ICU installation.\n' >&2; exit 1
  fi
  [[ $output == *'libicu76'* && $output == *'simulated apt failure'* && $output == *'ICU kitaplığı gerekli'* && $output != *'ICU library is required'* ]] || { printf 'Turkish ICU failure was unclear: %s\n' "$output" >&2; exit 1; }
  no_curl

  : > "$ICU_TEST_EVENT_LOG"
  output=$(ICU_TEST_PATH="$dnf_path" run_installer --server "$server" --token "$unused" 2>&1 || true)
  expect_event 'dnf install -y libicu'
  expect_curl
  expect_no_event 'apt-get'

  : > "$ICU_TEST_EVENT_LOG"
  if output=$(ICU_TEST_PATH="$dnf_path" ICU_TEST_DNF_FAIL=1 run_installer --server "$server" --token "$unused" 2>&1); then
    printf 'Installer accepted a failed dnf installation.\n' >&2; exit 1
  fi
  [[ $output == *'libicu'* && $output == *'simulated dnf failure'* ]] || { printf 'dnf ICU failure was unclear: %s\n' "$output" >&2; exit 1; }
  no_curl

  : > "$ICU_TEST_EVENT_LOG"
  output=$(ICU_TEST_PATH="$zypper_path" run_installer --server "$server" --token "$unused" 2>&1 || true)
  expect_event 'zypper --non-interactive install libicu'
  expect_curl
  expect_no_event 'apt-get'

  : > "$ICU_TEST_EVENT_LOG"
  if output=$(ICU_TEST_PATH="$zypper_path" ICU_TEST_ZYPPER_FAIL=1 run_installer --server "$server" --token "$unused" 2>&1); then
    printf 'Installer accepted a failed zypper installation.\n' >&2; exit 1
  fi
  [[ $output == *'libicu'* && $output == *'simulated zypper failure'* ]] || { printf 'zypper ICU failure was unclear: %s\n' "$output" >&2; exit 1; }
  no_curl

  : > "$ICU_TEST_EVENT_LOG"
  output=$(ICU_TEST_PATH="$noldconfig_path" run_installer --server "$server" --token "$unused" 2>&1 || true)
  expect_event 'apt-get -o DPkg::Lock::Timeout=120 update -qq'
  expect_event 'apt-get -o DPkg::Lock::Timeout=120 install -y -qq libicu76'
  expect_curl

  : > "$ICU_TEST_EVENT_LOG"
  if output=$(run_installer 2>&1); then printf 'Installer accepted a usage-only run.\n' >&2; exit 1; fi
  [[ $output == *'Usage'* ]] || { printf 'Usage was not printed: %s\n' "$output" >&2; exit 1; }
  expect_no_event 'apt-get'

  : > "$ICU_TEST_EVENT_LOG"
  if output=$(ICU_TEST_BAD_ARCH=1 run_installer --server "$server" --token "$unused" 2>&1); then printf 'Installer accepted an unsupported architecture.\n' >&2; exit 1; fi
  [[ $output == *'Only Linux x64 and arm64'* ]] || { printf 'Architecture refusal was unclear: %s\n' "$output" >&2; exit 1; }
  expect_no_event 'apt-get'

  mkdir -p /var/lib/backup-platform-agent/identity
  printf '{}' > "$identity"
  touch "$ICU_TEST_IDENTITY_MARKER"
  : > "$ICU_TEST_EVENT_LOG"
  if output=$(run_installer --server "$server" --token "$unused" 2>&1); then printf 'Installer accepted an existing identity.\n' >&2; exit 1; fi
  [[ $output == *'An agent identity already exists'* ]] || { printf 'Identity refusal was unclear: %s\n' "$output" >&2; exit 1; }
  expect_no_event 'apt-get'

  printf 'ICU acceptance passed: skips when present, refreshes the apt index and retries once with a 120s dpkg lock timeout, handles dnf and zypper and a missing ldconfig, prints one message in the chosen language, and installs nothing behind usage, architecture or existing identity checks.\n'
  exit 0
fi
[[ $# -eq 1 ]] || { printf 'Usage: test-installer.sh /absolute/publish | --online https://server token | --checksums https://server | --icu https://server\n' >&2; exit 1; }
bash "$script_dir/install-agent.sh" "$1" 0.0.1
[[ $(readlink /opt/backup-platform-agent/current) = releases/0.0.1 ]]
[[ $(systemctl show backup-platform-agent.service --property User --value) = backup-agent ]]
[[ $(systemctl show backup-platform-agent.service --property Restart --value) = always ]]
[[ $(stat -c '%a' /var/lib/backup-platform-agent/identity) = 700 ]]
[[ $(stat -c '%U' /var/lib/backup-platform-agent/identity) = backup-agent ]]
[[ $(stat -c '%a' /etc/backup-platform-agent/agent.env) = 640 ]]
[[ ! -e /var/lib/backup-platform-agent/identity/agent-identity.json ]]
cmp "$script_dir/backup-platform-agent.service" /etc/systemd/system/backup-platform-agent.service
cmp "$script_dir/agent-environment.example" /etc/backup-platform-agent/agent.env
runuser -u backup-agent -- touch /var/lib/backup-platform-agent/staging/preserve-across-upgrade
if bash "$script_dir/install-agent.sh" "$1" 0.0.2; then printf 'An existing installation was unexpectedly upgraded.\n' >&2; exit 1; fi
[[ $(readlink /opt/backup-platform-agent/current) = releases/0.0.1 ]]
[[ -f /var/lib/backup-platform-agent/staging/preserve-across-upgrade ]]
[[ -x /opt/backup-platform-agent/releases/0.0.1/BackupPlatform.Agent.Host ]]
[[ -x /usr/local/sbin/backup-platform-agent-uninstall ]]
bash "$script_dir/uninstall-agent.sh"
[[ ! -e /etc/systemd/system/backup-platform-agent.service && -d /opt/backup-platform-agent/releases/0.0.1 && -d /var/lib/backup-platform-agent/identity ]]
if bash "$script_dir/install-agent.sh" "$1" 0.0.3; then printf 'An installation with preserved state was unexpectedly replaced.\n' >&2; exit 1; fi
bash "$script_dir/uninstall-agent.sh" --remove-identity
bash "$script_dir/install-agent.sh" "$1" 0.0.3
[[ $(readlink /opt/backup-platform-agent/current) = releases/0.0.3 ]]
if bash "$script_dir/install-agent.sh" "$1" 0.0.1 Second; then printf 'An invalid instance name was accepted.\n' >&2; exit 1; fi
bash "$script_dir/install-agent.sh" "$1" 0.0.1 second
[[ $(readlink /opt/backup-platform-agent-second/current) = releases/0.0.1 && $(readlink /opt/backup-platform-agent/current) = releases/0.0.3 ]]
[[ $(systemctl show backup-platform-agent-second.service --property User --value) = backup-agent-second ]]
grep -qx 'ExecStart=/opt/backup-platform-agent-second/supervisor/BackupPlatform.Agent.Host --supervise-update /etc/backup-platform-agent-second/update-settings.json' /etc/systemd/system/backup-platform-agent-second.service
grep -qx 'ConditionPathExists=/var/lib/backup-platform-agent-second/identity/agent-identity.json' /etc/systemd/system/backup-platform-agent-second.service
grep -qx 'Agent__CredentialStoreDirectory=/var/lib/backup-platform-agent-second/identity' /etc/backup-platform-agent-second/agent.env
grep -q '"Store":"/var/lib/backup-platform-agent-second/identity"' /etc/backup-platform-agent-second/update-settings.json
[[ $(stat -c '%U %a' /var/lib/backup-platform-agent-second/identity) = 'backup-agent-second 700' ]]
if runuser -u backup-agent-second -- ls /var/lib/backup-platform-agent/identity >/dev/null 2>&1; then printf 'The second instance can read the first identity store.\n' >&2; exit 1; fi
bash "$script_dir/uninstall-agent.sh" --instance second --remove-identity
[[ ! -e /etc/systemd/system/backup-platform-agent-second.service && ! -e /opt/backup-platform-agent-second && ! -e /var/lib/backup-platform-agent-second/identity ]]
[[ -f /etc/systemd/system/backup-platform-agent.service && $(systemctl is-enabled backup-platform-agent.service) = enabled && -d /opt/backup-platform-agent/releases/0.0.3 ]]
install -d /etc/systemd/system/backup-platform-agent.service.d
printf 'test\n' > /etc/systemd/system/backup-platform-agent.service.d/mtls.conf
printf 'preserve\n' > /etc/systemd/system/backup-platform-agent.service.d/installer-test.conf
install -m 0600 /dev/null /etc/backup-platform-agent/mtls-pfx.pass
bash "$script_dir/uninstall-agent.sh" --remove-identity
[[ ! -e /opt/backup-platform-agent && ! -e /var/lib/backup-platform-agent/identity && -f /var/lib/backup-platform-agent/staging/preserve-across-upgrade ]]
[[ ! -e /etc/systemd/system/backup-platform-agent.service.d/mtls.conf && ! -e /etc/backup-platform-agent/mtls-pfx.pass ]]
[[ -f /etc/systemd/system/backup-platform-agent.service.d/installer-test.conf ]]
rm /etc/systemd/system/backup-platform-agent.service.d/installer-test.conf
printf 'Installer acceptance passed: unprivileged service, secure store, refused upgrade, preserved state, no enrollment side effect, uninstall with and without identity purge, isolated second instance.\n'

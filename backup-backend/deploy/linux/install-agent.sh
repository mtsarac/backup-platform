#!/usr/bin/env bash
# The one Linux installer. Run as root.
#   install-agent.sh /absolute/published-agent version                    install a local build, no enrollment
#   install-agent.sh --server https://host --token T [--name N] [--language tr|en] [--sha256 HEX]
#                                                                         download the package for this CPU, verify its SHA-256, install, enroll, start
# Layout: /opt/backup-platform-agent/{releases/<version>,current,supervisor}, state /var/lib/backup-platform-agent, config /etc/backup-platform-agent.
set -euo pipefail
umask 077
SERVER='' TOKEN='' AGENT_NAME='' LANGUAGE=en WORK='' PIN=''
text() { if [[ "$LANGUAGE" == tr ]]; then printf '%s' "$2"; else printf '%s' "$1"; fi; }
fail() { text "$1" "${2:-$1}" >&2; printf '\n' >&2; exit 1; }
cleanup() { unset TOKEN BACKUP_AGENT_ENROLLMENT_TOKEN; [[ -z "$WORK" ]] || rm -rf -- "$WORK"; }
trap cleanup EXIT
provision_mtls() {
  local password=/etc/backup-platform-agent/mtls-pfx.pass
  local certificate=/var/lib/backup-platform-agent/identity/client-certificate.pfx
  local dropin_dir=/etc/systemd/system/backup-platform-agent.service.d
  local dropin="$dropin_dir/mtls.conf"
  local settings='[Service]
LoadCredential=mtls-pfx-password:/etc/backup-platform-agent/mtls-pfx.pass
Environment=AGENT_MTLS_CERTIFICATE_PATH=/var/lib/backup-platform-agent/identity/client-certificate.pfx
Environment=AGENT_MTLS_CERTIFICATE_PASSWORD_FILE=%d/mtls-pfx-password'
  [[ ! -L /etc/backup-platform-agent && ! -L "$password" && ! -L "$certificate" && ! -L "$dropin_dir" && ! -L "$dropin" ]] || fail 'Unsafe mTLS configuration path.' 'Guvenli olmayan mTLS yapilandirma yolu.'
  command -v systemd-run >/dev/null || fail 'systemd-run is required for mTLS enrollment.' 'mTLS kaydi icin systemd-run gerekir.'
  if [[ -e "$dropin" ]]; then
    printf '%s\n' "$settings" | cmp -s - "$dropin" || fail 'An existing mTLS service override differs; nothing was replaced.' 'Mevcut mTLS hizmet ayari farkli; hicbir sey degistirilmedi.'
  fi
  if [[ ! -e "$password" ]]; then
    [[ ! -e "$certificate" ]] || fail 'The existing certificate password is missing; nothing was replaced.' 'Mevcut sertifika parolasi eksik; hicbir sey degistirilmedi.'
    python3 - "$password" <<'PY' || fail 'Could not create the mTLS password.' 'mTLS parolasi olusturulamadi.'
import base64, os, sys
fd = os.open(sys.argv[1], os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
with os.fdopen(fd, 'wb') as f:
    f.write(base64.b64encode(os.urandom(32)))
PY
  fi
  [[ -f "$password" && $(stat -c '%u:%a' "$password") == 0:600 ]] || fail 'The mTLS password must be a root-owned 0600 file.' 'mTLS parolasi root sahipli ve 0600 izinli olmalidir.'
  if [[ ! -e "$certificate" ]]; then
    if systemctl is-active --quiet backup-platform-agent.service; then systemctl stop backup-platform-agent.service; fi
    if ! systemd-run --wait --pipe --collect -p User=backup-agent -p Group=backup-agent \
      -p "LoadCredential=mtls-pfx-password:$password" /bin/sh -c \
      'export AGENT_MTLS_CERTIFICATE_PASSWORD_FILE="$CREDENTIALS_DIRECTORY/mtls-pfx-password"; exec /opt/backup-platform-agent/current/BackupPlatform.Agent.Host certificate enroll /var/lib/backup-platform-agent/identity' >/dev/null 2>&1; then
      fail 'mTLS certificate enrollment failed; the identity was preserved. Check issuer configuration and rerun the installer.' 'mTLS sertifika kaydi basarisiz; kimlik korundu. Sertifika yetkilisini denetleyip kurulumu yeniden calistirin.'
    fi
  fi
  [[ -f "$certificate" && ! -L "$certificate" ]] || fail 'mTLS certificate was not created.' 'mTLS sertifikasi olusturulamadi.'
  install -d -m 0755 -o root -g root "$dropin_dir"
  if [[ ! -e "$dropin" ]]; then
    printf '%s\n' "$settings" > "$dropin"
    chmod 0644 "$dropin"
  fi
  systemctl daemon-reload
}
if [[ ${1:-} == --* ]]; then
  while (( $# )); do
    case "$1" in
      --server|--token|--name|--language|--sha256)
        (( $# >= 2 )) && [[ "$2" != --* ]] || fail 'Missing option value.' 'Parametre degeri eksik.'
        case "$1" in --server) SERVER=$2 ;; --token) TOKEN=$2 ;; --name) AGENT_NAME=$2 ;; --language) LANGUAGE=$2 ;; --sha256) PIN=${2,,} ;; esac
        shift 2 ;;
      *) fail 'Unknown installer option.' 'Bilinmeyen kurulum parametresi.' ;;
    esac
  done
  [[ "$LANGUAGE" == en || "$LANGUAGE" == tr ]] || fail 'Language must be tr or en.' 'Dil tr veya en olmalidir.'
  [[ -z "$PIN" || "$PIN" =~ ^[0-9a-f]{64}$ ]] || fail 'The --sha256 value must be 64 hexadecimal characters.' '--sha256 degeri 64 onaltilik karakter olmalidir.'
  AGENT_NAME=${AGENT_NAME:-$(uname -n)}
  [[ -n "$SERVER" && -n "$TOKEN" ]] || fail 'Server and enrollment token are required; the installer never prompts.' 'Sunucu ve kayit anahtari zorunludur; kurulum soru sormaz.'
  [[ "$TOKEN" =~ ^[[:xdigit:]]{32}\.[A-Za-z0-9_-]{43}$ && "$TOKEN" != 00000000000000000000000000000000.* ]] || fail 'Invalid enrollment token.' 'Kayit anahtari gecersiz.'
  [[ ${#AGENT_NAME} -le 255 && "$AGENT_NAME" =~ [^[:space:]] && ! "$AGENT_NAME" =~ [[:cntrl:]] ]] || fail 'Agent name must contain 1-255 characters without control characters.' 'Ajan adi denetim karakteri icermeyen 1-255 karakter olmalidir.'
  for command in python3 curl; do command -v "$command" >/dev/null || fail 'python3 and curl are required.' 'python3 ve curl gerekir.'; done
  python3 - "$SERVER" <<'PY' || fail 'Invalid HTTPS server address. Use HTTPS without credentials, query or fragment.' 'HTTPS sunucu adresi gecersiz. Kimlik bilgisi, sorgu veya parca kullanmayin.'
import sys, urllib.parse
value = sys.argv[1]
uri = urllib.parse.urlsplit(value)
bad = uri.scheme != 'https' or not uri.hostname or '@' in uri.netloc or any(c in value for c in '?#\\"') or any(c.isspace() or ord(c) < 32 for c in value)
sys.exit(1 if bad or (uri.port is not None and not 1 <= uri.port <= 65535) else 0)
PY
  SERVER=${SERVER%/}
  (( EUID == 0 )) || fail 'Run this installer as root (sudo bash).' 'Kurulumu root yetkisiyle calistirin (sudo bash).'
  case $(uname -m) in x86_64) arch=x64 ;; aarch64|arm64) arch=arm64 ;; *) fail 'Only Linux x64 and arm64 are supported.' 'Yalnizca Linux x64 ve arm64 desteklenir.' ;; esac
  [[ ! -e /etc/systemd/system/backup-agent.service && ! -e /opt/backup-agent ]] || fail 'A legacy install.sh agent (backup-agent.service, /opt/backup-agent) was found. Remove it first: systemctl disable --now backup-agent; rm -rf /opt/backup-agent /var/lib/backup-agent /etc/systemd/system/backup-agent.service' 'Eski install.sh ajani bulundu. Once kaldirin: systemctl disable --now backup-agent; rm -rf /opt/backup-agent /var/lib/backup-agent /etc/systemd/system/backup-agent.service'
  identity=/var/lib/backup-platform-agent/identity/agent-identity.json
  if [[ -e "$identity" || -L "$identity" ]]; then
    [[ -f "$identity" && ! -L "$identity" ]] || fail 'The existing identity is invalid; nothing was changed.' 'Mevcut kimlik gecersiz; hicbir sey degistirilmedi.'
    if python3 - "$identity" "$SERVER" <<'PY'
import json, re, sys, urllib.parse, uuid
def uri(value):
    p = urllib.parse.urlsplit(value)
    if p.scheme != 'https' or not p.hostname or p.username or p.password or p.query or p.fragment:
        raise ValueError()
    return (p.hostname.lower(), p.port or 443, p.path.rstrip('/'))
def guid(value):
    return uuid.UUID(value).int != 0
def credential(value):
    return (isinstance(value, dict) and guid(value['CredentialId'])
            and isinstance(value['Secret'], str) and re.fullmatch(r'[A-Za-z0-9_-]{43}', value['Secret'])
            and type(value['Generation']) is int and value['Generation'] > 0)
try:
    with open(sys.argv[1], encoding='utf-8') as f: identity = json.load(f)
    if (identity['Version'] != 1 or not guid(identity['AgentId']) or not guid(identity['InstallationId'])
            or not credential(identity['Current']) or (identity.get('Pending') is not None
            and (not credential(identity['Pending']) or identity['Pending']['Generation'] != identity['Current']['Generation'] + 1))):
        raise ValueError()
    sys.exit(0 if uri(identity['ServerUri']) == uri(sys.argv[2]) else 2)
except (OSError, ValueError, KeyError, TypeError, AttributeError):
    sys.exit(1)
PY
    then
      [[ -x /opt/backup-platform-agent/current/BackupPlatform.Agent.Host && -f /etc/systemd/system/backup-platform-agent.service ]] || fail 'The existing agent installation is incomplete; nothing was changed.' 'Mevcut ajan kurulumu eksik; hicbir sey degistirilmedi.'
      provision_mtls
      systemctl restart backup-platform-agent.service
      systemctl is-active --quiet backup-platform-agent.service || fail 'The service did not start; see journalctl -u backup-platform-agent.' 'Hizmet baslamadi; journalctl -u backup-platform-agent komutuna bakin.'
      text 'Existing agent verified and service started; enrollment token was not used.' 'Mevcut ajan dogrulandi ve hizmet baslatildi; kayit anahtari kullanilmadi.'; printf '\n'
      exit 0
    else
      status=$?
      if [[ "$status" == 2 ]]; then
        fail 'The existing agent belongs to a different server; nothing was changed.' 'Mevcut ajan farkli bir sunucuya ait; hicbir sey degistirilmedi.'
      fi
      fail 'The existing identity is invalid; nothing was changed.' 'Mevcut kimlik gecersiz; hicbir sey degistirilmedi.'
    fi
  fi
  WORK=$(mktemp -d /tmp/backup-agent-install.XXXXXXXX)
  # The unprivileged backup-agent account copies the payload from here.
  chmod 755 "$WORK"; umask 022
  text 'Downloading and validating the agent package...' 'Ajan paketi indiriliyor ve dogrulaniyor...'; printf '\n'
  curl --fail --silent --proto '=https' --tlsv1.2 --max-redirs 0 "$SERVER/api/agent-dist/packages/linux-$arch" -o "$WORK/agent.tar.gz" || fail 'Package download failed; verify HTTPS trust and package availability.' 'Paket indirilemedi; HTTPS guvenini ve paket kullanilabilirligini denetleyin.'
  # Without --sha256 the expected hash comes from the same server, so this detects corruption and mismatches but cannot authenticate a compromised server.
  # Pin the hash from the release SHA256SUMS.txt (--sha256) to authenticate the package independently. TLS validation is never relaxed.
  expected=$PIN
  if [[ -z "$expected" ]]; then
    curl --fail --silent --proto '=https' --tlsv1.2 --max-redirs 0 "$SERVER/api/agent-dist/SHA256SUMS.txt" -o "$WORK/SHA256SUMS.txt" || fail 'Checksum list download failed; nothing was installed.' 'Saglama toplami listesi indirilemedi; kurulum yapilmadi.'
    expected=$(python3 - "$WORK/SHA256SUMS.txt" "backup-agent-linux-$arch.tar.gz" <<'PY' || true
import re, sys
hits = []
for line in open(sys.argv[1], encoding='utf-8').read().splitlines():
    match = re.fullmatch(r'([0-9a-f]{64})  (\S+)', line)
    if match and match.group(2) == sys.argv[2]:
        hits.append(match.group(1))
print(hits[0] if len(hits) == 1 else '')
PY
)
    [[ "$expected" =~ ^[0-9a-f]{64}$ ]] || fail 'The server publishes no checksum for this package; nothing was installed.' 'Sunucu bu paket icin saglama toplami yayinlamiyor; kurulum yapilmadi.'
  fi
  actual=$(python3 -c 'import hashlib, sys; print(hashlib.sha256(open(sys.argv[1], "rb").read()).hexdigest())' "$WORK/agent.tar.gz")
  [[ "$actual" == "$expected" ]] || fail 'Package SHA-256 mismatch; nothing was installed.' 'Paket SHA-256 degeri eslesmiyor; kurulum yapilmadi.'
  # Accept only the official release layout, regular files and directories. Never follow archive links.
  python3 - "$WORK" "$arch" <<'PY' || fail 'The package is invalid or unsafe; nothing was installed.' 'Paket gecersiz veya guvensiz; kurulum yapilmadi.'
import pathlib, re, shutil, sys, tarfile
work, arch = pathlib.Path(sys.argv[1]), sys.argv[2]
with tarfile.open(work / 'agent.tar.gz', 'r:gz') as archive:
    members = archive.getmembers()
    roots, seen = set(), set()
    for item in members:
        path = pathlib.PurePosixPath(item.name)
        if path.is_absolute() or '..' in path.parts or not path.parts or '\\' in item.name or not (item.isfile() or item.isdir()):
            raise ValueError('Unsafe archive entry')
        if path in seen: raise ValueError('Duplicate archive entry')
        seen.add(path)
        roots.add(path.parts[0])
    if len(roots) != 1: raise ValueError('Expected one archive root')
    root = roots.pop()
    match = re.fullmatch(rf'backup-agent-linux-{arch}-(\d+\.\d+\.\d+)', root)
    if not match: raise ValueError('Invalid archive root')
    files = {m.name for m in members if m.isfile()}
    for required in ('bin/BackupPlatform.Agent.Host', 'install/install-agent.sh', 'install/backup-platform-agent.service', 'install/agent-environment.example'):
        if f'{root}/{required}' not in files: raise ValueError('Missing ' + required)
    destination = work / 'package'
    destination.mkdir()
    for item in members:
        target = destination / item.name
        if item.isdir(): target.mkdir(parents=True, exist_ok=True)
        else:
            target.parent.mkdir(parents=True, exist_ok=True)
            with archive.extractfile(item) as source, target.open('xb') as output: shutil.copyfileobj(source, output)
            target.chmod(0o755 if item.mode & 0o111 else 0o644)
    (work / 'root').write_text(root)
    (work / 'version').write_text(match.group(1))
PY
  root=$(<"$WORK/root")
  export BACKUP_AGENT_ENROLLMENT_TOKEN="$TOKEN"
  unset TOKEN
  # The downloaded copy of this script is the one that matches the package; run it for the local install, then enroll.
  bash "$WORK/package/$root/install/install-agent.sh" "$WORK/package/$root/bin" "$(<"$WORK/version")"
  if ! runuser --user backup-agent --preserve-environment -- /opt/backup-platform-agent/current/BackupPlatform.Agent.Host enroll --server "$SERVER" --store-directory /var/lib/backup-platform-agent/identity --name "$AGENT_NAME" --non-interactive >"$WORK/enroll.log" 2>&1; then
    fail 'Enrollment failed. The enrollment key is single-use and may be consumed: create a new key in the web UI and run the command again.' 'Kayit basarisiz. Kayit anahtari tek kullanimliktir ve harcanmis olabilir: arayuzden yeni bir anahtar uretin ve komutu yeniden calistirin.'
  fi
  unset BACKUP_AGENT_ENROLLMENT_TOKEN
  provision_mtls
  systemctl start backup-platform-agent.service
  systemctl is-active --quiet backup-platform-agent.service || fail 'The service did not start; see journalctl -u backup-platform-agent.' 'Hizmet baslamadi; journalctl -u backup-platform-agent komutuna bakin.'
  text 'Agent installed; the service is active. Confirm Online in Agents after the heartbeat.' 'Ajan kuruldu; hizmet etkin. Yasam sinyalinden sonra Ajanlar sayfasinda cevrimici durumunu dogrulayin.'; printf '\n'
  exit 0
fi
(( EUID == 0 )) || fail 'Run this installer as root (sudo bash).' 'Kurulumu root yetkisiyle calistirin (sudo bash).'
if [[ $# -ne 2 ]]; then
  printf 'Usage (root): bash install-agent.sh /absolute/published-agent version | --server https://host --token T [--name N] [--language tr|en]\n' >&2
  exit 1
fi
payload=$1
version=$2
[[ "$payload" = /* && -x "$payload/BackupPlatform.Agent.Host" ]] || { printf 'A published Linux agent directory is required.\n' >&2; exit 1; }
[[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){0,2}$ ]] || { printf 'Use a canonical numeric release version.\n' >&2; exit 1; }
command -v systemctl >/dev/null
command -v runuser >/dev/null
if ! getent group backup-agent >/dev/null; then groupadd --system backup-agent; fi
if ! getent passwd backup-agent >/dev/null; then
  useradd --system --gid backup-agent --home-dir /var/lib/backup-platform-agent --shell /usr/sbin/nologin backup-agent
fi
base=/opt/backup-platform-agent
release="$base/releases/$version"
[[ ! -L "$base" && ! -L "$base/releases" && ! -e "$release" && ! -L "$release" ]] || { printf 'Release already exists or installation root is unsafe; no files changed.\n' >&2; exit 1; }
script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
install -d -m 0755 -o backup-agent -g backup-agent "$base"
runuser -u backup-agent -- install -d -m 0755 "$base/releases"
[[ ! -L /var/lib/backup-platform-agent ]] || { printf 'Unsafe state root.\n' >&2; exit 1; }
install -d -m 0750 -o root -g backup-agent /var/lib/backup-platform-agent
for directory in identity staging backups updates; do
  [[ ! -L "/var/lib/backup-platform-agent/$directory" ]] || { printf 'Unsafe state directory.\n' >&2; exit 1; }
  install -d -m 0700 -o backup-agent -g backup-agent "/var/lib/backup-platform-agent/$directory"
done
install -d -m 0750 -o root -g backup-agent /etc/backup-platform-agent
if [[ ! -e /etc/backup-platform-agent/agent.env ]]; then
  install -m 0640 -o root -g backup-agent "$script_dir/agent-environment.example" /etc/backup-platform-agent/agent.env
fi
for configuration in "$payload"/appsettings*.json; do
  [[ -f "$configuration" ]] || continue
  name=${configuration##*/}
  [[ ! -L "$configuration" && ! -L "/etc/backup-platform-agent/$name" ]] || { printf 'Unsafe configuration path.\n' >&2; exit 1; }
  if [[ ! -e "/etc/backup-platform-agent/$name" ]]; then
    install -m 0640 -o root -g backup-agent "$configuration" "/etc/backup-platform-agent/$name"
  fi
done
if [[ ! -e /etc/backup-platform-agent/update-settings.json ]]; then
  trust='{}'
  if [[ -f "$script_dir/trusted-update-keys.json" ]]; then trust=$(<"$script_dir/trusted-update-keys.json"); fi
  printf '{"Root":"/opt/backup-platform-agent","Staging":"/var/lib/backup-platform-agent/updates","Store":"/var/lib/backup-platform-agent/identity","RuntimeConfiguration":"/etc/backup-platform-agent/appsettings.json","TrustedKeys":%s}\n' "$trust" > /etc/backup-platform-agent/update-settings.json
  chown root:backup-agent /etc/backup-platform-agent/update-settings.json
  chmod 0640 /etc/backup-platform-agent/update-settings.json
fi
if [[ ! -d "$base/supervisor" ]]; then
  install -d -m 0755 -o backup-agent -g backup-agent "$base/supervisor"
  runuser -u backup-agent -- cp -a --no-preserve=ownership -- "$payload/." "$base/supervisor/"
  runuser -u backup-agent -- chmod -R go-w "$base/supervisor"
fi
staged=$(runuser -u backup-agent -- mktemp -d "$base/releases/.install-XXXXXXXX")
trap 'runuser -u backup-agent -- rm -rf -- "$staged"' EXIT
runuser -u backup-agent -- cp -a --no-preserve=ownership -- "$payload/." "$staged/"
runuser -u backup-agent -- chmod -R go-w "$staged"
runuser -u backup-agent -- mv -T -- "$staged" "$release"
trap - EXIT
install -m 0644 -o root -g root "$script_dir/backup-platform-agent.service" /etc/systemd/system/backup-platform-agent.service
# Root-owned copy outside the agent-writable /opt tree; packages built before the uninstaller existed do not carry it.
[[ ! -f "$script_dir/uninstall-agent.sh" ]] || install -m 0755 -o root -g root "$script_dir/uninstall-agent.sh" /usr/local/sbin/backup-platform-agent-uninstall
# cp -a keeps the label of the source (user_tmp_t under /tmp), which systemd may not execute on SELinux hosts.
if command -v restorecon >/dev/null; then restorecon -RF /opt/backup-platform-agent /var/lib/backup-platform-agent /etc/backup-platform-agent /etc/systemd/system/backup-platform-agent.service; fi
if systemctl is-active --quiet backup-platform-agent.service; then systemctl stop backup-platform-agent.service; fi
next="$base/.current-$$"
runuser -u backup-agent -- ln -s -- "releases/$version" "$next"
runuser -u backup-agent -- mv -Tf -- "$next" "$base/current"
systemctl daemon-reload
systemctl enable backup-platform-agent.service
if [[ -f /var/lib/backup-platform-agent/identity/agent-identity.json ]]; then
  systemctl start backup-platform-agent.service
else
  [[ -n "${BACKUP_AGENT_ENROLLMENT_TOKEN:-}" ]] || printf 'Installed. Enroll interactively as backup-agent, then start backup-platform-agent.service. No token was requested or stored by this installer.\n'
fi

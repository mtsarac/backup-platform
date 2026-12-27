#!/usr/bin/env bash
set -euo pipefail
umask 077
SERVER='' TOKEN='' AGENT_NAME='' LANGUAGE=en WORK='' PIN='' INSTANCE='' ROOTS=() WRITE_ROOTS=() CANONICAL_WRITE_ROOTS=()
text() { if [[ "$LANGUAGE" == tr ]]; then printf '%s' "$2"; else printf '%s' "$1"; fi; }
fail() { text "$1" "${2:-$1}" >&2; printf '\n' >&2; exit 1; }
cleanup() { unset TOKEN BACKUP_AGENT_ENROLLMENT_TOKEN; [[ -z "$WORK" ]] || rm -rf -- "$WORK"; }
ensure_icu() {
  if command -v ldconfig >/dev/null 2>&1 && [[ $(ldconfig -p 2>/dev/null) == *libicuuc.so.* ]]; then
    return 0
  fi
  local package='' output='' update_output='' apt_opts=(-o DPkg::Lock::Timeout=120)
  if command -v apt-get >/dev/null 2>&1; then
    update_output=$(apt-get "${apt_opts[@]}" update -qq 2>&1 | tail -5 || true)
    package=$(apt-cache search --names-only '^libicu[0-9]+$' 2>/dev/null | awk '{print $1}' | sort -V | tail -1 || true)
    if [[ -n "$package" ]] && output=$(DEBIAN_FRONTEND=noninteractive apt-get "${apt_opts[@]}" install -y -qq "$package" 2>&1 | tail -5); then
      return 0
    fi
    update_output=$(apt-get "${apt_opts[@]}" update -qq 2>&1 | tail -5 || true)
    package=$(apt-cache search --names-only '^libicu[0-9]+$' 2>/dev/null | awk '{print $1}' | sort -V | tail -1 || true)
    if [[ -n "$package" ]] && output=$(DEBIAN_FRONTEND=noninteractive apt-get "${apt_opts[@]}" install -y -qq "$package" 2>&1 | tail -5); then
      return 0
    fi
  elif command -v dnf >/dev/null 2>&1; then
    package=libicu
    if output=$(dnf install -y "$package" 2>&1 | tail -5); then return 0; fi
  elif command -v zypper >/dev/null 2>&1; then
    package=libicu
    if output=$(zypper --non-interactive install "$package" 2>&1 | tail -5); then return 0; fi
  fi
  package=${package:-libicu}
  local reason=${output:-${update_output:-no package manager output}}
  fail "ICU library is required by the agent but is missing and installing $package failed ($reason). Install $package and rerun the command." "Ajan için ICU kitaplığı gerekli ancak eksik ve $package kurulamadı ($reason). $package paketini kurup komutu yeniden çalıştırın."
}

trap cleanup EXIT
set_names() {
  [[ -z "$INSTANCE" || "$INSTANCE" =~ ^[a-z0-9][a-z0-9-]{0,15}$ ]] || fail 'Instance must be 1-16 lowercase letters, digits or hyphens and start with a letter or digit.' 'Ornek adi 1-16 kucuk harf, rakam veya tire olmali ve harf ya da rakamla baslamalidir.'
  unit=backup-platform-agent${INSTANCE:+-$INSTANCE}
  account=backup-agent${INSTANCE:+-$INSTANCE}
  base=/opt/$unit
  state=/var/lib/$unit
  config=/etc/$unit
}
write_root_error() {
  local reason=$1 part=$2
  case "$reason" in
    chars) fail "--write-roots value may not contain a newline, control character or percent sign: $part" "--write-roots degeri satir sonu, denetim karakteri veya yuzde isareti iceremez: $part" ;;
    missing) fail "--write-roots directory does not exist or is not a directory: $part" "--write-roots dizini yok veya dizin degil: $part" ;;
    system) fail "--write-roots refuses the system path $part. Choose a folder under /srv or a user's data folder." "--write-roots sistem yolunu reddediyor: $part. /srv altinda veya bir kullanici veri klasorunde bir dizin secin." ;;
    agent) fail "--write-roots refuses the agent's own folder $part." "--write-roots ajanin kendi klasorunu reddediyor: $part." ;;
    home) fail "--write-roots refuses the home folder itself: $part. Choose a folder below it." "--write-roots ev klasorunun kendisini reddediyor: $part. Altinda bir klasor secin." ;;
    link) fail "--write-roots refuses a symbolic link in the path: $part" "--write-roots yoldaki sembolik baglantiyi reddediyor: $part" ;;
    group_write) fail "--write-roots refuses group-writable or world-writable path part $part; remove group and other write rights." "--write-roots grup veya baskalari icin yazilabilir yol bolumunu reddediyor: $part; grup ve diger yazma izinlerini kaldirin." ;;
    owner) fail "--write-roots refuses path part $part because it is not owned by root or by the same user as the home folder above it." "--write-roots yol bolumunu reddediyor: $part; root veya ustteki ev klasorunun sahibi tarafindan sahiplenilmemis." ;;
  esac
  fail "--write-roots value is not allowed: $part" "--write-roots degerine izin verilmiyor: $part"
}
canonicalize_write_roots() {
  (( ${#WRITE_ROOTS[@]} )) || { CANONICAL_WRITE_ROOTS=(); return 0; }
  local output
  if ! output=$(python3 - "${WRITE_ROOTS[@]}" <<'PY'
import os, stat, sys

system = ['/', '/etc', '/usr', '/bin', '/sbin', '/boot', '/dev', '/proc', '/sys', '/run', '/opt', '/var', '/root', '/home', '/lib', '/lib32', '/lib64', '/libx32']
agent = ['/etc/backup-platform-agent', '/opt/backup-platform-agent', '/var/lib/backup-platform-agent']

def reject(reason, part):
    print(f'ERR\t{reason}\t{part}')
    raise SystemExit(2)

result = []
for value in sys.argv[1:]:
    if any(ord(c) < 32 or c == '%' for c in value): reject('chars', value)
    if not value.startswith('/') or not os.path.isdir(value): reject('missing', value)
    real = os.path.realpath(value)
    parts = real.strip('/').split('/')
    home_owner = None
    current = ''
    for index, part in enumerate(parts):
        current += '/' + part
        is_home = index == 1 and parts[0] == 'home'
        if index == 0 and part == 'home': continue
        if not is_home and home_owner is None and (current in system or any(current.startswith(p + '/') for p in system)): reject('system', current)
        if any(current == p or current.startswith(p) and current[len(p)] in '-/' for p in agent): reject('agent', current)
        info = os.lstat(current)
        if stat.S_ISLNK(info.st_mode): reject('link', current)
        mode = stat.S_IMODE(info.st_mode)
        if mode & 0o022: reject('group_write', current)
        if is_home:
            if info.st_uid == 0: reject('owner', current)
            home_owner = info.st_uid
        elif home_owner is not None:
            if info.st_uid != home_owner: reject('owner', current)
        elif info.st_uid != 0:
            reject('owner', current)
    if real in system or len(parts) == 2 and parts[0] == 'home':
        reject('home', real)
    result.append(real)
print('\n'.join(result))
PY
  ); then
    local reason='' part=''
    IFS=$'\t' read -r _ reason part <<< "$output"
    write_root_error "$reason" "$part"
  fi
  mapfile -t CANONICAL_WRITE_ROOTS <<< "$output"
}

provision_mtls() {
  local password=$config/mtls-pfx.pass
  local certificate=$state/identity/client-certificate.pfx
  local dropin_dir=/etc/systemd/system/$unit.service.d
  local dropin="$dropin_dir/mtls.conf"
  local settings="[Service]
LoadCredential=mtls-pfx-password:$config/mtls-pfx.pass
Environment=AGENT_MTLS_CERTIFICATE_PATH=$state/identity/client-certificate.pfx
Environment=AGENT_MTLS_CERTIFICATE_PASSWORD_FILE=%d/mtls-pfx-password"
  [[ ! -L $config && ! -L "$password" && ! -L "$certificate" && ! -L "$dropin_dir" && ! -L "$dropin" ]] || fail 'Unsafe mTLS configuration path.' 'Guvenli olmayan mTLS yapilandirma yolu.'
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
    if systemctl is-active --quiet $unit.service; then systemctl stop $unit.service; fi
    if ! systemd-run --wait --pipe --collect -p User=$account -p Group=$account \
      -p "LoadCredential=mtls-pfx-password:$password" /bin/sh -c \
      'export AGENT_MTLS_CERTIFICATE_PASSWORD_FILE="$CREDENTIALS_DIRECTORY/mtls-pfx-password"; exec "$0" certificate enroll "$1"' "$base/current/BackupPlatform.Agent.Host" "$state/identity" >/dev/null 2>&1; then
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
apply_write_root_acl() {
  local action=$1 dir=$2
  python3 - "$action" "$account" "$dir" <<'PY' || return 1
import os, subprocess, sys
action, account, path = sys.argv[1:]
flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
fd = os.open('/', flags)
try:
    for part in path.strip('/').split('/'):
        next_fd = os.open(part, flags, dir_fd=fd)
        os.close(fd)
        fd = next_fd
    mode = ('u:' + account + ':rwx') if action == 'add' else ('u:' + account)
    args = ['setfacl', '-m' if action == 'add' else '-x', mode, '/proc/self/fd/' + str(fd)]
    subprocess.run(args, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, pass_fds=(fd,))
finally:
    os.close(fd)
PY
}
verify_write_roots_acl() {
  (( ${#CANONICAL_WRITE_ROOTS[@]} )) || return 0
  command -v setfacl >/dev/null || fail 'ACL support is required for --write-roots; install the acl package and rerun the command.' '--write-roots icin ACL destegi gerekir; acl paketini kurup komutu yeniden calistirin.'
  local dir
  for dir in "${CANONICAL_WRITE_ROOTS[@]}"; do
    python3 - "$dir" <<'PY' || fail "ACL support is unavailable on $dir; mount with POSIX ACL enabled and rerun the command." "$dir uzerinde ACL destegi yok; POSIX ACL etkinlestirilmis bir baglama ile yeniden deneyin."
import os, subprocess, sys, tempfile
flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
fd = os.open('/', flags)
try:
    for part in sys.argv[1].strip('/').split('/'):
        next_fd = os.open(part, flags, dir_fd=fd)
        os.close(fd)
        fd = next_fd
    probe = tempfile.mkdtemp(prefix='.bp-acl-check-', dir='/proc/self/fd/' + str(fd))
    try:
        subprocess.run(['setfacl', '-m', 'u:root:rx', probe], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, pass_fds=(fd,))
    finally:
        os.rmdir(probe)
finally:
    os.close(fd)
PY
  done
}
provision_write_roots() {
  local dropin_dir=/etc/systemd/system/$unit.service.d
  local dropin="$dropin_dir/write-roots.conf"
  [[ ! -L "$state/restored" && ! -L "$state/storage" && ! -L "$dropin" ]] || fail 'Unsafe write root path.' 'Guvenli olmayan yazma yolu.'
  install -d -m 0700 -o "$account" -g "$account" "$state/restored" "$state/storage"
  canonicalize_write_roots
  if (( ${#CANONICAL_WRITE_ROOTS[@]} == 0 )); then
    [[ ! -e "$dropin" ]] || { rm -f "$dropin"; systemctl daemon-reload; }
    return 0
  fi
  command -v setfacl >/dev/null || fail 'ACL support is required for --write-roots; install the acl package and rerun the command.' '--write-roots icin ACL desteği gerekir; acl paketini kurup komutu yeniden calistirin.'
  install -d -m 0755 -o root -g root "$dropin_dir"
  {
    printf '[Service]\nReadWritePaths=\nReadWritePaths="/opt/%s" "/var/lib/%s"' "$unit" "$unit"
    local dir escaped
    for dir in "${CANONICAL_WRITE_ROOTS[@]}"; do
      escaped=${dir//\\/\\\\}
      escaped=${escaped//\"/\\\"}
      printf ' "-%s"' "$escaped"
    done
    printf '\n'
  } > "$dropin"
  chmod 0644 "$dropin"
  for dir in "${CANONICAL_WRITE_ROOTS[@]}"; do
    apply_write_root_acl add "$dir" || fail "Could not grant the agent ACL on $dir." "$dir icin ajan ACL izni verilemedi."
  done
  systemctl daemon-reload
}
if [[ ${1:-} == --* ]]; then
  while (( $# )); do
    case "$1" in
      --server|--token|--name|--language|--sha256|--instance|--file-roots|--write-roots)
        (( $# >= 2 )) && [[ "$2" != --* ]] || fail 'Missing option value.' 'Parametre degeri eksik.'
        case "$1" in --server) SERVER=$2 ;; --token) TOKEN=$2 ;; --name) AGENT_NAME=$2 ;; --language) LANGUAGE=$2 ;; --sha256) PIN=${2,,} ;; --instance) INSTANCE=$2 ;; --file-roots) ROOTS+=("$2") ;; --write-roots) WRITE_ROOTS+=("$2") ;; esac
        shift 2 ;;
      *) fail 'Unknown installer option.' 'Bilinmeyen kurulum parametresi.' ;;
    esac
  done
  set_names
  [[ "$LANGUAGE" == en || "$LANGUAGE" == tr ]] || fail 'Language must be tr or en.' 'Dil tr veya en olmalidir.'
  for root in "${ROOTS[@]}"; do
    [[ "$root" == /* && -d "$root" ]] || fail 'Every --file-roots value must be an existing absolute directory.' 'Her --file-roots degeri var olan mutlak bir dizin olmalidir.'
  done
  canonicalize_write_roots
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
  verify_write_roots_acl
  case $(uname -m) in x86_64) arch=x64 ;; aarch64|arm64) arch=arm64 ;; *) fail 'Only Linux x64 and arm64 are supported.' 'Yalnizca Linux x64 ve arm64 desteklenir.' ;; esac
  [[ ! -e "$state/identity/agent-identity.json" && ! -L "$state/identity/agent-identity.json" ]] || fail 'An agent identity already exists; uninstall the agent with --remove-identity first.' 'Bir ajan kimligi zaten var; once --remove-identity ile ajani kaldirin.'
  ensure_icu
  WORK=$(mktemp -d /tmp/backup-agent-install.XXXXXXXX)
  chmod 755 "$WORK"; umask 022
  text 'Downloading and validating the agent package...' 'Ajan paketi indiriliyor ve dogrulaniyor...'; printf '\n'
  curl --fail --silent --proto '=https' --tlsv1.2 --max-redirs 0 "$SERVER/api/agent-dist/packages/linux-$arch" -o "$WORK/agent.tar.gz" || fail 'Package download failed; verify HTTPS trust and package availability.' 'Paket indirilemedi; HTTPS guvenini ve paket kullanilabilirligini denetleyin.'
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
  bash "$WORK/package/$root/install/install-agent.sh" "$WORK/package/$root/bin" "$(<"$WORK/version")" ${INSTANCE:+"$INSTANCE"}
  if ! runuser --user $account --preserve-environment -- $base/current/BackupPlatform.Agent.Host enroll --server "$SERVER" --store-directory $state/identity --name "$AGENT_NAME" --non-interactive >"$WORK/enroll.log" 2>&1; then
    fail 'Enrollment failed. The enrollment key is single-use and may be consumed: create a new key in the web UI and run the command again.' 'Kayit basarisiz. Kayit anahtari tek kullanimliktir ve harcanmis olabilir: arayuzden yeni bir anahtar uretin ve komutu yeniden calistirin.'
  fi
  unset BACKUP_AGENT_ENROLLMENT_TOKEN
  provision_write_roots
  provision_mtls
  systemctl start $unit.service
  systemctl is-active --quiet $unit.service || fail "The service did not start; see journalctl -u $unit." "Hizmet baslamadi; journalctl -u $unit komutuna bakin."
  text 'Agent installed; the service is active. Confirm Online in Agents after the heartbeat.' 'Ajan kuruldu; hizmet etkin. Yasam sinyalinden sonra Ajanlar sayfasinda cevrimici durumunu dogrulayin.'; printf '\n'
  exit 0
fi
(( EUID == 0 )) || fail 'Run this installer as root (sudo bash).' 'Kurulumu root yetkisiyle calistirin (sudo bash).'
if [[ $# -ne 2 && $# -ne 3 ]]; then
  printf 'Usage (root): bash install-agent.sh /absolute/published-agent version [instance] | --server https://host --token T [--name N] [--language tr|en] [--instance NAME] [--file-roots DIR]... [--write-roots DIR]...\n' >&2
  exit 1
fi
ensure_icu
payload=$1
version=$2
INSTANCE=${3:-}
set_names
rendered=$(mktemp)
[[ "$payload" = /* && -x "$payload/BackupPlatform.Agent.Host" ]] || { printf 'A published Linux agent directory is required.\n' >&2; exit 1; }
[[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){0,2}$ ]] || { printf 'Use a canonical numeric release version.\n' >&2; exit 1; }
[[ ! -e $base && ! -L $base ]] || { printf 'An agent installation already exists; uninstall it first.\n' >&2; exit 1; }
command -v systemctl >/dev/null
command -v runuser >/dev/null
if ! getent group $account >/dev/null; then groupadd --system $account; fi
if ! getent passwd $account >/dev/null; then
  useradd --system --gid $account --home-dir $state --shell /usr/sbin/nologin $account
fi
release="$base/releases/$version"
[[ ! -L "$base" && ! -L "$base/releases" && ! -e "$release" && ! -L "$release" ]] || { printf 'Release already exists or installation root is unsafe; no files changed.\n' >&2; exit 1; }
script_dir=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
install -d -m 1775 -o root -g $account "$base"
runuser -u $account -- install -d -m 0755 "$base/releases"
[[ ! -L $state ]] || { printf 'Unsafe state root.\n' >&2; exit 1; }
install -d -m 0750 -o root -g $account $state
for directory in identity staging updates; do
  [[ ! -L "$state/$directory" ]] || { printf 'Unsafe state directory.\n' >&2; exit 1; }
  install -d -m 0700 -o $account -g $account "$state/$directory"
done
install -d -m 0750 -o root -g $account $config
if [[ ! -e $config/agent.env ]]; then
  sed "s|/var/lib/backup-platform-agent/|$state/|" "$script_dir/agent-environment.example" > "$rendered"
  for index in "${!ROOTS[@]}"; do printf 'Agent__Backup__BrowseRoots__%s=%s\n' "$index" "${ROOTS[$index]}" >> "$rendered"; done
  install -m 0640 -o root -g $account "$rendered" $config/agent.env
fi
for configuration in "$payload"/appsettings*.json; do
  [[ -f "$configuration" ]] || continue
  name=${configuration##*/}
  [[ ! -L "$configuration" && ! -L "$config/$name" ]] || { printf 'Unsafe configuration path.\n' >&2; exit 1; }
  if [[ ! -e "$config/$name" ]]; then
    install -m 0640 -o root -g $account "$configuration" "$config/$name"
  fi
done
if [[ ! -e $config/update-settings.json ]]; then
  trust='{}'
  if [[ -f "$script_dir/trusted-update-keys.json" ]]; then trust=$(<"$script_dir/trusted-update-keys.json"); fi
  printf '{"Root":"%s","Staging":"%s/updates","Store":"%s/identity","RuntimeConfiguration":"%s/appsettings.json","TrustedKeys":%s}\n' "$base" "$state" "$state" "$config" "$trust" > $config/update-settings.json
  chown root:$account $config/update-settings.json
  chmod 0640 $config/update-settings.json
fi
if [[ ! -d "$base/supervisor" ]]; then
  install -d -m 0755 -o root -g root "$base/supervisor"
  cp -a --no-preserve=ownership -- "$payload/." "$base/supervisor/"
  chown -R root:root "$base/supervisor"
  chmod -R go-w "$base/supervisor"
fi
staged=$(runuser -u $account -- mktemp -d "$base/releases/.install-XXXXXXXX")
trap 'runuser -u $account -- rm -rf -- "$staged"' EXIT
runuser -u $account -- cp -a --no-preserve=ownership -- "$payload/." "$staged/"
runuser -u $account -- chmod -R go-w "$staged"
runuser -u $account -- mv -T -- "$staged" "$release"
trap - EXIT
sed -e "s|backup-platform-agent|$unit|g" -e "s|=backup-agent\$|=$account|" "$script_dir/backup-platform-agent.service" > "$rendered"
install -m 0644 -o root -g root "$rendered" /etc/systemd/system/$unit.service
rm -f -- "$rendered"
[[ ! -f "$script_dir/uninstall-agent.sh" ]] || install -m 0755 -o root -g root "$script_dir/uninstall-agent.sh" /usr/local/sbin/backup-platform-agent-uninstall
if command -v restorecon >/dev/null; then restorecon -RF $base $state $config /etc/systemd/system/$unit.service; fi
if systemctl is-active --quiet $unit.service; then systemctl stop $unit.service; fi
next="$base/.current-$$"
runuser -u $account -- ln -s -- "releases/$version" "$next"
runuser -u $account -- mv -Tf -- "$next" "$base/current"
provision_write_roots
systemctl daemon-reload
systemctl enable $unit.service
if [[ -f $state/identity/agent-identity.json ]]; then
  systemctl start $unit.service
else
  [[ -n "${BACKUP_AGENT_ENROLLMENT_TOKEN:-}" ]] || printf 'Installed. Enroll interactively as %s, then start %s.service. No token was requested or stored by this installer.\n' "$account" "$unit"
fi

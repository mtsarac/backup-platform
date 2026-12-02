import pathlib
import sys
import tarfile
import zipfile

if len(sys.argv) != 3:
    raise SystemExit('usage: check-agent-dist-trust.py <agent-dist-directory> <trusted-update-keys.json>')
dist = pathlib.Path(sys.argv[1])
expected = pathlib.Path(sys.argv[2]).read_bytes()
packages = {
    'backup-agent-linux-x64.tar.gz': ('install/trusted-update-keys.json', 'bin/BackupPlatform.Agent.Host.dll'),
    'backup-agent-linux-arm64.tar.gz': ('install/trusted-update-keys.json', 'bin/BackupPlatform.Agent.Host.dll'),
    'backup-agent-win-x64.zip': ('trusted-update-keys.json', 'bin/BackupPlatform.Agent.Host.dll'),
}
failures = []
for name, (trust_path, assembly_path) in packages.items():
    path = dist / name
    if not path.is_file():
        failures.append(f'{name}: missing')
        continue
    if name.endswith('.zip'):
        with zipfile.ZipFile(path) as archive:
            files = {entry.split('/', 1)[1]: entry for entry in archive.namelist() if '/' in entry}
            read = lambda relative: archive.read(files[relative]) if relative in files else None
            trust, assembly = read(trust_path), read(assembly_path)
    else:
        with tarfile.open(path) as archive:
            files = {member.name.split('/', 1)[1]: member for member in archive.getmembers() if member.isfile() and '/' in member.name}
            read = lambda relative: archive.extractfile(files[relative]).read() if relative in files else None
            trust, assembly = read(trust_path), read(assembly_path)
    if trust != expected:
        failures.append(f'{name}: {trust_path} is missing or differs from the approved keys')
    if assembly is None or expected not in assembly:
        failures.append(f'{name}: the agent does not embed the approved keys')
if failures:
    raise SystemExit('\n'.join(failures))
print(f'{len(packages)} server-distributed agent packages carry the approved update keys')

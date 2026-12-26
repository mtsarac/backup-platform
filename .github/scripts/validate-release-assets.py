#!/usr/bin/env python3
import pathlib
import struct
import subprocess
import sys
import tarfile
import tempfile
import zipfile

import release_assets

if len(sys.argv) != 4:
    raise SystemExit('usage: validate-release-assets.py <release-files-dir> <version> <trusted-update-keys.json>')
folder = pathlib.Path(sys.argv[1])
version = sys.argv[2]
expected_keys = pathlib.Path(sys.argv[3]).read_bytes()
scripts = pathlib.Path(__file__).resolve().parent
missing = sorted(release_assets.required_names(version) - {path.name for path in folder.iterdir() if path.is_file()})
if missing:
    raise SystemExit('missing release assets: ' + ', '.join(missing))
check_version = scripts / 'check-assembly-version.cs'
validate_archive = scripts / 'validate-agent-update.py'
failures = []
for component, extension, windows, rid, machine in release_assets.UPDATES:
    name = release_assets.update_name(component, extension, version)
    archive_path = folder / name
    result = subprocess.run(['python3', str(validate_archive), str(archive_path)], capture_output=True, text=True)
    if result.returncode:
        failures.append(f'{name}: {(result.stderr or result.stdout).strip()}')
        continue
    with (zipfile.ZipFile(archive_path) if windows else tarfile.open(archive_path, 'r:gz')) as archive:
        if windows:
            entries = {entry.filename: archive.read(entry.filename) for entry in archive.infolist() if not entry.is_dir()}
        else:
            entries = {member.name: archive.extractfile(member).read() for member in archive.getmembers() if member.isfile()}
    host = 'BackupPlatform.Agent.Host.exe' if windows else 'BackupPlatform.Agent.Host'
    host_data = entries.get(host, b'')
    if windows:
        actual = struct.unpack_from('<H', host_data, struct.unpack_from('<I', host_data, 0x3C)[0] + 4)[0] if host_data.startswith(b'MZ') and len(host_data) >= 0x40 else None
    else:
        actual = struct.unpack_from('<H', host_data, 18)[0] if host_data.startswith(b'\x7fELF') and len(host_data) >= 20 else None
    if actual != machine:
        failures.append(f'{name}: {host} is not {rid} (machine {actual}, expected {machine})')
    runtimes = [path for path in entries if path.startswith('runtimes/')]
    if not any(path.startswith(f'runtimes/{rid}/native/') for path in runtimes) or any(not path.startswith(f'runtimes/{rid}/') for path in runtimes):
        failures.append(f'{name}: runtimes do not match {rid}')
    assembly = entries.get('BackupPlatform.Agent.Host.dll', b'')
    if expected_keys not in assembly:
        failures.append(f'{name}: approved update trust keys are missing or differ')
    with tempfile.TemporaryDirectory() as temp:
        dll = pathlib.Path(temp, 'BackupPlatform.Agent.Host.dll')
        dll.write_bytes(assembly)
        result = subprocess.run(['dotnet', 'run', str(check_version), '--', str(dll), version], capture_output=True, text=True)
    if result.returncode:
        failures.append(f'{name}: {(result.stderr or result.stdout).strip()}')
if failures:
    raise SystemExit('\n'.join(failures))
print(f'{len(release_assets.UPDATES)} agent update archives match version {version}, their architecture and the approved update keys')

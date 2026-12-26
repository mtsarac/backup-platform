#!/usr/bin/env python3
import pathlib
import shutil
import struct
import subprocess
import tarfile
import tempfile

import release_assets

scripts = pathlib.Path(__file__).resolve().parent
version = '0.5.0'
keys = b'{"primary":"key"}'


def build_assembly(project, target, informational):
    result = subprocess.run(['dotnet', 'build', str(project), '-c', 'Release', '--nologo', '-v', 'q', '-o', str(target), f'-p:InformationalVersion={informational}'], capture_output=True, text=True)
    if result.returncode:
        raise SystemExit(result.stdout + result.stderr)
    return (target / 'BackupPlatform.Agent.Host.dll').read_bytes()


def host_bytes(machine, windows):
    if windows:
        header = bytearray(0x86)
        header[0:2] = b'MZ'
        struct.pack_into('<I', header, 0x3C, 0x80)
        header[0x80:0x84] = b'PE\0\0'
        struct.pack_into('<H', header, 0x84, machine)
        return bytes(header[:0x86])
    header = bytearray(20)
    header[0:4] = b'\x7fELF'
    header[4:7] = b'\x02\x01\x01'
    struct.pack_into('<H', header, 18, machine)
    return bytes(header)


def make_update(folder, component, extension, windows, rid, machine, assembly, extra_runtimes=()):
    name = release_assets.update_name(component, extension, version)
    root = folder / ('stage-' + component)
    if root.exists():
        shutil.rmtree(root)
    root.mkdir(parents=True)
    host = 'BackupPlatform.Agent.Host.exe' if windows else 'BackupPlatform.Agent.Host'
    (root / host).write_bytes(host_bytes(machine, windows))
    (root / host).chmod(0o755)
    (root / 'BackupPlatform.Agent.Host.dll').write_bytes(assembly)
    (root / 'runtimes' / rid / 'native').mkdir(parents=True)
    (root / 'runtimes' / rid / 'native' / 'libagent.so').write_bytes(b'native')
    for other in extra_runtimes:
        (root / 'runtimes' / other / 'native').mkdir(parents=True)
        (root / 'runtimes' / other / 'native' / 'libagent.so').write_bytes(b'native')
    archive = folder / name
    subprocess.run(['python3', str(scripts / 'archive-agent-update.py'), str(root), str(archive)], check=True, capture_output=True)
    return archive


with tempfile.TemporaryDirectory() as temp:
    temp = pathlib.Path(temp)
    project = temp / 'Assembly.csproj'
    project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>BackupPlatform.Agent.Host</AssemblyName><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup></Project>')
    (temp / 'Marker.cs').write_text('public class Marker {}\n')
    assembly = build_assembly(project, temp / 'out', version)
    other_assembly = build_assembly(project, temp / 'other', '0.5.1')
    trust = temp / 'trusted-update-keys.json'
    trust.write_bytes(keys)
    folder = temp / 'release-files'
    folder.mkdir()
    for name in release_assets.required_names(version):
        (folder / name).write_text('placeholder')

    def run_check():
        return subprocess.run(['python3', str(scripts / 'validate-release-assets.py'), str(folder), version, str(trust)], capture_output=True, text=True)

    def valid_updates():
        for component, extension, windows, rid, machine in release_assets.UPDATES:
            make_update(folder, component, extension, windows, rid, machine, assembly + keys)

    valid_updates()
    result = run_check()
    assert result.returncode == 0, result.stdout + result.stderr

    arm64_name = release_assets.update_name('agent-update-linux-arm64', 'tar.gz', version)
    missing = folder / arm64_name
    backup = temp / 'arm64-backup.tar.gz'
    shutil.copyfile(missing, backup)
    missing.unlink()
    result = run_check()
    assert result.returncode != 0 and arm64_name in result.stderr, result.stdout + result.stderr
    shutil.copyfile(backup, missing)

    make_update(folder, 'agent-update-linux-arm64', 'tar.gz', False, 'linux-arm64', 183, other_assembly + keys)
    result = run_check()
    assert result.returncode != 0 and '0.5.0' in result.stderr, result.stdout + result.stderr

    make_update(folder, 'agent-update-linux-arm64', 'tar.gz', False, 'linux-arm64', 62, assembly + keys)
    result = run_check()
    assert result.returncode != 0 and 'linux-arm64' in result.stderr, result.stdout + result.stderr

    make_update(folder, 'agent-update-linux-arm64', 'tar.gz', False, 'linux-arm64', 183, assembly + b'{"primary":"other"}')
    result = run_check()
    assert result.returncode != 0 and 'trust keys' in result.stderr, result.stdout + result.stderr

    make_update(folder, 'agent-update-linux-arm64', 'tar.gz', False, 'linux-arm64', 183, assembly + keys, ('linux-x64',))
    result = run_check()
    assert result.returncode != 0 and 'runtimes do not match' in result.stderr, result.stdout + result.stderr

    valid_updates()
    result = run_check()
    assert result.returncode == 0, result.stdout + result.stderr
print('release asset validation tests passed')

#!/usr/bin/env python3
import pathlib
import subprocess
import tarfile
import tempfile
import zipfile

scripts = pathlib.Path(__file__).resolve().parent
with tempfile.TemporaryDirectory() as temp:
    root = pathlib.Path(temp) / 'publish'
    root.mkdir()
    (root / 'BackupPlatform.Agent.Host').write_bytes(b'agent')
    (root / 'BackupPlatform.Agent.Host').chmod(0o755)
    (root / 'appsettings.json').write_text('excluded')
    (root / 'runtimes').mkdir()
    (root / 'runtimes' / 'library.dll').write_bytes(b'library')
    archive = pathlib.Path(temp) / 'update.tar.gz'
    subprocess.run(['python3', str(scripts / 'archive-agent-update.py'), str(root), str(archive)], check=True)
    subprocess.run(['python3', str(scripts / 'validate-agent-update.py'), str(archive)], check=True)
    with tarfile.open(archive, 'r:gz') as tar:
        assert set(tar.getnames()) == {'BackupPlatform.Agent.Host', 'runtimes', 'runtimes/library.dll'}
        assert tar.extractfile('BackupPlatform.Agent.Host').read() == b'agent'
    (root / 'BackupPlatform.Agent.Host.exe').write_bytes(b'windows-agent')
    (root / 'BackupPlatform.Agent.Host').unlink()
    (root / 'runtimes' / 'library.dll').chmod(0o777)
    windows = pathlib.Path(temp) / 'update.zip'
    subprocess.run(['python3', str(scripts / 'archive-agent-update.py'), str(root), str(windows)], check=True)
    subprocess.run(['python3', str(scripts / 'validate-agent-update.py'), str(windows)], check=True)
    with zipfile.ZipFile(windows) as zipped:
        assert set(zipped.namelist()) == {'BackupPlatform.Agent.Host.exe', 'runtimes/', 'runtimes/library.dll'}
        assert zipped.read('BackupPlatform.Agent.Host.exe') == b'windows-agent'
        assert zipped.getinfo('runtimes/library.dll').external_attr >> 16 & 0o777 == 0o644
        assert zipped.getinfo('runtimes/').external_attr >> 16 & 0o777 == 0o755
    with zipfile.ZipFile(windows, 'w') as zipped:
        unsafe = zipfile.ZipInfo('BackupPlatform.Agent.Host.exe')
        unsafe.external_attr = 0o100666 << 16
        zipped.writestr(unsafe, b'bad')
    result = subprocess.run(['python3', str(scripts / 'validate-agent-update.py'), str(windows)], capture_output=True)
    assert result.returncode != 0
    (root / 'link').symlink_to(root / 'runtimes')
    result = subprocess.run(['python3', str(scripts / 'archive-agent-update.py'), str(root), str(windows)], capture_output=True)
    assert result.returncode != 0
print('agent update archive tests passed')

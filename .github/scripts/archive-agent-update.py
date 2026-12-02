#!/usr/bin/env python3
import os
import pathlib
import sys
import shutil
import stat
import zipfile
import tarfile

if len(sys.argv) != 3:
    raise SystemExit('usage: archive-agent-update.py <publish-directory> <archive>')
root = pathlib.Path(sys.argv[1])
windows = pathlib.Path(sys.argv[2]).suffix == '.zip'
executable = 'BackupPlatform.Agent.Host.exe' if windows else 'BackupPlatform.Agent.Host'
if not (root / executable).is_file():
    raise SystemExit('published agent executable is missing')
with (zipfile.ZipFile(sys.argv[2], 'w', compression=zipfile.ZIP_DEFLATED) if windows
      else tarfile.open(sys.argv[2], 'w:gz', format=tarfile.USTAR_FORMAT)) as archive:
    for path in sorted(root.rglob('*')):
        name = path.relative_to(root)
        if path.is_symlink() or not (path.is_dir() or path.is_file()):
            raise SystemExit('links and special files are not allowed in an update')
        if path.name.lower().startswith('appsettings'):
            continue
        if any(part.lower() in ('config', 'identity') for part in name.parts) or path.name.lower().endswith(('.env', '.pem', '.pfx')) or path.name.lower().startswith('agent-identity'):
            raise SystemExit('configuration and identity files are not allowed in an update')
        mode = 0o755 if path.is_dir() or (not windows and os.access(path, os.X_OK)) else 0o644
        if windows:
            info = zipfile.ZipInfo(str(name) + ('/' if path.is_dir() else ''), (1980, 1, 1, 0, 0, 0))
            info.create_system = 3
            info.external_attr = ((stat.S_IFDIR if path.is_dir() else stat.S_IFREG) | mode) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            if path.is_dir():
                archive.writestr(info, b'')
            else:
                with path.open('rb') as source, archive.open(info, 'w') as destination:
                    shutil.copyfileobj(source, destination)
        else:
            info = archive.gettarinfo(str(path), str(name))
            info.uid = info.gid = 0
            info.uname = info.gname = ''
            info.mtime = 0
            info.mode = mode
            if path.is_file():
                with path.open('rb') as source:
                    archive.addfile(info, source)
            else:
                archive.addfile(info)

#!/usr/bin/env python3
import os
import pathlib
import sys
import tarfile

if len(sys.argv) != 3:
    raise SystemExit('usage: archive-agent-update.py <publish-directory> <archive>')
root = pathlib.Path(sys.argv[1])
if not (root / 'BackupPlatform.Agent.Host').is_file():
    raise SystemExit('published agent executable is missing')
with tarfile.open(sys.argv[2], 'w:gz', format=tarfile.USTAR_FORMAT) as archive:
    for path in sorted(root.rglob('*')):
        name = path.relative_to(root)
        if path.is_symlink() or not (path.is_dir() or path.is_file()):
            raise SystemExit('links and special files are not allowed in an update')
        if path.name.lower().startswith('appsettings'):
            continue
        if any(part.lower() in ('config', 'identity') for part in name.parts) or path.name.lower().endswith(('.env', '.pem', '.pfx')) or path.name.lower().startswith('agent-identity'):
            raise SystemExit('configuration and identity files are not allowed in an update')
        info = archive.gettarinfo(str(path), str(name))
        info.uid = info.gid = 0
        info.uname = info.gname = ''
        info.mtime = 0
        info.mode = 0o755 if path.is_dir() or os.access(path, os.X_OK) else 0o644
        if path.is_file():
            with path.open('rb') as source:
                archive.addfile(info, source)
        else:
            archive.addfile(info)

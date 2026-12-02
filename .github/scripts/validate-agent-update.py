#!/usr/bin/env python3
import re
import sys
import tarfile
import zipfile

if len(sys.argv) != 2:
    raise SystemExit('usage: validate-agent-update.py <archive>')
names = set()
expanded = 0
windows = zipfile.is_zipfile(sys.argv[1])
with (zipfile.ZipFile(sys.argv[1]) if windows else tarfile.open(sys.argv[1], 'r:gz')) as archive:
    entries = archive.infolist() if windows else archive
    for entry in entries:
        name = (entry.filename if windows else entry.name).rstrip('/')
        directory = entry.is_dir() if windows else entry.isdir()
        size = entry.file_size if windows else entry.size
        mode = (entry.external_attr >> 16) & 0xFFFF if windows else entry.mode
        kind = mode & 0xF000
        parts = name.split('/')
        stem = [part.split('.')[0].upper() for part in parts]
        if (len(names) >= 8192 or not name or name.startswith('/') or '\\' in name or ':' in name
                or any(not p or p in ('.', '..') or p.endswith(('.', ' ')) or any(ord(c) < 32 or c in '<>"|?*' for c in p) for p in parts)
                or any(s in ('CON', 'PRN', 'AUX', 'NUL') or re.fullmatch(r'(COM|LPT)[0-9]', s) for s in stem)
                or name.casefold() in names or kind not in (0, 0x8000, 0x4000)
                or (not windows and (not (entry.isfile() or entry.isdir()) or entry.pax_headers))
                or (windows and entry.flag_bits & 1)
                or mode & 0xE12 or (directory and size)
                or parts[-1].lower().startswith(('appsettings', 'agent-identity'))
                or parts[-1].lower().endswith(('.env', '.pem', '.pfx'))
                or any(part.lower() in ('config', 'identity') for part in parts)):
            raise SystemExit('archive violates agent update extraction rules')
        names.add(name.casefold())
        expanded += size
        if expanded > 1024 * 1024 * 1024:
            raise SystemExit('archive exceeds agent update extraction size')
if ('backupplatform.agent.host.exe' if windows else 'backupplatform.agent.host') not in names:
    raise SystemExit('archive has no agent executable at its root')
print('agent update archive matches extractor rules')

#!/usr/bin/env python3
import re
import sys
import tarfile

if len(sys.argv) != 2:
    raise SystemExit('usage: validate-agent-update.py <archive>')
names = set()
expanded = 0
with tarfile.open(sys.argv[1], 'r:gz') as archive:
    for entry in archive:
        name = entry.name.rstrip('/')
        parts = name.split('/')
        stem = [part.split('.')[0].upper() for part in parts]
        if (len(names) >= 8192 or not name or name.startswith('/') or '\\' in name or ':' in name
                or any(not p or p in ('.', '..') or p.endswith(('.', ' ')) or any(ord(c) < 32 or c in '<>"|?*' for c in p) for p in parts)
                or any(s in ('CON', 'PRN', 'AUX', 'NUL') or re.fullmatch(r'(COM|LPT)[0-9]', s) for s in stem)
                or name.casefold() in names or not (entry.isfile() or entry.isdir()) or entry.pax_headers
                or entry.mode & 0xE12 or (entry.isdir() and entry.size)
                or parts[-1].lower().startswith(('appsettings', 'agent-identity'))
                or parts[-1].lower().endswith(('.env', '.pem', '.pfx'))
                or any(part.lower() in ('config', 'identity') for part in parts)):
            raise SystemExit('archive violates agent update extraction rules')
        names.add(name.casefold())
        expanded += entry.size
        if expanded > 1024 * 1024 * 1024:
            raise SystemExit('archive exceeds agent update extraction size')
if 'backupplatform.agent.host' not in names:
    raise SystemExit('archive has no agent executable at its root')
print('agent update archive matches extractor rules')

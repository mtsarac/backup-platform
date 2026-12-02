import base64
import json
import os
import pathlib
import re
import sys

if len(sys.argv) != 2:
    raise SystemExit('usage: prepare-agent-update-trust.py <output-file>')
try:
    keys = json.loads(os.environ['AGENT_UPDATE_TRUSTED_KEYS'])
except (KeyError, json.JSONDecodeError):
    raise SystemExit('AGENT_UPDATE_TRUSTED_KEYS must contain a JSON object of trusted public keys')
if not isinstance(keys, dict) or not 1 <= len(keys) <= 16:
    raise SystemExit('provide one to sixteen trusted public keys')
prefix = bytes.fromhex('3059301306072a8648ce3d020106082a8648ce3d03010703420004')
p = 0xffffffff00000001000000000000000000000000ffffffffffffffffffffffff
b = 0x5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b
for key_id, pem in keys.items():
    if not isinstance(key_id, str) or not re.fullmatch(r'[A-Za-z0-9._-]{1,64}', key_id) or not isinstance(pem, str):
        raise SystemExit('invalid trusted public key identifier or value')
    match = re.fullmatch(r'\s*-----BEGIN PUBLIC KEY-----\s*([A-Za-z0-9+/=\s]+)-----END PUBLIC KEY-----\s*', pem)
    if not match:
        raise SystemExit('trusted keys must be public PEM values')
    try:
        der = base64.b64decode(''.join(match.group(1).split()), validate=True)
    except ValueError:
        raise SystemExit('invalid public key encoding')
    if len(der) != 91 or not der.startswith(prefix):
        raise SystemExit('trusted keys must use ECDSA P-256')
    x = int.from_bytes(der[-64:-32], 'big')
    y = int.from_bytes(der[-32:], 'big')
    if x >= p or y >= p or (y * y - x * x * x + 3 * x - b) % p:
        raise SystemExit('trusted keys must contain a valid P-256 point')
pathlib.Path(sys.argv[1]).write_text(json.dumps(keys, separators=(',', ':')), encoding='utf-8')

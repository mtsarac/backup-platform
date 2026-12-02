import json
import os
import pathlib
import subprocess
import tempfile

script = pathlib.Path(__file__).with_name('prepare-agent-update-trust.py')
with tempfile.TemporaryDirectory() as temp:
    root = pathlib.Path(temp)
    private = root / 'private.pem'
    public = root / 'public.pem'
    output = root / 'trusted.json'
    subprocess.run(['openssl', 'genpkey', '-algorithm', 'EC', '-pkeyopt', 'ec_paramgen_curve:P-256', '-out', str(private)], check=True, capture_output=True)
    subprocess.run(['openssl', 'pkey', '-in', str(private), '-pubout', '-out', str(public)], check=True, capture_output=True)
    pem = public.read_text()
    def prepare(value):
        return subprocess.run(['python3', str(script), str(output)], env={**os.environ, 'AGENT_UPDATE_TRUSTED_KEYS': value}, capture_output=True)
    assert prepare(json.dumps({'release': pem})).returncode == 0
    assert json.loads(output.read_text()) == {'release': pem}
    for invalid in ('{}', 'not-json', json.dumps({'bad/id': pem}), json.dumps({'release': private.read_text()}), json.dumps({'release': pem.replace('PUBLIC KEY', 'CERTIFICATE')})):
        assert prepare(invalid).returncode != 0
print('agent update trust tests passed')

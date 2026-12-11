"""Make the shared VM lab state repeatable: trust the lab certificates on the Windows VM and give the SFTP account the lab password."""
import json
import shlex
import subprocess

import api
import lib
import requests

CERTS = api.ROOT / "docs/test-environment/certs"
STATE = api.ROOT / "docs/test-environment/state.json"


def stack_certificate():
    path = CERTS / "cert.pem"
    if not path.exists():
        host = api.env.get("PUBLIC_HOST", "192.168.122.1")
        port = api.env.get("FRONTEND_HTTP_PORT", "5174")
        response = requests.get(f"http://{host}:{port}/cert.crt", timeout=10)
        response.raise_for_status()
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(response.text)
    return path


def trust_on_windows(paths):
    script = "$ErrorActionPreference='Stop'\n"
    for index, path in enumerate(paths):
        remote = f"lab-{index}.crt"
        done = subprocess.run(["scp", "-q", str(path), f"virtual-win11:{remote}"], capture_output=True, text=True)
        if done.returncode != 0:
            raise SystemExit("Copying a lab certificate to the Windows VM failed: " + done.stderr[-400:])
        script += (f"$p = Join-Path $env:USERPROFILE '{remote}'\n"
                   "certutil -addstore -f Root $p | Out-Null\n"
                   "Remove-Item -Force $p\n")
    script += "'certificates-trusted'"
    rc, out = lib.win(script)
    if rc != 0:
        raise SystemExit("Trusting the lab certificates on the Windows VM failed: " + out[-400:])


def set_sftp_password():
    state = json.loads(STATE.read_text())
    password = api.env.get("E2E_SFTP_PASSWORD") or state.get("fedora", {}).get("sftp_password")
    if not password:
        raise SystemExit("Set E2E_SFTP_PASSWORD in .env.e2e (or fedora.sftp_password in state.json) before running.")
    rc, out = lib.fedora(f"echo {shlex.quote('e2e-sftp:' + password)} | sudo chpasswd && id e2e-sftp")
    if rc != 0:
        raise SystemExit("Setting the SFTP lab password on the Fedora VM failed: " + out[-400:])
    state.setdefault("fedora", {})["sftp_user"] = "e2e-sftp"
    state["fedora"]["sftp_password"] = password
    STATE.write_text(json.dumps(state, indent=2))
    STATE.chmod(0o600)


def main():
    certificates = [stack_certificate()]
    minio = CERTS / "minio/public.crt"
    if minio.exists():
        certificates.append(minio)
    trust_on_windows(certificates)
    print("windows certificates trusted")
    set_sftp_password()
    print("sftp credential set")


if __name__ == "__main__":
    main()

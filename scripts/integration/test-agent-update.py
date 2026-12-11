import base64
import hashlib
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import threading
import unittest
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

ROOT = pathlib.Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "agent-update.py"
PASSWORD = "test-password-123"
USERNAME = "admin"


def der_to_raw(der):
    assert der[0] == 0x30
    body = der[2:]
    assert body[0] == 0x02
    rlen = body[1]
    r = body[2:2 + rlen].lstrip(b"\x00").rjust(32, b"\x00")
    rest = body[2 + rlen:]
    assert rest[0] == 0x02
    slen = rest[1]
    s = rest[2:2 + slen].lstrip(b"\x00").rjust(32, b"\x00")
    assert len(r) == 32 and len(s) == 32
    return r + s


def raw_to_der(raw):
    def integer(part):
        part = part.lstrip(b"\x00") or b"\x00"
        if part[0] & 0x80:
            part = b"\x00" + part
        return b"\x02" + bytes([len(part)]) + part
    body = integer(raw[:32]) + integer(raw[32:])
    return b"\x30" + bytes([len(body)]) + body


class FakeApi(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def send_json(self, code, obj):
        data = json.dumps(obj).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Set-Cookie", "bp-session=fake; Path=/")
        self.end_headers()
        self.wfile.write(data)

    def read_body(self):
        length = int(self.headers.get("Content-Length") or 0)
        return self.rfile.read(length) if length else b""

    def authed(self):
        return "bp-session=fake" in (self.headers.get("Cookie") or "")

    def do_GET(self):
        if self.path == "/api/auth/antiforgery":
            self.send_json(200, {"headerName": "X-CSRF-TOKEN", "requestToken": "csrf-token"})
        elif self.path.startswith("/api/agent/updates/manifest"):
            if not (self.headers.get("Authorization") or "").startswith("BackupAgent "):
                self.send_json(401, {"error": "unauthorized"})
            elif self.server.release is None:
                self.send_json(404, {"error": "no_update_available"})
            else:
                self.send_json(200, self.server.release)
        else:
            self.send_json(404, {"error": "not_found"})

    def do_POST(self):
        if self.path == "/api/auth/login":
            body = json.loads(self.read_body())
            if body.get("loginIdentifier") == USERNAME and body.get("password") == PASSWORD:
                self.send_response(204); self.send_header("Set-Cookie", "bp-session=fake; Path=/"); self.send_header("Content-Length", "0"); self.end_headers()
            else:
                self.send_json(401, {"error": "invalid_credentials"})
            return
        if self.path == "/api/platform/agent-updates":
            if not self.authed() or self.headers.get("X-CSRF-TOKEN") != "csrf-token":
                self.send_json(401, {"error": "unauthorized"})
                return
            manifest = json.loads(base64.b64decode(self.headers.get("X-Agent-Update-Manifest")))
            payload = manifest["payload"]
            pkg = self.read_body()
            if hashlib.sha256(pkg).hexdigest() != payload["packageSha256"] or len(pkg) != payload["packageSize"]:
                self.send_json(400, {"error": "package_hash_mismatch"})
                return
            canonical = (
                f"{payload['platform']}:{payload['version']}:{payload['minimumSupportedVersion']}:"
                f"{payload['packageSha256'].lower()}:{payload['packageSize']}:{payload['downloadUrl']}:"
                f"{int(__import__('datetime').datetime.fromisoformat(payload['publishedAt']).timestamp())}"
            ).encode()
            sig_path = os.path.join(self.server.tmp, "sig.der")
            pathlib.Path(sig_path).write_bytes(raw_to_der(base64.b64decode(manifest["signatureBase64"])))
            result = subprocess.run(
                ["openssl", "dgst", "-sha256", "-verify", self.server.pub_path, "-signature", sig_path],
                input=canonical, capture_output=True)
            if result.returncode != 0:
                self.send_json(400, {"error": "invalid_manifest_signature"})
                return
            if manifest["keyId"] != "release":
                self.send_json(400, {"error": "untrusted_signing_key"})
                return
            self.server.release = manifest
            self.server.retired = False
            self.send_json(201, manifest)
            return
        self.send_json(404, {"error": "not_found"})

    def do_PUT(self):
        self.retirement(True)

    def do_DELETE(self):
        self.retirement(False)

    def retirement(self, retired):
        if not self.authed() or self.headers.get("X-CSRF-TOKEN") != "csrf-token":
            self.send_json(401, {"error": "unauthorized"})
            return
        prefix = "/api/platform/agent-updates/"
        if not self.path.startswith(prefix) or not self.path.endswith("/retirement"):
            self.send_json(404, {"error": "not_found"})
            return
        if self.server.release is None:
            self.send_json(404, {"error": "release_not_found"})
            return
        self.server.retired = retired
        if retired:
            self.server.hidden_release = self.server.release
            self.server.release = None
        else:
            self.server.release = self.server.hidden_release
        self.send_response(204)
        self.send_header("Content-Length", "0")
        self.end_headers()


def run_script(args, env_extra):
    env = {**os.environ, **env_extra}
    return subprocess.run([sys.executable, str(SCRIPT), *args], capture_output=True, text=True, env=env)


class AgentUpdateScriptTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="bp-agent-update-test-")
        self.key_path = os.path.join(self.tmp, "release.key")
        self.pub_path = os.path.join(self.tmp, "release.pub")
        subprocess.run(["openssl", "ecparam", "-genkey", "-name", "prime256v1", "-noout", "-out", self.key_path], check=True, capture_output=True)
        subprocess.run(["openssl", "ec", "-in", self.key_path, "-pubout", "-out", self.pub_path], check=True, capture_output=True)
        self.package = pathlib.Path(self.tmp, "package.bin")
        self.package.write_bytes(b"fake agent package bytes")
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), FakeApi)
        self.server.release = None
        self.server.retired = False
        self.server.hidden_release = None
        self.server.tmp = self.tmp
        self.server.pub_path = self.pub_path
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.base = f"http://127.0.0.1:{self.server.server_address[1]}"
        self.env = {"BP_AGENT_UPDATE_ADMIN_PASSWORD": PASSWORD}

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()
        subprocess.run(["rm", "-rf", self.tmp])

    def agent_manifest_status(self):
        req = urllib.request.Request(
            f"{self.base}/api/agent/updates/manifest?platform=linux-x64",
            headers={"Authorization": "BackupAgent test-credential.test-secret"})
        try:
            with urllib.request.urlopen(req, timeout=10) as resp:
                return resp.status, json.loads(resp.read())
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read())

    def test_publish_signs_manifest_and_retire_hides_it_from_agent(self):
        result = run_script([
            "publish", "--server", self.base, "--package", str(self.package),
            "--platform", "linux-x64", "--version", "2.0.0", "--min-supported", "1.1.0",
            "--key", self.key_path, "--key-id", "release", "--username", USERNAME,
        ], self.env)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        status, manifest = self.agent_manifest_status()
        self.assertEqual(status, 200)
        self.assertEqual(manifest["payload"]["version"], "2.0.0")
        result = run_script([
            "retire", "--server", self.base, "--platform", "linux-x64",
            "--version", "2.0.0", "--username", USERNAME,
        ], self.env)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        status, _ = self.agent_manifest_status()
        self.assertEqual(status, 404)

    def test_publish_rejects_retired_series_version_before_calling_api(self):
        result = run_script([
            "publish", "--server", self.base, "--package", str(self.package),
            "--platform", "linux-x64", "--version", "1.0.5", "--min-supported", "0.0.0",
            "--key", self.key_path, "--username", USERNAME,
        ], self.env)
        self.assertNotEqual(result.returncode, 0)
        self.assertIsNone(self.server.release)


if __name__ == "__main__":
    unittest.main(verbosity=2)

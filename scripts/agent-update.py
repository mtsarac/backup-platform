#!/usr/bin/env python3
import argparse
import base64
import datetime
import hashlib
import http.cookiejar
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import ssl
import urllib.error
import urllib.parse
import urllib.request

PLATFORMS = ("linux-x64", "linux-arm64", "win-x64")
MAX_PACKAGE_SIZE = 256 * 1024 * 1024


def fail(message):
    print(f"Error: {message}", file=sys.stderr)
    sys.exit(1)


def parse_version(value, name):
    parts = value.split(".")
    if not 2 <= len(parts) <= 4 or any(not p.isdigit() or (len(p) > 1 and p.startswith("0")) for p in parts):
        fail(f"{name} must be a numeric version like 2.0.0, got: {value}")
    return tuple(int(p) for p in parts)


def padded(version):
    return version + (0,) * (4 - len(version))


def der_to_raw(der):
    if len(der) < 8 or der[0] != 0x30:
        fail("openssl returned an unexpected signature encoding")
    body = der[2:]
    if der[1] & 0x80:
        fail("openssl returned an unexpected signature encoding")
    values = []
    offset = 0
    for _ in range(2):
        if body[offset] != 0x02:
            fail("openssl returned an unexpected signature encoding")
        length = body[offset + 1]
        values.append(body[offset + 2:offset + 2 + length])
        offset += 2 + length
    raw = b""
    for value in values:
        value = value.lstrip(b"\x00")
        if len(value) > 32:
            fail("signing key is not ECDSA P-256")
        raw += value.rjust(32, b"\x00")
    return raw


def sign_canonical(canonical, key_path):
    if not pathlib.Path(key_path).is_file():
        fail(f"signing key not found: {key_path}")
    with tempfile.NamedTemporaryFile(delete=False) as tmp:
        sig_path = tmp.name
    try:
        env = {**os.environ, "OPENSSL_CONF": "/dev/null"}
        result = subprocess.run(
            ["openssl", "dgst", "-sha256", "-sign", str(key_path), "-out", sig_path],
            input=canonical, capture_output=True, env=env)
        if result.returncode != 0:
            fail(f"openssl signing failed: {result.stderr.decode(errors='replace').strip()}")
        return der_to_raw(pathlib.Path(sig_path).read_bytes())
    finally:
        pathlib.Path(sig_path).unlink(missing_ok=True)


class Session:
    def __init__(self, server, username, password, ca_bundle):
        self.server = server.rstrip("/")
        self.username = username
        self.password = password
        self.context = None
        if ca_bundle:
            self.context = ssl.create_default_context(cafile=ca_bundle)
        self.jar = http.cookiejar.CookieJar()
        self.opener = urllib.request.build_opener(
            urllib.request.HTTPCookieProcessor(self.jar),
            urllib.request.HTTPSHandler(context=self.context) if self.context else urllib.request.HTTPSHandler())
        self.csrf_header = None
        self.csrf_token = None

    def request(self, method, path, body=None, headers=None):
        req = urllib.request.Request(self.server + path, data=body, method=method,
                                       headers=headers or {})
        try:
            with self.opener.open(req, timeout=300) as resp:
                data = resp.read()
                return resp.status, data
        except urllib.error.HTTPError as e:
            return e.code, e.read()

    def refresh_csrf(self):
        status, data = self.request("GET", "/api/auth/antiforgery")
        if status != 200:
            fail(f"antiforgery request failed with HTTP {status}: {data.decode(errors='replace')[:200]}")
        token = json.loads(data)
        self.csrf_header = token["headerName"]
        self.csrf_token = token["requestToken"]

    def login(self):
        self.refresh_csrf()
        body = json.dumps({"loginIdentifier": self.username, "password": self.password}).encode()
        status, data = self.request("POST", "/api/auth/login", body,
                                     {"Content-Type": "application/json", self.csrf_header: self.csrf_token})
        if status == 200:
            fail(f"login requires a second step the script cannot do: {data.decode(errors='replace')[:200]}")
        if status != 204:
            fail(f"login failed with HTTP {status}: {data.decode(errors='replace')[:200]}")
        self.refresh_csrf()

    def mutation_headers(self, extra=None):
        headers = {self.csrf_header: self.csrf_token}
        if extra:
            headers.update(extra)
        return headers


def checked(session, method, path, body=None, headers=None, ok=(200, 201, 204)):
    status, data = session.request(method, path, body, headers)
    if status not in ok:
        fail(f"{method} {path} failed with HTTP {status}: {data.decode(errors='replace')[:500]}")
    return status, data


def publish(args, session):
    package_path = pathlib.Path(args.package)
    if not package_path.is_file():
        fail(f"package not found: {package_path}")
    package = package_path.read_bytes()
    if not package or len(package) > MAX_PACKAGE_SIZE:
        fail(f"package must be between 1 and {MAX_PACKAGE_SIZE} bytes")
    now = datetime.datetime.now(datetime.timezone.utc)
    sha = hashlib.sha256(package).hexdigest()
    download_url = f"{session.server}/api/agent/updates/packages/{args.platform}/{args.version}"
    canonical = f"{args.platform}:{args.version}:{args.min_supported}:{sha}:{len(package)}:{download_url}:{int(now.timestamp())}".encode()
    signature = sign_canonical(canonical, args.key)
    manifest = {
        "payload": {
            "version": args.version,
            "platform": args.platform,
            "minimumSupportedVersion": args.min_supported,
            "packageSha256": sha,
            "packageSize": len(package),
            "downloadUrl": download_url,
            "publishedAt": now.isoformat(),
        },
        "keyId": args.key_id,
        "signatureBase64": base64.b64encode(signature).decode(),
    }
    header = base64.b64encode(json.dumps(manifest).encode()).decode()
    session.login()
    status, data = checked(session, "POST", "/api/platform/agent-updates", package,
                            session.mutation_headers({
                                "Content-Type": "application/octet-stream",
                                "X-Agent-Update-Manifest": header,
                            }))
    print(f"Published {args.platform} {args.version} (HTTP {status})")
    print(data.decode(errors="replace"))


def retirement(args, session, retired):
    parse_version(args.version, "--version")
    session.login()
    method = "PUT" if retired else "DELETE"
    path = f"/api/platform/agent-updates/{args.platform}/{args.version}/retirement"
    status, _ = checked(session, method, path, None, session.mutation_headers(),
                        ok=(204,))
    verb = "Retired" if retired else "Restored"
    print(f"{verb} {args.platform} {args.version} (HTTP {status})")


def main(argv=None):
    parser = argparse.ArgumentParser(description="Publish or retire a signed agent update release.")
    sub = parser.add_subparsers(dest="command", required=True)

    def common(p):
        p.add_argument("--server", required=True, help="API base URL, e.g. https://backup.example.com")
        p.add_argument("--username", required=True, help="PlatformAdmin login identifier")
        p.add_argument("--password-env", default="BP_AGENT_UPDATE_ADMIN_PASSWORD",
                       help="environment variable holding the password (default BP_AGENT_UPDATE_ADMIN_PASSWORD)")
        p.add_argument("--ca-bundle", help="CA bundle file for server TLS verification")

    pub = sub.add_parser("publish", help="publish a signed release package")
    common(pub)
    pub.add_argument("--package", required=True)
    pub.add_argument("--platform", required=True, choices=PLATFORMS)
    pub.add_argument("--version", required=True)
    pub.add_argument("--min-supported", required=True)
    pub.add_argument("--key", required=True, help="ECDSA P-256 private key PEM used for signing")
    pub.add_argument("--key-id", default="release", help="key id trusted by the server (default release)")

    for name, help_text in (("retire", "hide a published release from agents"), ("restore", "make a retired release available again")):
        cmd = sub.add_parser(name, help=help_text)
        common(cmd)
        cmd.add_argument("--platform", required=True, choices=PLATFORMS)
        cmd.add_argument("--version", required=True)

    args = parser.parse_args(argv)
    password = os.environ.get(args.password_env)
    if not password:
        fail(f"password environment variable {args.password_env} is not set")

    if args.command == "publish":
        version = parse_version(args.version, "--version")
        minimum = parse_version(args.min_supported, "--min-supported")
        if padded(minimum) > padded(version):
            fail("--min-supported must not be greater than --version")
        if version[:2] == (1, 0):
            fail("1.0.x releases are retired and cannot be published")

    session = Session(args.server, args.username, password, args.ca_bundle)
    if args.command == "publish":
        publish(args, session)
    else:
        retirement(args, session, retired=args.command == "retire")


if __name__ == "__main__":
    main()

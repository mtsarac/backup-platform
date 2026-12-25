"""SMB credential issuance and access on the Windows VM share: each refusal on its own and the residual access.

Same lab, needs and lock as smb_vm.py:

  flock /tmp/bp-heavy.lock python3 scripts/e2e/smb_access.py --agent-dir DIR --record docs/e2e/results/NAME.md
"""
import datetime
import hashlib
import os
import secrets
import subprocess
import time
import uuid

import api
import claim_load
import smb_vm
from smb_vm import ACCOUNT, SHARE, powershell, powershell_command, run, wait_for

SHARE_SECONDS = 60
TITLE = "SMB credential issuance, refusal and residual access on a Windows share"
CRITERIA = [
    ("A1", "Host readiness is verified before the run: VM running, SSH, SMB port, encrypted share reachable"),
    ("A2", "A file backup to the Windows share succeeds with the smb flag on"),
    ("A3", "Terminal run: the same request is issued while the attempt is live and refused once it is terminal"),
    ("A4", "Expired lease: the same request is issued before the lease ends and refused after it"),
    ("A5", "SMB flag off: the same request is issued with the flag on and refused with it off, under a live lease"),
    ("A6", "Agent revocation: the same request is issued before the agent is revoked and refused after it, under a live lease"),
    ("A7", "Share expiry: an SMB artifact downloads through a share before it expires and is refused after"),
    ("A8", "Share revocation: an SMB artifact downloads through a share before it is revoked and is refused after"),
    ("A9", "Residual access: an issued credential still opens the share after revocation and after its stated expiry"),
    ("A10", "Disabling the account or changing its password on the server ends new access with an issued credential"),
    ("A11", "The VM is shut down after the run"),
]
notes = []


def now():
    return datetime.datetime.now(datetime.timezone.utc)


def moment(text):
    return datetime.datetime.fromisoformat(text.replace("Z", "+00:00"))


def refusal_reasons(entries, operation_id):
    return [entry["details"].get("reason") for entry in entries
            if entry["action"] == "agent.access_grant_refused" and entry["details"].get("operationId") == operation_id]


class ProtocolAgent:
    def __init__(self, lab, capabilities):
        token = lab.call("POST", "/agent-enrollment-tokens", {}).json()["token"]
        self.client = claim_load.enroll_session(0, None)
        enrolled = self.client.post(api.BASE + "/api/agent/enroll", headers=claim_load.PROTOCOL, timeout=60, verify=False, json={
            "enrollmentToken": token, "installationId": str(uuid.uuid4()), "agentVersion": "1.2.3", "protocolVersion": "1.0",
            "platform": "linux", "hostName": f"smb-access-{uuid.uuid4().hex[:6]}", "capabilities": []})
        assert enrolled.status_code in (200, 201), f"protocol agent enrollment answered {enrolled.status_code}"
        credential = enrolled.json()["credential"]
        self.id = enrolled.json()["agentId"]
        self.headers = {**claim_load.PROTOCOL,
                        "Authorization": f"BackupAgent {credential['credentialId'].replace('-', '')}.{credential['secret']}"}
        claim_load.sync_capabilities(self.client, self.headers, capabilities)

    def post(self, path, body=None, headers=None):
        return self.client.post(api.BASE + path, json=body, headers={**self.headers, **(headers or {})}, timeout=120, verify=False)

    def claim(self, kind):
        def probe():
            response = self.client.get(api.BASE + "/api/agent/tasks", headers=self.headers, timeout=120, verify=False)
            if response.status_code == 429:
                return None
            assert response.status_code == 200, f"the task poll answered {response.status_code}"
            return next((task[kind] for task in response.json()["tasks"] if task.get(kind)), None)
        return wait_for(f"a {kind} task", probe, 180, 5)


class Attempt:
    def __init__(self, agent, kind, task, connection):
        self.agent, self.kind = agent, kind
        self.id, self.lease = task["attemptId"], task["leaseToken"]
        self.base = f"/api/agent/{'tasks' if kind == 'backup' else 'restores'}/{self.id}"
        self.storage = f"/api/agent/{'tasks' if kind == 'backup' else 'restore-tasks'}/{self.id}/storage/access"
        self.headers = {"X-Task-Lease": self.lease}
        if kind == "backup":
            self.headers["X-Storage-Destination"] = connection
        else:
            self.headers.update({"X-Restore-Operation": task["operationId"], "X-Restore-Artifact": task["parts"][0]["artifactId"]})
        self.operation = self.id if kind == "backup" else task["operationId"]
        started = agent.post(f"{self.base}/start", {"leaseToken": self.lease, "softwareVersion": "1.2.3",
                                                    "protocolVersion": "1.0", "platform": "linux"})
        assert started.status_code == 200, f"{kind} start answered {started.status_code}"
        self.expires = moment(started.json()["leaseExpiresAt"])

    def access(self):
        return self.agent.post(self.storage, headers=self.headers)

    def issued(self):
        response = self.access()
        assert response.status_code == 200, f"{self.kind} access answered {response.status_code} {response.text[:200]} before the change"
        body = response.json()
        assert body["username"] == ACCOUNT and body["password"] and body["path"], f"{self.kind} access carried no SMB credential"
        assert response.headers.get("Cache-Control") == "no-store", "the credential response can be cached"
        return body

    def renew(self):
        response = self.agent.post(f"{self.base}/lease", {"leaseToken": self.lease})
        assert response.status_code == 200, f"{self.kind} lease renewal answered {response.status_code}"
        self.expires = moment(response.json()["leaseExpiresAt"])

    def finish(self):
        body = {"leaseToken": self.lease, "status": "Cancelled", "failureCode": "Cancelled"}
        body.update({"destinations": []} if self.kind == "backup" else {"targetState": "NotModified"})
        response = self.agent.post(f"{self.base}/complete", body)
        assert response.status_code in (200, 204), f"{self.kind} completion answered {response.status_code} {response.text[:200]}"


class Access:
    def __init__(self, lab, platform, connection, artifact, capabilities):
        self.lab, self.platform, self.connection, self.artifact, self.capabilities = lab, platform, connection, artifact, capabilities

    def attempts(self):
        writer, reader = (ProtocolAgent(self.lab, self.capabilities) for _ in range(2))
        job = self.lab.job(f"smb-access-{uuid.uuid4().hex[:6]}", ["small"], self.connection, writer.id)
        self.lab.call("POST", f"/backup-jobs/{job}/runs", {})
        backup = Attempt(writer, "backup", writer.claim("backup"), self.connection)
        self.lab.call("POST", f"/backup-artifacts/{self.artifact}/restore", self.lab.restore_request(reader.id, "never-written"))
        return [backup, Attempt(reader, "restore", reader.claim("restore"), self.connection)]

    def refused(self, attempt, status, error, reason):
        response = attempt.access()
        body = response.json() if response.content else {}
        assert response.status_code == status, f"{attempt.kind} access answered {response.status_code} after the change"
        assert "password" not in body, "a refusal carried a credential"
        assert error is None or body.get("error") == error, f"{attempt.kind} refusal was {body.get('error')}, expected {error}"
        if reason:
            entries = claim_load.call(self.platform, "GET", "/api/platform/audit?pageSize=100")["items"]
            seen = refusal_reasons(entries, attempt.operation)
            assert seen == [reason], f"{attempt.kind} refusal was audited as {seen}, expected {reason}"
        return f"{attempt.kind} {status}{f' {error}' if error else ''}{f' audited {reason}' if reason else ''}"

    def terminal(self):
        attempts = self.attempts()
        outcomes = []
        for attempt in attempts:
            attempt.issued()
            attempt.finish()
            assert attempt.expires > now(), "the lease also ran out, the refusal would have two reasons"
            outcomes.append(self.refused(attempt, 409, "lease_conflict", "LeaseConflict"))
        return f"issued while live, then completed as Cancelled with the lease time still running: {', '.join(outcomes)}"

    def expired(self):
        attempts = self.attempts()
        for attempt in attempts:
            attempt.issued()
        time.sleep(max(0, (max(attempt.expires for attempt in attempts) - now()).total_seconds()) + 2)
        outcomes = [self.refused(attempt, 409, "lease_conflict", "Expiry") for attempt in attempts]
        return f"issued, then the lease was left unrenewed until it ended: {', '.join(outcomes)}"

    def flag_off(self):
        attempts = self.attempts()
        for attempt in attempts:
            attempt.issued()
        for attempt in attempts:
            attempt.renew()
        self.lab.set_flag(False)
        for attempt in attempts:
            attempt.renew()
        outcomes = [self.refused(attempt, 404, "feature_disabled", "FeatureDisabled") for attempt in attempts]
        self.lab.set_flag(True)
        for attempt in attempts:
            attempt.renew()
            attempt.issued()
            attempt.finish()
        return f"issued with the flag on, refused with it off while lease renewal still answered 200: {', '.join(outcomes)}; issued again with the flag back on"

    def revoked(self):
        attempts = self.attempts()
        credential, _ = [attempt.issued() for attempt in attempts]
        for attempt in attempts:
            self.lab.call("POST", f"/agents/{attempt.agent.id}/revoke", {})
        assert all(attempt.expires > now() for attempt in attempts), "a lease ran out, the refusal would have two reasons"
        outcomes = [self.refused(attempt, 401, None, None) for attempt in attempts]
        return credential, f"issued, then the agent holding the lease was revoked with the lease time still running: {', '.join(outcomes)}"


class Shares:
    def __init__(self, tenant, artifact, checksum):
        self.tenant, self.artifact, self.checksum = tenant, artifact, checksum
        self.admin = api.login()

    def request(self, method, path, body=None):
        return self.admin.request(method, api.BASE + path, json=body, timeout=120, headers={"Idempotency-Key": uuid.uuid4().hex})

    def create(self, seconds):
        response = self.request("POST", "/api/platform/backup-shares", {
            "tenantId": self.tenant, "artifactId": self.artifact, "duration": str(datetime.timedelta(seconds=seconds)), "reason": "smb lab"})
        assert response.status_code == 201, f"share creation answered {response.status_code} {response.text[:200]}"
        return response.json()["id"]

    def prepare(self, share):
        return self.request("POST", f"/api/tenants/{self.tenant}/backup-artifacts/{self.artifact}/downloads", {"shareId": share})

    def download(self, share):
        prepared = self.prepare(share)
        assert prepared.status_code == 200, f"download preparation answered {prepared.status_code} {prepared.text[:200]}"
        content = self.request("GET", prepared.json()["downloadUrl"])
        assert content.status_code == 200, f"the download answered {content.status_code} {content.text[:200]}"
        assert hashlib.sha256(content.content).hexdigest() == self.checksum, "the downloaded bytes differ from the artifact"
        return len(content.content)

    def refused(self, share, pending, error):
        response = self.prepare(share)
        assert response.status_code == 403 and response.json()["error"] == error, \
            f"preparation answered {response.status_code} {response.text[:200]}, expected {error}"
        started = self.request("GET", pending)
        assert started.status_code == 403, f"a download prepared before the change answered {started.status_code}"
        return f"new download answered 403 {error}, one prepared before the change answered {started.status_code}"

    def pending(self, share):
        prepared = self.prepare(share)
        assert prepared.status_code == 200, f"download preparation answered {prepared.status_code}"
        return prepared.json()["downloadUrl"]

    def expiry(self):
        share = self.create(SHARE_SECONDS)
        created = time.time()
        size = self.download(share)
        pending = self.pending(share)
        time.sleep(max(0, SHARE_SECONDS - (time.time() - created)) + 2)
        return f"{size} bytes downloaded with a matching SHA-256, then after {SHARE_SECONDS} seconds: {self.refused(share, pending, 'share_expired')}"

    def revocation(self):
        share = self.create(3600)
        size = self.download(share)
        pending = self.pending(share)
        response = self.request("POST", f"/api/tenants/{self.tenant}/backup-shares/{share}/revoke", {})
        assert response.status_code in (200, 204), f"revocation answered {response.status_code} {response.text[:200]}"
        return f"{size} bytes downloaded with a matching SHA-256, then after revocation: {self.refused(share, pending, 'share_revoked')}"


def auth_file(lab, name, password):
    path = lab.work / name
    path.touch(mode=0o600)
    path.write_text(f"username={ACCOUNT}\npassword={password}\n")
    return path


def smb(lab, auth, command):
    return subprocess.run(["smbclient", f"//{lab.host}/{SHARE}", "-A", str(auth), "-c", command],
                          capture_output=True, text=True, timeout=120, cwd=lab.work)


def refused_by_server(done, status):
    assert done.returncode != 0 and status in done.stdout + done.stderr, \
        f"expected {status}, smbclient exited {done.returncode}: {(done.stdout + done.stderr)[-200:]}"
    return status


def residual(lab, issued, published, checksum):
    time.sleep(max(0, (moment(issued["expiresAt"]) - now()).total_seconds()) + 2)
    auth = auth_file(lab, "issued.auth", issued["password"])
    run_path = issued["path"].replace("\\", "/")
    assert run_path.startswith("tenants/") and all(path.startswith("tenants/") for path in published), "the paths are not comparable"
    outside = next(path for path in published if not path.startswith(run_path + "/"))
    (lab.work / "probe.txt").write_text("synthetic probe\n")
    windows = outside.replace("/", "\\")
    done = smb(lab, auth, f'get "{windows}" outside.bin; put probe.txt probe.txt; del probe.txt')
    assert done.returncode == 0, f"the issued credential was refused: {done.stdout[-200:]}"
    assert hashlib.sha256((lab.work / "outside.bin").read_bytes()).hexdigest() == checksum, "the file read outside the run path differs"
    age = int((now() - moment(issued["expiresAt"])).total_seconds())
    return auth, (f"the credential issued to the agent before it was revoked, used {age} seconds after its own stated expiry, "
                  "read a file of another run outside its run path and wrote and deleted a file on the share")


class HeldSession:
    def __init__(self, lab, auth, remote):
        self.work, self.remote, self.step = lab.work, remote, 0
        with (self.work / "held.log").open("w") as log:
            self.process = subprocess.Popen(["smbclient", f"//{lab.host}/{SHARE}", "-A", str(auth)],
                                            cwd=self.work, stdin=subprocess.PIPE, stdout=log, stderr=subprocess.STDOUT, text=True)

    def read(self):
        target, marker = self.work / f"held-{self.step}", self.work / f"held-{self.step}.done"
        self.step += 1
        for line in (f'get "{self.remote}" {target.name}\n', f"!touch {marker.name}\n"):
            if self.process.poll() is None:
                self.process.stdin.write(line)
                self.process.stdin.flush()
                time.sleep(2)
        wait_for("the held session to answer", lambda: marker.exists() or self.process.poll() is not None, 120, 0.2)
        return target.is_file() and target.stat().st_size > 0

    def close(self):
        if self.process.poll() is None:
            try:
                self.process.communicate("exit\n", timeout=30)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(30)


def set_password(password):
    script = ("$p=ConvertTo-SecureString ([Console]::In.ReadLine()) -AsPlainText -Force; "
              f"Set-LocalUser -Name '{ACCOUNT}' -Password $p")
    run(powershell_command(script), input=password + "\n")


def end_access(lab, auth, published):
    remote = next(iter(published)).replace("/", "\\")
    held = HeldSession(lab, auth, remote)
    try:
        assert held.read(), "the held session could not read before the account change"

        powershell(f"Disable-LocalUser -Name '{ACCOUNT}'")
        disabled = refused_by_server(smb(lab, auth, "ls"), "NT_STATUS_ACCOUNT_DISABLED")
        survived = held.read()

        powershell(f"Get-SmbSession | Where-Object ClientUserName -like '*\\{ACCOUNT}' | Close-SmbSession -Force")
        assert not held.read() and held.process.poll() is None, \
            "the server did not end the held session: it still read, or the client exited on its own"
    finally:
        held.close()

    powershell(f"Enable-LocalUser -Name '{ACCOUNT}'")
    assert smb(lab, auth, "ls").returncode == 0, "the enabled account was refused, the next refusal would have two reasons"
    replacement = "Smb-" + secrets.token_urlsafe(18) + "1a!"
    set_password(replacement)
    old = refused_by_server(smb(lab, auth, "ls"), "NT_STATUS_LOGON_FAILURE")
    assert smb(lab, auth_file(lab, "replaced.auth", replacement), "ls").returncode == 0, "the new password was refused"
    open_session = "still read a file" if survived else "could no longer read"
    notes.extend([
        "## Ending access on the server", "",
        f"- Disable the account (Disable-LocalUser) or change its password (Set-LocalUser). New sessions are then refused ({disabled} after disabling, {old} with the old password).",
        f"- A session opened before the account was disabled {open_session} after it. Close it with Get-SmbSession and Close-SmbSession.",
        "- Re-enter the new password in the platform connection afterwards, or backups to the share fail.", ""])
    return (f"new session refused {disabled} when disabled and {old} with the old password after a change; "
            f"the session opened earlier {open_session} until Close-SmbSession ended it")


def scenario(lab, record):
    _, before = smb_vm.start_lab(lab, record, "A1")
    platform, tenant = smb_vm.create_tenant(lab)
    lab.set_flag(True)
    if "smb" not in [item["providerType"] for item in lab.get("/storage-providers")["items"]]:
        for criterion, _ in CRITERIA[1:-1]:
            record.blocked(criterion, "the SMB access implementation is not available in this build")
        return
    connection = lab.call("POST", "/storage-connections", smb_vm.connection_request(lab)).json()["id"]
    source = lab.work / "source/small"
    source.mkdir(parents=True)
    for index in range(3):
        (source / f"file-{index}.bin").write_bytes(os.urandom(64 * 1024 + index))
    agent = smb_vm.enroll_lab_agent(lab)
    job = lab.job("smb-source", ["small"], connection, agent)
    detail = lab.finished(f"/backup-runs/{lab.call('POST', f'/backup-jobs/{job}/runs', {}).json()['id']}")
    assert detail["status"] == "Succeeded", f"backup ended {detail['status']}"
    artifact = next(item for attempt in detail["attempts"] for item in attempt["artifacts"])
    published = {path: size for path, size in lab.listing().items() if path not in before}
    assert published and not lab.unfinished(), "the share does not hold the published file only"
    capabilities = [item["identifier"] for item in lab.get(f"/agents/{agent}")["capabilities"]]
    lab.stop_agent()
    record.result("A2", "PASS", f"run Succeeded, {len(published)} published file on the share")

    access = Access(lab, platform, connection, artifact["id"], capabilities)
    record.result("A3", "PASS", access.terminal())
    record.result("A4", "PASS", access.expired())
    record.result("A5", "PASS", access.flag_off())
    issued, evidence = access.revoked()
    record.result("A6", "PASS", evidence)

    checksum = lab.get(f"/backup-artifacts/{artifact['id']}")["artifactChecksum"]
    shares = Shares(tenant["tenant"], artifact["id"], checksum)
    record.result("A7", "PASS", shares.expiry())
    record.result("A8", "PASS", shares.revocation())

    auth, evidence = residual(lab, issued, published, checksum)
    record.result("A9", "PASS", evidence)
    record.result("A10", "PASS", end_access(lab, auth, published))


NOTES = [
    "## Contract",
    "",
    "- L1 confirmed by the owner on 2026-12-25: fencing covers only the issuance of new credentials. A credential that was already issued keeps working on the SMB server until the server side changes it.",
    "- Residual lifetime of an issued credential: not limited by the platform. It works for as long as the server accepts the account password. The expiry in the response (at most 10 minutes, never past the lease) is advice to the agent, the SMB server does not enforce it. The credential is the account password of the connection.",
    "- Residual reach: everything the account can reach on the share (Change on the whole share), not only the run-scoped path in the response.",
    "- No SMB credential is ever issued through a share: the API reads the artifact itself and streams the download.",
    "",
    "## Ticket words and cases",
    "",
    "| Ticket words | Case | Criterion |",
    "|--------------|------|-----------|",
    "| terminal run | the backup or restore attempt is terminal | A3 |",
    "| expired lease | the attempt lease ended; this is also the expiry of an issued credential | A4 |",
    "| expiry | expiry of a share (expired grant) | A7 |",
    "| revocation | revocation of a share (revoked grant) and of the agent that holds the lease | A8, A6 |",
    "| SMB flag off | the smb feature flag is off | A5 |",
    "",
]


if __name__ == "__main__":
    notes.extend(NOTES)
    raise SystemExit(smb_vm.main(TITLE, CRITERIA, scenario, notes, __doc__))

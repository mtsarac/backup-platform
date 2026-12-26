"""SMB scenario on the Windows VM share: backup, restore, the smb flag, account rights and unfinished-upload removal.

Needs: images built (docker compose -p bpe2e ... build api frontend), a published linux-x64 agent, .env.e2e,
the win11 VM shut off, smbclient and ssh host alias virtual-win11. Run under the heavy lock:

  flock /tmp/bp-heavy.lock python3 scripts/e2e/smb_vm.py --agent-dir DIR --record docs/e2e/results/NAME.md

Brings up the stack and the VM, and always removes the stack, disables the account and shuts the VM down.
Raw logs stay in a temporary directory.
"""
import argparse
import base64
import hashlib
import json
import os
import re
import secrets
import shutil
import signal
import socket
import subprocess
import tempfile
import time
import traceback
import uuid
from pathlib import Path

import requests

import api
import claim_load
import lab_record

ROOT = api.ROOT
VM = "win11"
SSH = "virtual-win11"
ACCOUNT = SHARE = "bp-smb-lab"
BIG_BYTES = 96 * 1024 * 1024
THROTTLE_BYTES_PER_SECOND = 1_000_000
UPLOAD_SECONDS_BEFORE_INTERRUPTION = 20
SECONDS_WITHOUT_NETWORK = 90
SECONDS_TO_PAUSE = 180
SECONDS_HELD_OPEN = 100
SECONDS_FOR_LATE_CLEANUP = 90
TERMINAL = ("Succeeded", "Failed", "Cancelled", "AgentLost", "Skipped", "Paused")
COMPOSE = ["docker", "compose", "-p", "bpe2e", "--env-file", ".env.e2e", "-f", "docker-compose.yml",
           "-f", "e2e/compose/docker-compose.e2e-storage.yml", "-f", "e2e/compose/docker-compose.e2e-smb.yml"]
TITLE = "SMB backup, restore and unfinished-upload removal on a Windows share"
CRITERIA = [
    ("C1", "Host readiness is verified before the run: VM running, SSH, SMB port, encrypted share reachable"),
    ("C2", "With the smb flag off the provider is not offered and an SMB connection is refused"),
    ("C3", "The SMB account is in no group and reaches the one share only"),
    ("C4", "A file backup to the Windows share succeeds"),
    ("C5", "The restored files have the same SHA-256 hashes as the source"),
    ("C6", "Turning the flag off again fails closed: no new backup and no restore through the existing connection"),
    ("C7", "A killed agent leaves an unfinished upload that is removed once the paused run is cancelled and the agent is back"),
    ("C8", "After a killed agent, the run resumes, succeeds and adds only its final file to the share, with the default retry policy"),
    ("C9", "While the server still holds the earlier upload open the resumed run pauses without a second name, and succeeds once it is released"),
    ("C10", "After the VM network link is cut during an upload and restored, the run succeeds and adds only its final file to the share"),
    ("C11", "The VM is shut down after the run"),
]


def parse_listing(text):
    files, directory = {}, ""
    for line in text.splitlines():
        if line.startswith("\\"):
            directory = line.strip().replace("\\", "/")
            continue
        match = re.match(r"^  (.+?)\s+([A-Za-z]*)\s+(\d+)\s+\w{3} \w{3}\s+\d+ [\d:]{8} \d{4}$", line)
        if match and "D" not in match.group(2):
            files[f"{directory}/{match.group(1)}".lstrip("/")] = int(match.group(3))
    return files


def tree(root):
    return {path.relative_to(root).as_posix(): hashlib.sha256(path.read_bytes()).hexdigest()
            for path in sorted(Path(root).rglob("*")) if path.is_file()}


def run(command, **kwargs):
    kwargs.setdefault("capture_output", True)
    kwargs.setdefault("text", True)
    kwargs.setdefault("timeout", 600)
    done = subprocess.run(command, cwd=ROOT, **kwargs)
    if done.returncode != 0:
        raise RuntimeError(f"{command[0]} exited {done.returncode}: {(done.stderr or '')[-600:]}")
    return done.stdout


def powershell_command(script):
    encoded = base64.b64encode(script.encode("utf-16le")).decode()
    return ["ssh", "-o", "BatchMode=yes", "-o", "ConnectTimeout=10", SSH,
            f"powershell -NoProfile -NonInteractive -EncodedCommand {encoded}"]


def powershell(script):
    return run(powershell_command(script))


def powershell_file(path, stdin):
    loader = "& ([ScriptBlock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadLine()))))"
    return run(powershell_command(loader), input=base64.b64encode(path.read_bytes()).decode() + "\n" + stdin)


def wait_for(what, probe, timeout, interval=2):
    end = time.time() + timeout
    while True:
        value = probe()
        if value:
            return value
        if time.time() > end:
            raise TimeoutError(f"timed out waiting for {what}")
        time.sleep(interval)


def vm_state():
    return run(["virsh", "-c", "qemu:///system", "domstate", VM]).strip()


def vm_address():
    out = run(["virsh", "-c", "qemu:///system", "domifaddr", VM])
    match = re.search(r"ipv4\s+([\d.]+)/", out)
    return match.group(1) if match else None


def answers(command):
    return subprocess.run(command, capture_output=True, timeout=60).returncode == 0


def port_open(host, port):
    try:
        socket.create_connection((host, port), timeout=3).close()
        return True
    except OSError:
        return False


class Lab:
    def __init__(self, work, agent_dir):
        self.work = work
        self.agent_dir = agent_dir
        self.password = "Smb-" + secrets.token_urlsafe(18) + "1a!"
        self.auth = work / "smb.auth"
        self.host = None
        self.agent = None
        self.agent_runs = 0
        self.session = None
        self.base = None

    def smbclient(self, share, command):
        return subprocess.run(["smbclient", f"//{self.host}/{share}", "-A", str(self.auth), "-c", command],
                              capture_output=True, text=True, timeout=120)

    def listing(self):
        done = self.smbclient(SHARE, "recurse ON; ls")
        if done.returncode != 0:
            raise RuntimeError(f"listing the share failed: {done.stdout[-300:]}")
        return parse_listing(done.stdout)

    def compose(self, *arguments, smb=False):
        return run(COMPOSE + list(arguments), env={**os.environ, "E2E_FEATURE_SMB": str(smb).lower()})

    def set_flag(self, on):
        self.compose("up", "-d", "--no-build", "api", smb=on)
        run(["docker", "restart", "bp-frontend"])
        api.wait_ready(180)
        wait_for("the smb flag", lambda: requests.get(f"{api.BASE}/api/features", verify=False, timeout=10).json().get("smb") is on, 120)

    def call(self, method, path, body=None, expect=(200, 201, 202, 204)):
        response = self.session.request(method, self.base + path, json=body, timeout=120,
                                        headers={"Idempotency-Key": uuid.uuid4().hex})
        if expect and response.status_code not in expect:
            raise AssertionError(f"{method} {path} -> {response.status_code} {response.text[:300]}")
        return response

    def get(self, path):
        return self.call("GET", path).json()

    def finished(self, path, timeout=600):
        def probe():
            detail = self.get(path)
            return detail if detail["status"] in TERMINAL else None
        return wait_for(path.split("/")[1], probe, timeout)

    def start_agent(self):
        self.agent_runs += 1
        env = {**os.environ,
               "SSL_CERT_FILE": str(self.work / "cert.pem"),
               "Agent__Backend__BaseUri": api.BASE,
               "Agent__CredentialStoreDirectory": str(self.work / "identity"),
               "Agent__Connectivity__HeartbeatInterval": "00:00:05",
               "Agent__Connectivity__PollInterval": "00:00:05",
               "Agent__Connectivity__MinimumPollSpacing": "00:00:01",
               "Agent__Backup__Staging__Mapping": "SameHost",
               "Agent__Backup__Staging__AgentDirectory": str(self.work / "staging"),
               "Agent__Backup__Staging__Cleanup__ScanInterval": "00:00:10",
               "Agent__Backup__FileSources__smblab__RootDirectory": str(self.work / "source")}
        with (self.work / f"agent-{self.agent_runs}.log").open("w") as log:
            self.agent = subprocess.Popen([str(self.agent_dir / "BackupPlatform.Agent.Host")], cwd=self.agent_dir,
                                          env=env, stdout=log, stderr=subprocess.STDOUT)

    def stop_agent(self, how=signal.SIGTERM):
        if self.agent and self.agent.poll() is None:
            self.agent.send_signal(how)
            try:
                self.agent.wait(30)
            except subprocess.TimeoutExpired:
                self.agent.kill()
                self.agent.wait(30)

    def job(self, name, paths, connection, agent, retry=None):
        configuration = {
            "engine": "file-system", "database": "smblab", "host": "localhost", "port": None, "integratedSecurity": True,
            "databaseCredentialReference": None, "encrypt": False, "trustServerCertificate": False, "stagingReference": "default",
            "storageTarget": "default", "storagePrefix": "", "copyOnly": True, "checksumPolicy": "Required",
            "compressionPolicy": "Preferred", "requiredVerifiedReplicaCount": 1, "encryptionPolicy": "Off",
            "files": {"paths": paths, "includes": ["**"], "excludes": [], "symlinkPolicy": "Skip"},
            "destinations": [{"storageProvider": "smb", "storageConnectionId": connection, "storageExecutionLocation": "Backend",
                              "isPrimary": True}]}
        return self.call("POST", "/backup-jobs", {"name": name, "agentId": agent, "overlapPolicy": "Skip",
                                                  **({"retryPolicy": retry} if retry else {}), "configuration": configuration}).json()["id"]

    def hold_open(self, path, seconds):
        assert re.fullmatch(r"[A-Za-z0-9_./-]+", path), "unexpected characters in the upload path"
        windows = path.replace("/", "\\")
        script = (f"$held=[IO.File]::Open('C:\\{SHARE}\\{windows}','Open','ReadWrite','None'); [Console]::WriteLine('held'); "
                  f"Start-Sleep -Seconds {seconds}; $held.Close()")
        holder = subprocess.Popen(powershell_command(script), stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
        assert holder.stdout.readline().strip() == "held", "the server did not open the unfinished upload"
        return holder

    def set_link(self, state):
        interface = run(["virsh", "-c", "qemu:///system", "domiflist", VM]).split("\n")[2].split()[0]
        run(["virsh", "-c", "qemu:///system", "domif-setlink", VM, interface, state])

    def start_upload(self, job):
        earlier = self.unfinished()
        run_id = self.call("POST", f"/backup-jobs/{job}/runs", {}).json()["id"]
        wait_for("a partial upload", lambda: self.unfinished().keys() - earlier.keys(), 240, 1)
        time.sleep(UPLOAD_SECONDS_BEFORE_INTERRUPTION)
        return run_id, earlier

    def wait_for_success(self, run_id):
        seen = []

        def succeeded():
            detail = self.get(f"/backup-runs/{run_id}")
            status = detail["status"]
            if seen[-1:] != [status]:
                seen.append(status)
                print(f"run status {status} {detail.get('pauseReason') or ''}", flush=True)
            assert status not in ("Failed", "Cancelled", "AgentLost"), f"the interrupted run ended {status}"
            return status == "Succeeded"
        wait_for("the interrupted run to succeed", succeeded, 900, 2)
        return seen

    def artifact_size(self, run_id):
        attempts = self.get(f"/backup-runs/{run_id}")["attempts"]
        return next(item["sizeBytes"] for attempt in attempts for item in attempt["artifacts"])

    def unfinished(self):
        return {path: size for path, size in self.listing().items() if path.endswith(".partial")}

    def kill_mid_upload(self, job):
        run_id, earlier = self.start_upload(job)
        self.stop_agent(signal.SIGKILL)
        paused = self.finished(f"/backup-runs/{run_id}", timeout=420)
        assert paused["status"] == "Paused", f"the run ended {paused['status']} while the agent was stopped"
        left = {path: size for path, size in self.unfinished().items() if path not in earlier}
        assert len(left) == 1 and all(0 < size < BIG_BYTES for size in left.values()), f"expected one unfinished upload, saw {left}"
        return run_id, left

    def restore_request(self, agent, directory):
        return {"agentId": agent, "databaseName": "smblab", "mode": "NewDatabase",
                "target": {"host": "localhost", "port": None, "integratedSecurity": True, "databaseCredentialReference": None,
                           "encrypt": False, "trustServerCertificate": False},
                "options": {"files": {"relativeDirectory": directory}}}


def start_lab(lab, record, criterion="C1"):
    lab.compose("up", "-d", "--no-build", "postgres", "api", "frontend")
    api.wait_ready(600)
    run(["virsh", "-c", "qemu:///system", "start", VM])
    lab.host = wait_for("the VM address", vm_address, 300)
    wait_for("SSH", lambda: answers(["ssh", "-o", "BatchMode=yes", "-o", "ConnectTimeout=5", SSH, "exit 0"]), 600, 5)
    wait_for("the SMB port", lambda: port_open(lab.host, 445), 300, 5)

    provisioned = json.loads(powershell_file(ROOT / "scripts/windows/provision-smb-lab.ps1",
                                             lab.password + "\n").strip().splitlines()[-1])
    lab.auth.write_text(f"username={ACCOUNT}\npassword={lab.password}\n")
    lab.auth.chmod(0o600)
    before = lab.listing()
    assert vm_state() == "running" and provisioned["encrypted"], "the VM or the encrypted share is not ready"
    record.result(criterion, "PASS", f"virsh reports running, SSH and port 445 answered, encrypted share listed; {provisioned['system']}")

    return provisioned, before


def create_tenant(lab):
    env = api.env
    lab.compose("exec", "-T",
                "-e", f"BACKUP_PLATFORM_BOOTSTRAP_LOGIN={env['BOOTSTRAP_ADMIN_LOGIN']}",
                "-e", f"BACKUP_PLATFORM_BOOTSTRAP_PASSWORD={env['BOOTSTRAP_ADMIN_PASSWORD']}",
                "-e", "BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME=Platform Admin",
                "-e", f"BACKUP_PLATFORM_BOOTSTRAP_EMAIL={env['BOOTSTRAP_ADMIN_EMAIL']}",
                "api", "dotnet", "BackupPlatform.Api.dll", "--bootstrap-user")

    lab.compose("exec", "-T", "-u", "0", "api", "install", "-d", "-m", "0700", "-o", "app", "-g", "app", "/app/e2e-storage")
    platform = api.login()
    claim_load.call(platform, "POST", "/api/platform/storage/areas", {"name": "SMB lab central", "rootDirectory": "/app/e2e-storage"})
    stamp = uuid.uuid4().hex[:6]
    plan = claim_load.call(platform, "POST", "/api/platform/plans", {"name": f"smb-{stamp}", "unlimited": True, "enabled": True,
                                                                     "quotaPolicyReference": "default"})["planId"]
    tenant = claim_load.prepare_tenant(platform, None, 0, stamp, plan)
    lab.session, lab.base = tenant["session"], f"{api.BASE}/api/tenants/{tenant['tenant']}"
    return platform, tenant


def connection_request(lab):
    return {"providerType": "smb", "name": "smb-vm", "configuration": {"host": lab.host, "share": SHARE},
            "secret": {"username": ACCOUNT, "password": lab.password}}


def enroll_lab_agent(lab):
    work, env = lab.work, api.env
    for directory in ("identity", "staging"):
        (work / directory).mkdir(mode=0o700)

    certificate = requests.get(f"http://{env['PUBLIC_HOST']}:{env['FRONTEND_HTTP_PORT']}/cert.crt", timeout=30)
    certificate.raise_for_status()
    (work / "cert.pem").write_bytes(certificate.content)
    token_file = work / "token.json"
    token_file.touch(mode=0o600)
    token_file.write_text(json.dumps({"token": lab.call("POST", "/agent-enrollment-tokens", {}).json()["token"]}))
    run(["scripts/integration/enroll-agent.sh", "--host", str(lab.agent_dir / "BackupPlatform.Agent.Host"), "--server", api.BASE,
         "--token-file", str(token_file), "--store-directory", str(work / "identity"), "--name", "smb-lab-agent",
         "--certificate", str(work / "cert.pem")])
    token_file.unlink()
    lab.start_agent()

    def online():
        items = lab.get("/agents")
        items = items["items"] if isinstance(items, dict) else items
        return next((item["agentId"] for item in items if item.get("connectivity", item.get("status")) in ("Online", "online")), None)
    agent = wait_for("the agent", online, 180)
    wait_for("the file source capability", lambda: "file" in json.dumps(lab.get(f"/agents/{agent}")).lower(), 120)
    return agent


def scenario(lab, record):
    work = lab.work
    provisioned, before = start_lab(lab, record)
    platform, _ = create_tenant(lab)

    connection_body = connection_request(lab)
    offered = lambda: [item["providerType"] for item in lab.get("/storage-providers")["items"]]
    assert "smb" not in offered(), "the provider list offers smb while the flag is off"
    refused = lab.call("POST", "/storage-connections", connection_body, expect=())
    assert refused.status_code == 404 and refused.json()["error"] == "feature_disabled", \
        f"an SMB connection was answered with {refused.status_code} while the flag is off"
    record.result("C2", "PASS", "provider absent from the list and connection creation answered 404")

    lab.set_flag(True)
    assert "smb" in offered(), "the provider list does not offer smb while the flag is on"
    assert provisioned["groups"] in ([], None), f"the account is in groups: {provisioned['groups']}"
    assert provisioned["shareAccess"] == [f"{ACCOUNT}:Allow:Change"], f"share access is {provisioned['shareAccess']}"
    assert {"C$", "ADMIN$"} <= set(provisioned["otherShares"]), "the administrative shares were not probed"
    reachable = [name for name in provisioned["otherShares"] if lab.smbclient(name, "ls").returncode == 0]
    assert not reachable, f"the account also reaches {reachable}"
    record.result("C3", "PASS", f"no group membership, the share grants Change to this account only, "
                                f"{len(provisioned['otherShares'])} other shares including C$ refused")

    connection = lab.call("POST", "/storage-connections", connection_body).json()["id"]
    source = work / "source"
    (source / "small/nested").mkdir(parents=True)
    (source / "big").mkdir()
    for index in range(20):
        (source / f"small/file-{index}.bin").write_bytes(os.urandom(64 * 1024 + index))
    (source / "small/nested/unicode-ğüş.txt").write_text("synthetic content\n", encoding="utf-8")
    (source / "big/random.bin").write_bytes(os.urandom(BIG_BYTES))
    agent = enroll_lab_agent(lab)

    small = lab.job("smb-small", ["small"], connection, agent)
    detail = lab.finished(f"/backup-runs/{lab.call('POST', f'/backup-jobs/{small}/runs', {}).json()['id']}")
    assert detail["status"] == "Succeeded", f"backup ended {detail['status']}: {json.dumps(detail)[:900]}"
    artifact = next(item for attempt in detail["attempts"] for item in attempt["artifacts"])
    stored = {path: size for path, size in lab.listing().items() if path not in before}
    assert stored and not any(path.endswith(".partial") for path in stored), f"unexpected files on the share: {list(stored)}"
    record.result("C4", "PASS", f"run Succeeded and {len(stored)} published file on the share, no partial")

    restored = lab.finished(f"/restores/{restore_id(lab.call('POST', f'/backup-artifacts/{artifact['id']}/restore', lab.restore_request(agent, 'restored')))}")
    assert restored["status"] == "Succeeded", f"restore ended {restored['status']}: {json.dumps(restored)[:900]}"
    wanted, got = tree(source / "small"), tree(source / "restored")
    got = {path.removeprefix("small/"): digest for path, digest in got.items()}
    assert got == wanted, f"restored tree differs: missing {sorted(set(wanted) - set(got))}, extra {sorted(set(got) - set(wanted))}"
    record.result("C5", "PASS", f"{len(wanted)} of {len(wanted)} restored files match by SHA-256")

    lab.set_flag(False)
    on_share = lab.listing()
    started = lab.call("POST", f"/backup-jobs/{small}/runs", {}, expect=())
    if started.ok:
        ended = lab.finished(f"/backup-runs/{started.json()['id']}")
        assert ended["status"] == "Failed", f"a backup to SMB ended {ended['status']} while the flag is off"
        backup_outcome = f"run ended {ended['status']}"
    else:
        assert started.status_code == 409, f"the run request answered {started.status_code}"
        backup_outcome = f"run request answered {started.status_code}"
    retried = lab.call("POST", f"/backup-artifacts/{artifact['id']}/restore", lab.restore_request(agent, "refused"), expect=())
    if retried.ok:
        ended = lab.finished(f"/restores/{restore_id(retried)}")
        assert ended["status"] == "Failed", f"a restore from SMB ended {ended['status']} while the flag is off"
        restore_outcome = f"restore ended {ended['status']}"
    else:
        restore_outcome = f"restore request answered {retried.status_code}"
    assert not (source / "refused").exists() or not tree(source / "refused"), "files were restored while the flag is off"
    assert lab.listing() == on_share, "the share changed while the flag is off"
    record.result("C6", "PASS", f"{backup_outcome}, {restore_outcome}, no file added, removed or resized on the share")

    lab.set_flag(True)
    lab.call("PUT", "/upload-bandwidth/tenant", {"bytesPerSecond": THROTTLE_BYTES_PER_SECOND})
    published = lab.listing()
    cancelled_job = lab.job("smb-cancelled", ["big"], connection, agent, retry={"maxAttempts": 1})
    run_id, left = lab.kill_mid_upload(cancelled_job)
    lab.call("POST", f"/backup-runs/{run_id}/cancel", {})
    assert lab.finished(f"/backup-runs/{run_id}")["status"] == "Cancelled", "the paused run was not cancelled"
    assert left.keys() <= lab.listing().keys(), "the unfinished upload was gone before the agent came back"
    lab.start_agent()
    wait_for("the unfinished upload to be removed", lambda: not left.keys() & lab.listing().keys(), 300, 5)
    after = lab.listing()
    assert after == published, f"the cleanup changed other files: {set(published) ^ set(after)}"

    attempts = {attempt["id"] for attempt in lab.get(f"/backup-runs/{run_id}")["attempts"]}

    def cleaned():
        entries = claim_load.call(platform, "GET", "/api/platform/audit?pageSize=100")["items"]
        return any(entry["action"] == "agent.abort_cleanup" and entry["targetId"] in attempts
                   and entry["details"].get("outcome") == "cleaned" for entry in entries)
    wait_for("the cleanup audit event", cleaned, 60)
    wait_for("the transfer journal to be forgotten", lambda: not list((work / "staging").rglob("transfer-*.json")), 60)
    record.result("C7", "PASS", f"partial of {size_mib(left)} MiB stayed while the agent was stopped and the run cancelled, removed after "
                                "restart with an agent.abort_cleanup audit event, earlier artifact untouched")

    before_resume = lab.listing()
    resumed_job = lab.job("smb-resumed", ["big"], connection, agent)
    run_id, left = lab.kill_mid_upload(resumed_job)
    lab.start_agent()
    lab.wait_for_success(run_id)
    wait_for("the transfer journal to be forgotten", lambda: not list((work / "staging").rglob("transfer-*.json")), 120)
    time.sleep(SECONDS_FOR_LATE_CLEANUP)
    added = only_final_file(before_resume, lab.listing(), lab.artifact_size(run_id))
    record.result("C8", "PASS", f"partial of {size_mib(left)} MiB stayed while the agent was stopped, the run resumed and succeeded and "
                                f"the share gained only the final file of {size_mib(added)} MiB")

    before_held = lab.listing()
    held_job = lab.job("smb-held", ["big"], connection, agent)
    run_id, left = lab.kill_mid_upload(held_job)
    holder = lab.hold_open(next(iter(left)), SECONDS_HELD_OPEN)
    lab.start_agent()
    seen = []

    def paused_again():
        detail = lab.get(f"/backup-runs/{run_id}")
        status = detail["status"]
        if seen[-1:] != [status]:
            seen.append(status)
        assert status not in ("Failed", "Cancelled", "AgentLost", "Succeeded"), f"the run ended {status} while the upload was held"
        return "Running" in seen and status == "Paused" and detail.get("pauseReason") == "PausedByNetworkError"
    wait_for("the run to pause on the held upload", paused_again, SECONDS_HELD_OPEN - 10, 1)
    assert holder.poll() is None, "the upload was released before the run paused"
    assert lab.unfinished().keys() == left.keys(), "a second unfinished upload appeared while the first was held"
    holder.wait(SECONDS_HELD_OPEN + 60)
    lab.wait_for_success(run_id)
    time.sleep(SECONDS_FOR_LATE_CLEANUP)
    only_final_file(before_held, lab.listing(), lab.artifact_size(run_id))
    record.result("C9", "PASS", f"held open on the server for {SECONDS_HELD_OPEN} seconds, the resumed run paused again under the same "
                                "name, then succeeded after the release and only the final file was added")

    before_cut = lab.listing()
    cut_job = lab.job("smb-network-cut", ["big"], connection, agent)
    run_id, _ = lab.start_upload(cut_job)
    lab.set_link("down")
    cut_at = time.monotonic()
    during = []
    paused_after = []

    def paused_during_the_cut():
        detail = lab.get(f"/backup-runs/{run_id}")
        status = detail["status"]
        if during[-1:] != [status]:
            during.append(status)
            print(f"run status {status} during the cut", flush=True)
        if status == "Paused" and not paused_after:
            assert detail.get("pauseReason") == "PausedByNetworkError", f"the run paused for {detail.get('pauseReason')}"
            paused_after.append(round(time.monotonic() - cut_at))
        return paused_after and time.monotonic() - cut_at >= SECONDS_WITHOUT_NETWORK
    wait_for("the cut to pause the run", paused_during_the_cut, SECONDS_TO_PAUSE, 2)
    assert paused_after[0] <= SECONDS_TO_PAUSE, f"the run paused only {paused_after[0]} seconds after the cut"
    lab.set_link("up")
    cut_seconds = round(time.monotonic() - cut_at)
    wait_for("the SMB port", lambda: port_open(lab.host, 445), 300, 5)
    seen = lab.wait_for_success(run_id)
    time.sleep(SECONDS_FOR_LATE_CLEANUP)
    only_final_file(before_cut, lab.listing(), lab.artifact_size(run_id))
    record.result("C10", "PASS", f"link down for {cut_seconds} seconds, first network pause observed {paused_after[0]} seconds after "
                                f"the cut (bound {SECONDS_TO_PAUSE}), run was {' then '.join(during)} during the cut, "
                                f"then {' then '.join(seen)}, one new file of the artifact's size added and no partial left")


def only_final_file(before, after, size):
    added = {path: size for path, size in after.items() if path not in before}
    partials = {path: size for path, size in added.items() if path.endswith(".partial")}
    assert not partials, f"the run succeeded but {len(partials)} unfinished upload of {size_mib(partials)} MiB stayed on the share"
    assert len(added) == 1 and before.items() <= after.items(), f"expected one new file and no other change, {len(added)} were added"
    assert list(added.values()) == [size], f"the new file has {list(added.values())} bytes, the artifact has {size}"
    return added


def size_mib(files):
    return sum(files.values()) // (1024 * 1024)


def restore_id(response):
    body = response.json()
    return body.get("id", body.get("restoreId"))


def shut_down(lab):
    failures = []
    steps = [("network link", lambda: lab.set_link("up")),
             ("agent", lab.stop_agent),
             ("account", lambda: powershell(f"Disable-LocalUser -Name '{ACCOUNT}'")),
             ("stack", lambda: lab.compose("down", "-v"))]
    for name, step in steps:
        try:
            step()
        except Exception:
            traceback.print_exc()
            failures.append(name)
    powershell("shutdown.exe /s /t 0")
    wait_for("the VM to shut off", lambda: vm_state() == "shut off", 300, 5)
    return failures


def main(title=TITLE, criteria=CRITERIA, steps=None, notes=None, description=__doc__):
    parser = argparse.ArgumentParser(description=description)
    parser.add_argument("--agent-dir", required=True, type=Path)
    parser.add_argument("--record", required=True, type=Path)
    parser.add_argument("--work-root", default="/tmp")
    options = parser.parse_args()
    if vm_state() != "shut off":
        raise SystemExit(f"{VM} must be shut off before the run")
    work = Path(tempfile.mkdtemp(prefix="bp-smb-", dir=options.work_root))
    print(f"raw logs: {work}")
    lab = Lab(work, options.agent_dir.resolve())
    last = criteria[-1][0]
    record = lab_record.begin(
        title, criteria,
        "win11 lab VM (SMB share); API, PostgreSQL and nginx in the compose stack on the lab host; linux-x64 agent as a process on the lab host",
        f"synthetic random files, share {SHARE}, one local account created by scripts/windows/provision-smb-lab.ps1 with a password made for the run")
    try:
        (steps or scenario)(lab, record)
    except Exception as error:
        traceback.print_exc()
        missing = [criterion for criterion, _ in criteria if criterion not in record.results and criterion != last]
        if missing:
            reason = str(error) if isinstance(error, AssertionError) and "unfinished upload of" in str(error) else f"{type(error).__name__}, see the raw log of the run"
            record.result(missing[0], "FAIL", reason)
            for criterion in missing[1:]:
                record.blocked(criterion, f"the run stopped at {missing[0]}")
    finally:
        for log in ("api", "postgres", "frontend"):
            try:
                (work / f"{log}.log").write_text(lab.compose("logs", "--no-color", log))
            except Exception:
                traceback.print_exc()
        try:
            failures = shut_down(lab)
            record.result(last, "FAIL" if failures else "PASS",
                          f"cleanup failed for {', '.join(failures)}" if failures else "virsh reports shut off, account disabled, stack removed")
        except Exception as error:
            traceback.print_exc()
            record.result(last, "FAIL", f"{type(error).__name__} while shutting down")
        finally:
            for secret in (*work.glob("*.auth"), work / "token.json"):
                secret.unlink(missing_ok=True)
            shutil.rmtree(work / "identity", ignore_errors=True)
    record.write(options.record)
    if notes:
        text = options.record.read_text(encoding="utf-8") + "\n" + "\n".join(notes) + "\n"
        assert not lab_record.validate_text(text), lab_record.validate_text(text)
        options.record.write_text(text, encoding="utf-8")
    return 0 if all(result == "PASS" for result, _ in record.results.values()) else 1


if __name__ == "__main__":
    raise SystemExit(main())

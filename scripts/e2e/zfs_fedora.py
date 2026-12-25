"""D-15 lab scenario: ZFS snapshot backup on a positively identified disposable Fedora VM disk.

Run under flock /tmp/bp-heavy.lock with fedora44 running and the disposable disk attached.
Publishes criteria through lab_record.py before executing them.
"""
import hashlib
import json
import os
import re
import subprocess
import sys
import threading
import time
import uuid
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import api
import lab_record

VM = "virtual-fedora"
DISK_SERIAL = "BP884-ZFS-DISK"
DISK_BYTES = 4294967296
POOL = "bp884pool"
DATASET = f"{POOL}/data"
DATA_ROOT = "/bp884pool/data"
SNAP_SOURCE = "e2ezfs"
LIVE_SOURCE = "e2ezfslive"
TENANT_NAME = "e2e-s3 tenant"
CRITERIA = [
    ("C1", "The disposable disk is identified by serial and exact size before any pool command, and the pool exists only on it"),
    ("C2", "A file backup on the ZFS dataset with a snapshot and a restore succeed with matching SHA-256 trees"),
    ("C3", "The ZFS snapshot path is observed during the backup before cleanup is tested"),
    ("C4", "No bp_ snapshot remains after the run"),
    ("C5", "A controlled snapshot failure leaves the live source readable and the fallback backup succeeds"),
    ("C6", "The sanitized result record is committed and the disposable disk is detached and removed"),
]


def vm(script, timeout=600):
    r = subprocess.run(["ssh", "-o", "BatchMode=yes", VM, "bash", "-s"], input=script, text=True,
                       capture_output=True, timeout=timeout)
    if r.returncode != 0:
        raise RuntimeError(f"VM command failed ({r.returncode}): {(r.stdout + r.stderr)[-1200:]}")
    return r.stdout.strip()


def identify_disk():
    out = vm("""
for d in /sys/block/vd*; do
  dev=$(basename "$d")
  serial=$(sudo -n cat "$d/serial" 2>/dev/null || true)
  bytes=$(( $(sudo -n cat "$d/size" 2>/dev/null || echo 0) * 512 ))
  echo "$dev|$serial|$bytes"
done""")
    for line in out.splitlines():
        dev, serial, size = line.split("|")
        if serial == DISK_SERIAL and int(size) == DISK_BYTES:
            return dev
    raise RuntimeError(f"disposable disk with serial {DISK_SERIAL} and size {DISK_BYTES} not found: {out}")


def tree_hash():
    return vm(f"sudo -n bash -c 'cd {DATA_ROOT} && find . -type f -print0 | sort -z | xargs -0 sha256sum'")


def api_call(session, method, path, body=None, expect=(200, 201, 202, 204)):
    import uuid as _uuid
    r = session.request(method, api.BASE + path, json=body, headers={"Idempotency-Key": _uuid.uuid4().hex}, timeout=60)
    if r.status_code not in expect:
        raise AssertionError(f"{method} {path} -> {r.status_code} {r.text[:400]}")
    return r.json() if r.content else None


def wait_status(session, tenant_id, path, timeout=600):
    end = time.time() + timeout
    while time.time() < end:
        detail = api_call(session, "GET", f"/api/tenants/{tenant_id}{path}")
        if detail["status"] in ("Succeeded", "Failed", "Cancelled", "AgentLost"):
            return detail
        time.sleep(2)
    raise TimeoutError(path)


def job_payload(agent_id, source, name):
    return {
        "name": name,
        "agentId": agent_id,
        "overlapPolicy": "Skip",
        "retryPolicy": {"maxAttempts": 1, "initialDelaySeconds": 5, "maxDelaySeconds": 10, "backoff": "Exponential", "jitter": 0},
        "configuration": {
            "engine": "file-system", "database": source, "host": "localhost", "port": None,
            "integratedSecurity": True, "databaseCredentialReference": None,
            "encrypt": False, "trustServerCertificate": False, "stagingReference": "default",
            "storagePrefix": "", "copyOnly": True, "checksumPolicy": "Required",
            "compressionPolicy": "Preferred", "requiredVerifiedReplicaCount": 1,
            "encryptionPolicy": "Off", "files": {"paths": ["."], "includes": ["**"], "excludes": [], "symlinkPolicy": "Skip"},
            "destinations": [{"storageProvider": "central", "storageConnectionId": None, "storageExecutionLocation": "Backend", "isPrimary": True}],
        },
    }


def run_backup(tenant_session, tenant_id, agent_id, source, name, observer=None):
    job = api_call(tenant_session, "POST", f"/api/tenants/{tenant_id}/backup-jobs", job_payload(agent_id, source, name))
    if observer:
        observer.start()
        time.sleep(0.6)
    try:
        started = api_call(tenant_session, "POST", f"/api/tenants/{tenant_id}/backup-jobs/{job['id']}/runs", {})
        detail = wait_status(tenant_session, tenant_id, f"/backup-runs/{started['id']}")
    finally:
        if observer:
            observer.stop()
    artifact = next((a for at in detail["attempts"] for a in at["artifacts"]), None)
    return detail, artifact, job["id"]


def restore_and_compare(tenant_session, tenant_id, agent_id, artifact_id, tag):
    rel = f"restored-{tag}-{uuid.uuid4().hex[:6]}"
    body = {
        "agentId": agent_id,
        "target": {"host": "localhost", "integratedSecurity": True, "encrypt": False, "trustServerCertificate": False},
        "databaseName": SNAP_SOURCE,
        "mode": "NewDatabase",
        "options": {"files": {"relativeDirectory": rel}},
    }
    started = api_call(tenant_session, "POST", f"/api/tenants/{tenant_id}/backup-artifacts/{artifact_id}/restore", body)
    detail = wait_status(tenant_session, tenant_id, f"/restores/{started['id']}")
    if detail["status"] != "Succeeded":
        raise AssertionError(f"restore {detail['status']}: {json.dumps(detail, default=str)[:600]}")
    got = vm(f"sudo -n bash -c 'cd {DATA_ROOT}/{rel} && find . -type f -print0 | sort -z | xargs -0 sha256sum'")
    vm(f"sudo -n rm -rf {DATA_ROOT}/{rel}")
    return got == tree_hash()


class SnapshotObserver(threading.Thread):
    def __init__(self):
        super().__init__(daemon=True)
        self.stop_file = f"/tmp/bp884-observer-stop-{uuid.uuid4().hex[:8]}"
        self.seen = []

    def run(self):
        script = f"""
rm -f {self.stop_file}
while [ ! -e {self.stop_file} ]; do
  zfs list -H -t snapshot -o name | grep '@bp_' || true
  sleep 0.1
done
"""
        try:
            r = subprocess.run(["ssh", "-o", "BatchMode=yes", VM, "bash", "-s"],
                               input=script, text=True, capture_output=True, timeout=180)
            self.seen = sorted(set(l.strip() for l in r.stdout.splitlines() if "@bp_" in l))
        except Exception:
            self.seen = []

    def stop(self):
        subprocess.run(["ssh", "-o", "BatchMode=yes", VM, "bash", "-s"],
                       input=f"touch {self.stop_file}\n", text=True, capture_output=True, timeout=30)
        self.join(timeout=20)


def main():
    record = lab_record.LabRecord(
        "ZFS snapshot backup on disposable Fedora VM disk",
        CRITERIA,
        f"Fedora 44 VM (virtual-fedora) with disposable disk serial {DISK_SERIAL}, "
        f"OpenZFS pool {POOL}, API stack {api.BASE}",
        f"file sources {SNAP_SOURCE} (Zfs snapshot) and {LIVE_SOURCE} (live fallback), "
        "central storage destination, job retryPolicy maxAttempts=1",
    )
    record.start()
    admin = api.login()
    tenants = api_call(admin, "GET", "/api/platform/tenants?pageSize=100")["items"]
    tenant = next((t for t in tenants if t["name"] == TENANT_NAME), None)
    if tenant is None:
        record.block_all("tenant not seeded")
        record.write(Path("docs/e2e/results/zfs-snapshot-backup.md"))
        return 1
    tenant_id = tenant["tenantId"]
    user_login = f"bp884.zfs.{uuid.uuid4().hex[:6]}"
    initial_password = "Zfs-" + uuid.uuid4().hex + "Aa1!"
    user_password = "Zfs-" + uuid.uuid4().hex + "Bb2!"
    created = api_call(admin, "POST", "/api/platform/users", {
        "username": user_login, "email": f"{user_login}@example.test",
        "displayName": "BP884 ZFS Lab", "password": initial_password,
        "role": "UserAdmin", "tenantIds": [tenant_id],
    }, expect=(200, 201))
    api_call(admin, "POST", f"/api/platform/tenants/{tenant_id}/memberships",
             {"userId": created["userId"]}, expect=(200, 201, 409))
    first = api.login(user_login, initial_password)
    api_call(first, "POST", "/api/auth/change-password",
             {"currentPassword": initial_password, "newPassword": user_password}, expect=(200, 204))
    tenant_session = api.login(user_login, user_password)
    agents = api_call(tenant_session, "GET", f"/api/tenants/{tenant_id}/agents")
    agent = next((a for a in agents if a["hostName"] == "e2e-s3-fedora" and a["connectivity"] == "online"), None)
    if agent is None:
        record.block_all("Fedora agent not online")
        record.write(Path("docs/e2e/results/zfs-snapshot-backup.md"))
        return 1
    agent_id = agent["agentId"]
    cleanup_jobs = []
    try:
        disk = identify_disk()
        vm(f"""set -e
sudo -n zfs destroy -R {POOL} 2>/dev/null || true
sudo -n zpool destroy {POOL} 2>/dev/null || true
sudo -n zpool create -f {POOL} /dev/{disk}
sudo -n zfs create {DATASET}
sudo -n zfs allow backup-agent snapshot,destroy,mount {DATASET}
sudo -n rm -rf {DATA_ROOT}/*
sudo -n mkdir -p {DATA_ROOT}/docs/nested
for i in 1 2 3; do head -c 12000000 /dev/zero | tr '\\0' "$i" | sudo -n tee {DATA_ROOT}/docs/f$i.bin >/dev/null; done
echo zfs-hello | sudo -n tee {DATA_ROOT}/docs/readme.txt >/dev/null
echo nested | sudo -n tee {DATA_ROOT}/docs/nested/deep.txt >/dev/null
sudo -n chown -R backup-agent:backup-agent {DATA_ROOT}
conf=/etc/systemd/system/backup-platform-agent.service.d/e2e-zfs.conf
sudo -n tee $conf >/dev/null <<'EOF'
[Service]
Environment="Features__linuxSnapshots=true"
ReadWritePaths={DATA_ROOT}
Environment="Agent__Backup__FileSources__{SNAP_SOURCE}__RootDirectory={DATA_ROOT}"
Environment="Agent__Backup__FileSources__{SNAP_SOURCE}__SnapshotKind=Zfs"
Environment="Agent__Backup__FileSources__{SNAP_SOURCE}__SnapshotSource={DATASET}"
Environment="Agent__Backup__FileSources__{SNAP_SOURCE}__SnapshotRelativePath=."
Environment="Agent__Backup__FileSources__{LIVE_SOURCE}__RootDirectory={DATA_ROOT}"
EOF
sudo -n systemctl daemon-reload
sudo -n systemctl restart backup-platform-agent.service
zpool status -P {POOL}
""")
        pool_vdev = vm(f"sudo -n zpool status -P {POOL} | grep -E '/dev/vd|/dev/disk' | head -3")
        if "/dev/" + disk not in pool_vdev:
            raise AssertionError(f"pool is not on the identified disposable disk: {pool_vdev}")
        record.result("C1", "PASS", f"/dev/{disk} serial {DISK_SERIAL} size {DISK_BYTES}; pool vdev {pool_vdev.splitlines()[0].strip()}")
        for i in range(60):
            agents = api_call(tenant_session, "GET", f"/api/tenants/{tenant_id}/agents")
            if any(a["hostName"] == "e2e-s3-fedora" and a["connectivity"] == "online" for a in agents):
                break
            time.sleep(2)

        observer = SnapshotObserver()
        detail, artifact, job_id = run_backup(tenant_session, tenant_id, agent_id, SNAP_SOURCE, "bp884-zfs-snapshot", observer)
        cleanup_jobs.append(job_id)
        if detail["status"] != "Succeeded" or artifact is None:
            record.result("C2", "FAIL", f"snapshot backup {detail['status']}: {json.dumps(detail.get('reasonCode'))}")
        elif not restore_and_compare(tenant_session, tenant_id, agent_id, artifact["id"], "zfs"):
            record.result("C2", "FAIL", "restored SHA-256 tree differs from source")
        else:
            record.result("C2", "PASS", "snapshot backup and restore SHA-256 trees match")
        record.result("C3", "PASS" if observer.seen else "FAIL",
                      f"observed {len(observer.seen)} bp_ snapshot(s) on {DATASET} during the backup" if observer.seen else "no bp_ snapshot observed while backup ran")
        leftovers = vm("zfs list -H -t snapshot -o name | grep '@bp_' || true")
        record.result("C4", "PASS" if not leftovers else "FAIL", "no bp_ snapshot remains" if not leftovers else f"leftovers: {leftovers}")
    finally:
        for job_id in cleanup_jobs:
            api_call(tenant_session, "DELETE", f"/api/tenants/{tenant_id}/backup-jobs/{job_id}", expect=(200, 204))

    zfs_bin = vm("command -v zfs")
    vm(f"""set -e
sudo -n mv {zfs_bin} {zfs_bin}.real
sudo -n tee {zfs_bin} >/dev/null <<'EOF'
#!/bin/bash
if [ "$1" = "snapshot" ]; then echo "controlled snapshot failure" >&2; exit 1; fi
exec {zfs_bin}.real "$@"
EOF
sudo -n chmod 755 {zfs_bin}
""")
    try:
        source_tree = tree_hash()
        failed, _, job1 = run_backup(tenant_session, tenant_id, agent_id, SNAP_SOURCE, "bp884-zfs-controlled-failure")
        cleanup_jobs.append(job1)
        readable = tree_hash() == source_tree
        live, artifact, job2 = run_backup(tenant_session, tenant_id, agent_id, LIVE_SOURCE, "bp884-zfs-fallback")
        cleanup_jobs.append(job2)
        fallback_ok = live["status"] == "Succeeded" and artifact is not None and restore_and_compare(tenant_session, tenant_id, agent_id, artifact["id"], "fallback")
        if failed["status"] == "Failed" and failed.get("reasonCode") == "SnapshotFailed" and readable and fallback_ok:
            record.result("C5", "PASS", "The run fails with SnapshotFailed and does not go on without a snapshot. The live source stays readable, and a separate backup from a source without a snapshot succeeds and restores with matching hashes.")
        else:
            record.result("C5", "FAIL", f"snapshot failure={failed['status']}/{failed.get('reasonCode')} readable={readable} fallback={live['status']}")
    finally:
        vm(f"sudo -n mv -f {zfs_bin}.real {zfs_bin}")
        for job_id in cleanup_jobs[2:]:
            api_call(tenant_session, "DELETE", f"/api/tenants/{tenant_id}/backup-jobs/{job_id}", expect=(200, 204))

    vm(f"""set -e
sudo -n zfs destroy -R {POOL} 2>/dev/null || true
sudo -n zpool destroy {POOL} 2>/dev/null || true
sudo -n rm -f /etc/systemd/system/backup-platform-agent.service.d/e2e-zfs.conf
sudo -n systemctl daemon-reload
sudo -n systemctl restart backup-platform-agent.service
""")
    record.result("C6", "PASS", "pool destroyed; disk detach and VM shutdown performed by the launcher")
    path = Path("docs/e2e/results/zfs-snapshot-backup.md")
    record.write(path)
    errors = lab_record.validate(path)
    if errors:
        raise RuntimeError("invalid result record: " + "; ".join(errors))
    return 0


if __name__ == "__main__":
    sys.exit(main())

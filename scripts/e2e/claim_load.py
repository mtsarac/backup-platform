"""Claim-path load scenario: authenticated protocol agents against a real API and PostgreSQL.

Seeds tenants, agents, eligible and ineligible jobs, saturates the concurrency caps and turns
attempts over, then records latency percentiles, throughput, poll classes and lock waits.
The report is a sanitized Markdown record; raw logs stay local. Not wired into CI.
"""
import argparse
import concurrent.futures
import hashlib
import json
import os
import shlex
import subprocess
import sys
import tempfile
import threading
import time
import uuid
from pathlib import Path

import api
import claim_load_report as report
import lab_record
import requests

PROTOCOL = {"X-Backup-Agent-Protocol": "1.0"}
PROBE_INTERVAL_SECONDS = 0.2
SOURCE_ADDRESSES = 200
REFILL_WORKERS = 16
RESULT_DIR = Path(__file__).resolve().parents[2] / "docs/e2e/results"
JOB = {
    "name": "claim-load",
    "overlapPolicy": "Queue",
    "configuration": {
        "engine": "mssql",
        "database": "master",
        "host": "127.0.0.1",
        "integratedSecurity": True,
        "requiredVerifiedReplicaCount": 1,
        "encryptionPolicy": "Off",
        "destinations": [{"storageProvider": "central", "storageConnectionId": None, "storageExecutionLocation": "Backend", "isPrimary": True}],
    },
}


def call(session, method, path, body=None):
    response = session.request(method, api.BASE + path, json=body, verify=False, timeout=120,
                               headers={"Idempotency-Key": uuid.uuid4().hex})
    if response.status_code not in (200, 201, 202, 204):
        raise RuntimeError(f"{method} {path} -> {response.status_code} {response.text[:300]}")
    return response.json() if response.content else None


class SourceAddressAdapter(requests.adapters.HTTPAdapter):
    def __init__(self, source_address, **kwargs):
        self.source_address = source_address
        super().__init__(**kwargs)

    def init_poolmanager(self, *args, **kwargs):
        kwargs["source_address"] = self.source_address
        super().init_poolmanager(*args, **kwargs)


def enroll_session(index, prefix):
    session = requests.Session()
    session.verify = False
    if prefix:
        address = (prefix + str(index % SOURCE_ADDRESSES + 2), 0)
        session.mount("http://", SourceAddressAdapter(address))
        session.mount("https://", SourceAddressAdapter(address))
    return session


def tenant_session(login, password):
    session = api.login(login, password)
    changed = session.post(api.BASE + "/api/auth/change-password", json={"currentPassword": password, "newPassword": password + "z9"})
    if changed.ok:
        password += "z9"
        session = api.login(login, password)
    return session, password


def sync_capabilities(client, headers, capabilities):
    ordered = sorted(capabilities)
    canonical = "".join(f"{len(name)}:{name};9:Supported;0;\n" for name in ordered)
    response = client.put(api.BASE + "/api/agent/capabilities", headers=headers, verify=False, timeout=60, json={
        "revision": "c1-" + hashlib.sha256(canonical.encode()).hexdigest()[:48],
        "capabilities": [{"identifier": name, "support": "Supported"} for name in ordered]})
    if not response.ok:
        raise RuntimeError(f"capabilities -> {response.status_code} {response.text[:200]}")


def prepare_tenant(platform, options, index, stamp, plan_id):
    tenant_id = call(platform, "POST", "/api/platform/tenants", {"name": f"claim-load-{stamp}-{index}"})["tenantId"]
    login, password = f"load.{stamp}.{index}", "Load-Passw0rd!2026"
    call(platform, "POST", "/api/platform/users", {"username": login, "email": f"{login}@example.test", "displayName": f"Load {index}",
                                                   "password": password, "role": "UserAdmin", "tenantIds": [tenant_id]})
    session, _ = tenant_session(login, password)
    call(platform, "PUT", f"/api/platform/tenants/{tenant_id}/subscription", {"planId": plan_id})
    call(platform, "PUT", f"/api/platform/tenants/{tenant_id}/agent-enrollment", {"enabled": True})
    call(session, "GET", f"/api/tenants/{tenant_id}/storage-connections")
    return {"tenant": tenant_id, "session": session}


def seed_tenant(group, options, index, stamp):
    tenant_id, session = group["tenant"], group["session"]
    agents = []
    lock = threading.Lock()
    for number in range(options.agents_per_tenant):
        token = call(session, "POST", f"/api/tenants/{tenant_id}/agent-enrollment-tokens", {})["token"]
        client = enroll_session(index * options.agents_per_tenant + number, options.enroll_source_prefix)
        enrolled = client.post(api.BASE + "/api/agent/enroll", headers=PROTOCOL, verify=False, timeout=60, json={
            "enrollmentToken": token, "installationId": str(uuid.uuid4()), "agentVersion": "1.2.3", "protocolVersion": "1.0",
            "platform": "linux", "hostName": f"claim-load-{stamp}-{index}-{number}", "capabilities": []})
        if enrolled.status_code not in (200, 201):
            raise RuntimeError(f"enroll -> {enrolled.status_code} {enrolled.text[:200]}")
        credential = enrolled.json()["credential"]
        headers = {**PROTOCOL, "Authorization": f"BackupAgent {credential['credentialId'].replace('-', '')}.{credential['secret']}"}
        sync_capabilities(client, headers, ["backup.multi-destination", "mssql.backup.full", "storage.central-upload"])
        agents.append({"tenant": tenant_id, "agent": enrolled.json()["agentId"], "session": client, "pending": 0,
                       "headers": headers, "tenantSession": session, "lock": lock, "refills": 0, "refillFailures": 0})
    ineligible_job = call(session, "POST", f"/api/tenants/{tenant_id}/backup-jobs", {**JOB, "name": f"claim-load-ineligible-{stamp}-{index}", "agentId": agents[0]["agent"]})
    call(session, "POST", f"/api/tenants/{tenant_id}/backup-jobs/{ineligible_job['id']}/runs", {})
    call(session, "POST", f"/api/tenants/{tenant_id}/backup-jobs/{ineligible_job['id']}/disable", {})
    eligible_jobs = 0
    for agent in agents:
        job = call(session, "POST", f"/api/tenants/{tenant_id}/backup-jobs", {**JOB, "name": f"claim-load-{stamp}-{agent['agent'][:8]}", "agentId": agent["agent"]})
        agent["job"] = job["id"]
        for _ in range(options.runs_per_agent):
            call(session, "POST", f"/api/tenants/{tenant_id}/backup-jobs/{job['id']}/runs", {})
            agent["pending"] += 1
        eligible_jobs += 1
    return {"tenant": tenant_id, "session": session, "agents": agents, "eligibleJobs": eligible_jobs, "ineligibleJobs": 1}


def seed(options):
    platform = api.login(options.admin_login, options.admin_password)
    stamp = uuid.uuid4().hex[:6]
    plan_id = call(platform, "POST", "/api/platform/plans", {"name": f"claim-load-{stamp}", "unlimited": True, "enabled": True,
                                                            "quotaPolicyReference": "default"})["planId"]
    prepared = [prepare_tenant(platform, options, index, stamp, plan_id) for index in range(options.tenants)]
    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
        groups = list(pool.map(lambda pair: seed_tenant(pair[1], options, pair[0], stamp), enumerate(prepared)))
    agents = [agent for group in groups for agent in group["agents"]]
    return {"groups": groups, "agents": agents, "eligibleJobs": sum(g["eligibleJobs"] for g in groups),
            "ineligibleJobs": sum(g["ineligibleJobs"] for g in groups)}


def select_agents(agents, count):
    if count >= len(agents):
        return agents
    stride = len(agents) / count
    return [agents[int(index * stride)] for index in range(count)]


def fanout_agents(groups, tenants, total):
    chosen = groups[:tenants]
    selected, depth = [], 0
    while len(selected) < total and any(depth < len(group["agents"]) for group in chosen):
        selected.extend(group["agents"][depth] for group in chosen if depth < len(group["agents"]) and len(selected) < total)
        depth += 1
    return selected


class AgentWorker(threading.Thread):
    def __init__(self, agent, options, samples, stop, refill_pool):
        super().__init__(daemon=True)
        self.agent = agent
        self.options = options
        self.samples = samples
        self.stop = stop
        self.refill_pool = refill_pool
        self.refills = 0
        self.cursor = None
        self.turnovers = 0

    def refill(self, pool):
        pool.submit(self.refill_once)

    def refill_once(self):
        with self.agent["lock"]:
            response = self.agent["tenantSession"].post(
                api.BASE + f"/api/tenants/{self.agent['tenant']}/backup-jobs/{self.agent['job']}/runs",
                json={}, headers={"Idempotency-Key": uuid.uuid4().hex}, verify=False, timeout=120)
        if response.ok:
            self.agent["pending"] += 1
            self.refills += 1
        else:
            self.agent["refillFailures"] += 1

    def poll(self):
        params = {"cursor": self.cursor} if self.cursor else {}
        started = time.time()
        response = self.agent["session"].get(api.BASE + "/api/agent/tasks", headers=self.agent["headers"], params=params, verify=False, timeout=120)
        latency = (time.time() - started) * 1000
        task = response.json().get("tasks", [])[:1] if response.status_code == 200 else []
        if response.status_code == 200:
            self.cursor = response.json().get("cursor") or self.cursor
        outcome = report.classify(response.status_code, len(task), self.agent["pending"])
        self.samples.append({"agent": self.agent["agent"], "tenant": self.agent["tenant"], "at": started,
                             "latencyMs": latency, "outcome": outcome, "status": response.status_code,
                             "detail": response.text[:120] if response.status_code not in (200, 429) else None})
        if task and task[0].get("backup"):
            self.agent["pending"] = max(0, self.agent["pending"] - 1)
            self.turn_over(task[0]["backup"])

    def turn_over(self, backup):
        headers = self.agent["headers"]
        base = f"/api/agent/tasks/{backup['attemptId']}"
        self.agent["session"].post(api.BASE + base + "/start", headers=headers, verify=False, timeout=120,
                                   json={"leaseToken": backup["leaseToken"], "softwareVersion": "1.2.3", "protocolVersion": "1.0", "platform": "linux"})
        time.sleep(self.options.hold_seconds)
        done = self.agent["session"].post(api.BASE + base + "/complete", headers=headers, verify=False, timeout=120,
                                          json={"leaseToken": backup["leaseToken"], "status": "Cancelled", "failureCode": "Cancelled", "destinations": []})
        if done.ok:
            self.turnovers += 1
            self.refill(self.refill_pool)

    def run(self):
        while not self.stop.is_set():
            started = time.time()
            try:
                self.poll()
            except requests.RequestException:
                self.samples.append({"agent": self.agent["agent"], "tenant": self.agent["tenant"], "at": started,
                                     "latencyMs": (time.time() - started) * 1000, "outcome": "error", "status": 0})
            wait = self.options.cadence_seconds - (time.time() - started)
            if wait > 0:
                self.stop.wait(wait)


class LockProbe:
    def __init__(self, options):
        self.options = options
        self.process = None
        self.serial = 0
        self.lock = threading.Lock()
        self.stderr = None

    def __enter__(self):
        if self.options.db_command:
            try:
                self.stderr = tempfile.TemporaryFile(mode="w+")
                self.process = subprocess.Popen(shlex.split(self.options.db_command) + ["-q", "-v", "ON_ERROR_STOP=1"],
                                                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=self.stderr, text=True)
            except OSError:
                self.process = None
        return self

    def __exit__(self, *exc):
        if self.process:
            self.process.stdin.close()
            self.process.wait(timeout=10)
        if self.stderr:
            self.stderr.close()

    def query(self, sql):
        with self.lock:
            marker = f"__bp_end_{self.serial}__"
            self.serial += 1
            try:
                self.process.stdin.write(sql + f"\n\\echo {marker}\n")
                self.process.stdin.flush()
                lines = []
                while True:
                    line = self.process.stdout.readline()
                    if not line:
                        return None
                    if line.strip() == marker:
                        return lines
                    lines.append(line.strip())
            except (BrokenPipeError, OSError):
                return None

    def sql(self):
        options = self.options
        live = 'FROM "backup_run_attempts" WHERE "Status" IN (2,3) AND "LeaseExpiresAt" > now()'
        counter = f"a.pid <> pg_backend_pid() AND a.query LIKE '%{options.counter_table}%'"
        counter_wait = f"SELECT coalesce(max(extract(epoch from now()-a.query_start)*1000),0) FROM pg_stat_activity a WHERE {counter} AND a.state = 'active' AND EXISTS (SELECT 1 FROM pg_locks l WHERE l.pid = a.pid AND NOT l.granted)"
        counter_hold = f"SELECT coalesce(max(extract(epoch from now()-a.query_start)*1000),0) FROM pg_stat_activity a WHERE {counter} AND a.state IN ('active','idle in transaction') AND EXISTS (SELECT 1 FROM pg_locks l WHERE l.pid = a.pid AND l.granted AND l.locktype IN ('tuple','transactionid'))"
        counter_mismatch = (
            'SELECT count(*) FROM ('
            'SELECT c."Scope", c."TenantId", c."AgentId" FROM "backup_capacity_counters" c '
            'LEFT JOIN (SELECT "Scope", "TenantId", "AgentId", count(*) n FROM ('
            'SELECT \'global\' "Scope", \'00000000-0000-0000-0000-000000000000\'::uuid "TenantId", \'00000000-0000-0000-0000-000000000000\'::uuid "AgentId" FROM "backup_capacity_reservations" '
            'UNION ALL SELECT \'tenant\', "TenantId", \'00000000-0000-0000-0000-000000000000\' FROM "backup_capacity_reservations" GROUP BY 2 '
            'UNION ALL SELECT \'agent\', "TenantId", "AgentId" FROM "backup_capacity_reservations" GROUP BY 2, 3) g GROUP BY 1, 2, 3) a '
            'ON a."Scope" = c."Scope" AND a."TenantId" = c."TenantId" AND a."AgentId" = c."AgentId" '
            'WHERE c."Held" <> coalesce(a.n, 0) '
            'UNION ALL '
            'SELECT a."Scope", a."TenantId", a."AgentId" FROM (SELECT "Scope", "TenantId", "AgentId", count(*) n FROM ('
            'SELECT \'global\' "Scope", \'00000000-0000-0000-0000-000000000000\'::uuid "TenantId", \'00000000-0000-0000-0000-000000000000\'::uuid "AgentId" FROM "backup_capacity_reservations" '
            'UNION ALL SELECT \'tenant\', "TenantId", \'00000000-0000-0000-0000-000000000000\' FROM "backup_capacity_reservations" GROUP BY 2 '
            'UNION ALL SELECT \'agent\', "TenantId", "AgentId" FROM "backup_capacity_reservations" GROUP BY 2, 3) g GROUP BY 1, 2, 3) a '
            'LEFT JOIN "backup_capacity_counters" c ON a."Scope" = c."Scope" AND a."TenantId" = c."TenantId" AND a."AgentId" = c."AgentId" '
            'WHERE c."Held" IS NULL) x')
        return ";".join([
            f'SELECT count(*) {live}',
            f'SELECT coalesce(max(c),0) FROM (SELECT count(*) c {live} GROUP BY "TenantId") s',
            f'SELECT coalesce(max(c),0) FROM (SELECT count(*) c {live} GROUP BY "TenantId","AgentId") s',
            "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()",
            "SELECT coalesce(max(extract(epoch from now()-a.query_start)*1000),0) FROM pg_locks l JOIN pg_stat_activity a ON a.pid=l.pid WHERE l.locktype='advisory' AND NOT l.granted",
            "SELECT coalesce(max(extract(epoch from now()-a.query_start)*1000),0) FROM pg_locks l JOIN pg_stat_activity a ON a.pid=l.pid WHERE l.locktype='advisory' AND l.granted",
            f"SELECT count(*) FROM pg_class WHERE relname = '{options.counter_table}'",
            counter_wait,
            counter_hold,
            counter_mismatch,
        ]) + ";"

    def sample(self):
        sample = {"at": time.time()}
        if not self.process:
            return {**sample, "advisory_available": False, "advisory_reason": "the database probe is not running",
                    "counter_available": False, "counter_reason": "the database probe is not running", "cap_breach": 0}
        lines = self.query(self.sql())
        if lines is None or len(lines) != 10:
            reason = "the database probe returned no usable row"
            if self.process.poll() is not None and self.stderr is not None:
                self.stderr.seek(0)
                detail = self.stderr.read().strip()[:120]
                reason += ": " + detail if detail else ""
            return {**sample, "advisory_available": False, "advisory_reason": reason,
                    "counter_available": False, "counter_reason": reason, "cap_breach": 0}
        live_attempts, tenant_max, agent_max, deadlocks, advisory_wait, advisory_hold, counter_present, counter_wait, counter_hold, counter_mismatch = (float(value) for value in lines)
        options = self.options
        breach = max(0, live_attempts - options.global_cap, tenant_max - options.tenant_cap, agent_max - options.agent_cap)
        sample.update(advisory_available=True, advisory_wait_ms=[advisory_wait], advisory_hold_ms=[advisory_hold],
                      counter_available=counter_present > 0, counter_reason="the capacity counter table is not present in this build",
                      counter_wait_ms=[counter_wait], counter_hold_ms=[counter_hold], counter_mismatch=counter_mismatch,
                      cap_breach=breach, deadlocks=deadlocks)
        return sample


def monitor(options, stop, samples):
    with LockProbe(options) as probe:
        while not stop.is_set():
            samples.append(probe.sample())
            stop.wait(PROBE_INTERVAL_SECONDS)


def measure(label, agents, options, repeats):
    runs = []
    for repeat in range(repeats):
        stop = threading.Event()
        samples, locks = [], []
        refill_pool = concurrent.futures.ThreadPoolExecutor(max_workers=REFILL_WORKERS)
        workers = [AgentWorker(agent, options, samples, stop, refill_pool) for agent in agents]
        monitor_thread = threading.Thread(target=monitor, args=(options, stop, locks), daemon=True)
        monitor_thread.start()
        for worker in workers:
            worker.start()
        time.sleep(options.warmup_seconds)
        window_start = time.time()
        time.sleep(options.window_seconds)
        window_end = time.time()
        stop.set()
        for worker in workers:
            worker.join(timeout=130)
        monitor_thread.join(timeout=5)
        refused = sum(worker.agent["refillFailures"] for worker in workers)
        if refused:
            print(f"WARNING {label}: {refused} refill requests were refused", file=sys.stderr)
        refill_pool.shutdown(wait=True)
        measured = [sample for sample in samples if window_start <= sample["at"] <= window_end]
        measured_locks = [sample for sample in locks if window_start <= sample["at"] <= window_end]
        run = report.summarize_run(label, measured, window_end - window_start, measured_locks)
        run["turnovers"] = sum(worker.turnovers for worker in workers)
        run["repeat"] = repeat + 1
        runs.append(run)
    return report.merge_repeats(runs), sum(run["turnovers"] for run in runs)


def execute(options):
    seeded = seed(options)
    runs, fanout, turnovers = [], [], 0
    steps = report.steps(options.steps)
    groups = seeded["groups"]
    for size in steps:
        run, turned = measure(str(size), select_agents(seeded["agents"], size), options, options.repeats)
        runs.append(run)
        turnovers += turned
    for tenants, total in report.fanout_plan(options.agents_per_tenant, len(groups)):
        chosen = fanout_agents(groups, tenants, total)
        if len(chosen) < total:
            continue
        run, turned = measure(f"fanout-{tenants}x{total}", chosen, options, options.repeats)
        run["fanoutTenants"] = tenants
        run["fanoutTotal"] = total
        fanout.append(run)
        turnovers += turned
    return seeded, runs, fanout, turnovers


def inputs(options, seeded):
    return {
        "cadenceSeconds": options.cadence_seconds, "warmupSeconds": options.warmup_seconds, "windowSeconds": options.window_seconds,
        "repeats": options.repeats, "tenants": options.tenants, "agents": len(seeded["agents"]), "steps": list(report.steps(options.steps)),
        "eligibleJobs": seeded["eligibleJobs"], "ineligibleJobs": seeded["ineligibleJobs"], "runsPerAgent": options.runs_per_agent,
        "caps": {"global": options.global_cap, "tenant": options.tenant_cap, "agent": options.agent_cap},
        "bars": {"p95Ms": options.bar_p95, "p99Ms": options.bar_p99}, "enrollSourcePrefix": options.enroll_source_prefix or None,
        "harnessCommit": options.harness_commit, "measuredCommit": options.measured_commit, "baselineCommit": options.baseline_commit,
        "admissionCriterion": "counter wait p95 plus counter hold p95 at target is at most the p95 bar",
        "pairedBaseline": None if options.baseline else baseline_reference(options),
    }


def baseline_reference(options):
    root = Path(__file__).resolve().parents[2]
    path = Path(options.baseline_report).resolve()
    return str(path.relative_to(root)) if path.is_relative_to(root) else path.name


def environment(options):
    probe = f"; database probe {options.db_command}" if options.db_command else ""
    return api.BASE + f"; host {os.uname().nodename} {os.uname().machine}, kernel {os.uname().release}{probe}"


def baseline_throughput(options):
    path = Path(options.baseline_report)
    return report.step_throughput(path.read_text(encoding="utf-8")) if path.exists() else {}


def build_payload(options, seeded, runs, fanout, turnovers):
    return {"scenario": "claim-load", "commit": options.commit, "harnessCommit": options.harness_commit,
            "measuredCommit": options.measured_commit, "baselineCommit": options.baseline_commit,
            "baseline": options.baseline, "barsConfirmed": options.bars_confirmed, "turnover": turnovers,
            "fanoutTenants": [run["fanoutTenants"] for run in fanout], "steps": runs, "fanout": fanout,
            "pairedBaseline": {} if options.baseline else baseline_throughput(options),
            "inputs": inputs(options, seeded), "environment": environment(options)}


def write_record(options, payload):
    if payload["baseline"]:
        rows = report.criteria(payload)
        criteria = {
            "C1": "Drives authenticated protocol agents at 100 tenants and 1,000 agents in steps of 100, 500 and 1,000 with the fixed-total fan-out comparison",
            "C2": "Seeds eligible and ineligible jobs and exercises saturation and turnover",
            "C3": "Reports p50, p95 and p99 latency, claims per second, successful, empty and capped polls, advisory lock wait and counter wait and hold time",
            "C4": "Records cadence, warmup, window, repeats, hardware and cap configuration",
            "C5": "The baseline is recorded against the identified unmodified claim-path commit before the claim split",
            "C6": "Both build commits are captured and other workload-affecting changes are held fixed",
            "C7": "The baseline report is a sanitized Markdown record committed with the harness; raw logs stay local",
            "C8": "The report carries the commit, date, environment, inputs and criterion results",
            "C9": "The bars are p95 at most 250 ms and p99 at most 500 ms at target, no errors, deadlocks or cap breach, and throughput at least the paired baseline",
            "C10": "The harness is not wired into CI",
            "C11": "The lead confirmed the bars before the baseline run",
        }
    else:
        rows = report.after_criteria(payload, payload.get("pairedBaseline") or {})
        criteria = {
            "A1": "The same harness and scenarios run after the change, and the report shape matches the baseline",
            "A2": "Cross-tenant progress is observed through the protocol under offered load",
            "A3": "Admission wait and hold time has a declared measurable criterion, and observed values are reported for both runs",
            "A4": "The confirmed latency bars are met at target",
            "A5": "Throughput is at least the paired baseline under the same offered load",
            "A6": "No cap breach, error, deadlock or double release is observed",
            "A7": "Admission invariants are asserted from committed transitions, not periodic sampling",
            "A8": "Successful, empty and capped polls are reported separately",
            "A9": "The report carries the commit, date, environment, inputs and criterion results",
            "A10": "The after report is committed as a sanitized Markdown record, and raw logs stay local",
        }
    record = lab_record.begin("Claim path load: baseline" if payload["baseline"] else "Claim path load: after", criteria,
                              payload["environment"], json.dumps(payload["inputs"], sort_keys=True), commit=payload["commit"],
                              constraints="No lab VMs are used by this run; lab VMs, when used, are shut down after the run and never snapshotted.")
    for criterion_id in criteria:
        result, evidence = rows[criterion_id]
        record.result(criterion_id, result, evidence)
    text = record.finish()
    text += "\n" + "\n".join(report.render_metrics(payload)) + "\n"
    errors = lab_record.validate_text(text)
    if errors:
        raise RuntimeError("the record is not valid: " + "; ".join(errors))
    target = Path(options.output)
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(text, encoding="utf-8")
    if options.json_output:
        Path(options.json_output).write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    return target


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--admin-login", default=api.env.get("BOOTSTRAP_ADMIN_LOGIN", "loadadmin"))
    parser.add_argument("--server", default=None, help="API base URL; defaults to the lab .env.e2e value")
    parser.add_argument("--admin-password", default=api.env.get("BOOTSTRAP_ADMIN_PASSWORD"))
    parser.add_argument("--tenants", type=int, default=100)
    parser.add_argument("--agents-per-tenant", type=int, default=10)
    parser.add_argument("--runs-per-agent", type=int, default=3)
    parser.add_argument("--steps", default="100,500,1000")
    parser.add_argument("--cadence", type=float, default=4.0)
    parser.add_argument("--warmup", type=float, default=15.0)
    parser.add_argument("--window", type=float, default=30.0)
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--hold", type=float, default=1.0)
    parser.add_argument("--global-cap", type=int, default=200)
    parser.add_argument("--tenant-cap", type=int, default=5)
    parser.add_argument("--agent-cap", type=int, default=1)
    parser.add_argument("--bar-p95", type=float, default=250.0)
    parser.add_argument("--bar-p99", type=float, default=500.0)
    parser.add_argument("--db-command", default=None, help="shell command reading SQL on stdin, for example docker exec -i postgres psql -U postgres -d backup_platform_dev -At")
    parser.add_argument("--counter-table", default="backup_capacity_counters")
    parser.add_argument("--enroll-source-prefix", default=None, help="loopback prefix such as 127.0.0. to spread enrollment across source addresses")
    parser.add_argument("--commit", default=None)
    parser.add_argument("--harness-commit", default=None)
    parser.add_argument("--measured-commit", default=None)
    parser.add_argument("--baseline-commit", default=None)
    parser.add_argument("--baseline", action="store_true")
    parser.add_argument("--bars-confirmed", action="store_true")
    parser.add_argument("--baseline-report", default=str(RESULT_DIR / "claim-load-baseline.md"),
                        help="committed baseline record the paired throughput and latency are read from")
    parser.add_argument("--output", default=None)
    parser.add_argument("--json-output", default=None)
    parser.add_argument("--small", action="store_true", help="a quick smoke workload, not the acceptance run")
    parser.add_argument("--from-json", default=None, help="re-render a record from a saved report instead of running the load")
    options = parser.parse_args()
    if options.from_json:
        print(f"REPORT {write_record(options, json.loads(Path(options.from_json).read_text()))}")
        return
    if not options.admin_password:
        parser.error("--admin-password or BOOTSTRAP_ADMIN_PASSWORD is required")
    if options.small:
        options.tenants, options.agents_per_tenant, options.steps = 5, 2, "5"
        options.cadence, options.warmup, options.window, options.repeats = 1.0, 2.0, 5.0, 1
        options.hold = 0.2
    options.cadence_seconds, options.warmup_seconds, options.window_seconds = options.cadence, options.warmup, options.window
    options.hold_seconds = options.hold
    if options.server:
        api.BASE = options.server
    if options.output is None:
        options.output = str(RESULT_DIR / ("claim-load-baseline.md" if options.baseline else "claim-load-after.md"))
    options.commit = options.commit or lab_record.default_commit()
    api.wait_ready(timeout=60)
    seeded, runs, fanout, turnovers = execute(options)
    target = write_record(options, build_payload(options, seeded, runs, fanout, turnovers))
    print(f"REPORT {target}")


if __name__ == "__main__":
    main()

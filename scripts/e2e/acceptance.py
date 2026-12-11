"""The acceptance scenario in one command: agent enrollment, a denied role, agent mTLS, Central storage, agent-direct WebRTC download bytes, agent self-update, the 27-cell matrix and the large cell.
Every check is one PASS/FAIL row in results.jsonl; nothing is retried. Run: python3 acceptance.py [filter]"""
import secrets, sys, uuid, requests
import api, lib, matrix, mtls, central, webrtc, selfupdate, large
from lib import scenario

BASE = api.BASE
guid = lambda: str(uuid.uuid4())


def check(cond, msg):
    if not cond: raise AssertionError(msg)


def wait_api_ready(timeout=120):
    if hasattr(api, "wait_ready"):
        return api.wait_ready(timeout=timeout)
    return True


@scenario("accept/enrollment: both lab agents joined by token; a new token enrolls once and is then refused")
def enrollment():
    t = lib.Tenant("a"); agents = t.agents()
    for name in ("fedora-e2e", "win11-e2e"): check(agents.get(name, {}).get("status") == "Active", f"{name} is not an Active enrolled agent")
    tok = t.call("POST", "/agent-enrollment-tokens"); host = f"e2e-synth-{uuid.uuid4().hex[:6]}"
    body = {"enrollmentToken": tok["token"], "installationId": guid(), "agentVersion": "1.0.0", "protocolVersion": "1.0", "platform": "Linux", "hostName": host, "capabilities": []}
    first = requests.post(BASE + "/api/agent/enroll", json=body, verify=False, timeout=30)
    check(first.status_code == 201 and first.json().get("credential", {}).get("secret"), f"enroll -> {first.status_code} {first.text[:150]}")
    aid = first.json()["agentId"]
    try:
        check(t.agents().get(host, {}).get("agentId") == aid, "enrolled agent missing from the agent list")
        again = requests.post(BASE + "/api/agent/enroll", json={**body, "installationId": guid()}, verify=False, timeout=30)
        check(again.status_code == 401, f"a consumed token enrolled again -> {again.status_code}")
    finally:
        t.raw("POST", f"/agents/{aid}/revoke", {})
    return {"agents": sorted(agents)}


@scenario("accept/role-denied: a tenant admin reads only its own tenant and is denied another tenant and platform operations")
def role_denied():
    P = api.login(); tid_a, tid_b = lib.ST["a"]["tenantId"], lib.ST["b"]["tenantId"]
    login, pw = f"e2e-accept-tenant-{uuid.uuid4().hex[:6]}", secrets.token_urlsafe(18) + "Aa1!"
    def plat(method, path, body=None): return P.request(method, BASE + path, json=body, headers={"Idempotency-Key": uuid.uuid4().hex})
    u = plat("POST", "/api/platform/users", {"username": login, "email": f"{login}@example.test", "displayName": "E2E accept tenant admin",
                                            "password": pw, "role": "UserAdmin", "tenantIds": [tid_b]})
    check(u.status_code == 201, f"create user {u.status_code} {u.text[:150]}")
    uid = u.json().get("userId") or u.json().get("id")
    try:
        s = api.login(login, pw)
        changed = s.post(BASE + "/api/auth/change-password", json={"currentPassword": pw, "newPassword": pw + "z9"})
        if changed.ok: pw += "z9"; s = api.login(login, pw)
        got = {"own tenant": s.get(BASE + f"/api/tenants/{tid_b}/backup-jobs").status_code,
               "other tenant": s.get(BASE + f"/api/tenants/{tid_a}/backup-jobs").status_code,
               "platform users": s.get(BASE + "/api/platform/users").status_code}
        want = {"own tenant": 200, "other tenant": 403, "platform users": 403}
        check(got == want, f"tenant admin outcomes {got}, expected {want}")
    finally:
        plat("POST", f"/api/platform/users/{uid}/disable", {"reason": "e2e acceptance cleanup"})
    return got


if __name__ == "__main__":
    only = sys.argv[1] if len(sys.argv) > 1 else None
    wait_api_ready()
    t = lib.Tenant("a")
    for fn in (enrollment, role_denied):
        if not only or only in fn.scenario: fn()
    for fn in (mtls.mtls, central.central, webrtc.webrtc_direct, selfupdate.self_update):
        if not only or only in fn.scenario: fn(t)
    matrix.main(only)
    if not only or only in large.large_cell.scenario: large.large_cell()

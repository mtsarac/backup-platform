# Lab scenario: Linux arm64 agent self-update on nexus-pi

- Commit: b238da8e
- Date: 2026-12-26
- Environment: nexus-pi (Debian 13, Linux arm64), backup-platform installed from main commit b238da8e, https://backup.msarac.me through the existing Traefik with one API container and one PostgreSQL container, enrolled arm64 computer nexus-pi-arm64.
- Inputs: synthetic tenant with one plan and one file backup; flat-root linux-arm64 self-update test versions 0.0.0, 0.0.1 and 0.0.2 built on a workstation with `.github/scripts/package-release.sh` from the arm64 publish output and validated with `.github/scripts/validate-agent-update.py`; the Release workflow did not run; lab ECDSA P-256 signing key read in place with its public half in AGENT_UPDATE_PUBLIC_KEY; no tags and no GitHub releases.
- Lab constraints: VMs are shut down after the run and never snapshotted.
- Gate: the arm64 self-update artifact validated, the signed 0.0.1 manifest was published, and nexus-pi was reachable with the agent Online before the device run.

## Criteria

| ID | Criterion |
|----|-----------|
| C1 | The arm64 self-update artifact is built on a workstation with the release packaging script's arm64 publish output, validated, and distinct from the arm64 distribution package. |
| C2 | The installed version N is verified from the running agent service before the update. |
| C3 | A signed newer arm64 version N+1 is published to the test update store, the agent updates and restarts, and N+1 is verified from the running service and the UI. |
| C4 | A distinct newer version with a bad signature is refused, and the exact pre-attempt running version N+1 keeps running. |
| C5 | Activation and rejection are verified from the running service, not from file presence. |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| C1 | PASS | `package-release.sh` built the flat-root linux-arm64 update archive on the workstation, the archive validator passed, and the layout differs from the nested arm64 distribution package; the Release workflow did not run. |
| C2 | PASS | The running agent reported 0.0.0 in the UI computer page and ran the 0.0.0 release binary before publication. |
| C3 | PASS | Signed linux-arm64 0.0.1 was published with HTTP 201; the agent updated at its 15-minute check, restarted its worker, and 0.0.1 was reported by the running service and the UI. |
| C4 | PASS | A distinct linux-arm64 0.0.2 candidate signed with an untrusted P-256 key was refused at publication (HTTP 400 invalid_manifest_signature), and when its tampered manifest was also served to the device the running agent refused the signature, staged no 0.0.2 release, and kept 0.0.1 running. |
| C5 | PASS | Versions were read from the running agent process and the service-reported UI version, not from package files; the 0.0.1 test update was retired afterwards and 0.0.1 was left installed for the final release. |

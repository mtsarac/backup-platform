# Lab scenario: Example SMB backup and restore

- Commit: 24424cb
- Date: 2026-12-19
- Environment: Fedora 44 lab VM (agent), Windows 11 lab VM (SMB share and MSSQL 2025), API stack at https://192.168.122.1:5173
- Inputs: source database e2e_src, SMB share backup-share, agent build 0.5.3, credentials from the lab credential file by reference
- Lab constraints: VMs are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| C1 | Backup to the SMB share succeeds |
| C2 | Restore into a new database matches the source row count |
| C3 | A revoked credential is refused |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| C1 | PASS | artifact stored on the share and visible in the run detail |
| C2 | PASS | restored row count equals the source row count |
| C3 | BLOCKED | the Windows VM was unreachable during the revocation step |

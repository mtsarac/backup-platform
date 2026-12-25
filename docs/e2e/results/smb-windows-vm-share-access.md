# Lab scenario: SMB credential issuance, refusal and residual access on a Windows share

- Commit: fb4ebc12
- Date: 2026-12-25
- Environment: win11 lab VM (SMB share); API, PostgreSQL and nginx in the compose stack on the lab host; linux-x64 agent as a process on the lab host
- Inputs: synthetic random files, share bp-smb-lab, one local account created by scripts/windows/provision-smb-lab.ps1 with a password made for the run
- Lab constraints: VMs are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| A1 | Host readiness is verified before the run: VM running, SSH, SMB port, encrypted share reachable |
| A2 | A file backup to the Windows share succeeds with the smb flag on |
| A3 | Terminal run: the same request is issued while the attempt is live and refused once it is terminal |
| A4 | Expired lease: the same request is issued before the lease ends and refused after it |
| A5 | SMB flag off: the same request is issued with the flag on and refused with it off, under a live lease |
| A6 | Agent revocation: the same request is issued before the agent is revoked and refused after it, under a live lease |
| A7 | Share expiry: an SMB artifact downloads through a share before it expires and is refused after |
| A8 | Share revocation: an SMB artifact downloads through a share before it is revoked and is refused after |
| A9 | Residual access: an issued credential still opens the share after revocation and after its stated expiry |
| A10 | Disabling the account or changing its password on the server ends new access with an issued credential |
| A11 | The VM is shut down after the run |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| A1 | PASS | virsh reports running, SSH and port 445 answered, encrypted share listed; Microsoft Windows 11 Pro |
| A2 | PASS | run Succeeded, 1 published file on the share |
| A3 | PASS | issued while live, then completed as Cancelled with the lease time still running: backup 409 lease_conflict audited LeaseConflict, restore 409 lease_conflict audited LeaseConflict |
| A4 | PASS | issued, then the lease was left unrenewed until it ended: backup 409 lease_conflict audited Expiry, restore 409 lease_conflict audited Expiry |
| A5 | PASS | issued with the flag on, refused with it off while lease renewal still answered 200: backup 404 feature_disabled audited FeatureDisabled, restore 404 feature_disabled audited FeatureDisabled; issued again with the flag back on |
| A6 | PASS | issued, then the agent holding the lease was revoked with the lease time still running: backup 401, restore 401 |
| A7 | PASS | 197595 bytes downloaded with a matching SHA-256, then after 60 seconds: new download answered 403 share_expired, one prepared before the change answered 403 |
| A8 | PASS | 197595 bytes downloaded with a matching SHA-256, then after revocation: new download answered 403 share_revoked, one prepared before the change answered 403 |
| A9 | PASS | the credential issued to the agent before it was revoked, used 2 seconds after its own stated expiry, read a file of another run outside its run path and wrote and deleted a file on the share |
| A10 | PASS | new session refused NT_STATUS_ACCOUNT_DISABLED when disabled and NT_STATUS_LOGON_FAILURE with the old password after a change; the session opened earlier still read a file until Close-SmbSession ended it |
| A11 | PASS | virsh reports shut off, account disabled, stack removed |

## Contract

- L1 confirmed by the owner on 2026-12-25: fencing covers only the issuance of new credentials. A credential that was already issued keeps working on the SMB server until the server side changes it.
- Residual lifetime of an issued credential: not limited by the platform. It works for as long as the server accepts the account password. The expiry in the response (at most 10 minutes, never past the lease) is advice to the agent, the SMB server does not enforce it. The credential is the account password of the connection.
- Residual reach: everything the account can reach on the share (Change on the whole share), not only the run-scoped path in the response.
- No SMB credential is ever issued through a share: the API reads the artifact itself and streams the download.

## Ticket words and cases

| Ticket words | Case | Criterion |
|--------------|------|-----------|
| terminal run | the backup or restore attempt is terminal | A3 |
| expired lease | the attempt lease ended; this is also the expiry of an issued credential | A4 |
| expiry | expiry of a share (expired grant) | A7 |
| revocation | revocation of a share (revoked grant) and of the agent that holds the lease | A8, A6 |
| SMB flag off | the smb feature flag is off | A5 |

## Ending access on the server

- Disable the account (Disable-LocalUser) or change its password (Set-LocalUser). New sessions are then refused (NT_STATUS_ACCOUNT_DISABLED after disabling, NT_STATUS_LOGON_FAILURE with the old password).
- A session opened before the account was disabled still read a file after it. Close it with Get-SmbSession and Close-SmbSession.
- Re-enter the new password in the platform connection afterwards, or backups to the share fail.


# Lab scenario: SMB backup, restore and unfinished-upload removal on a Windows share

- Commit: 50b6cb70
- Date: 2026-12-26
- Environment: win11 lab VM (SMB share); API, PostgreSQL and nginx in the compose stack on the lab host; linux-x64 agent as a process on the lab host
- Inputs: synthetic random files, share bp-smb-lab, one local account created by scripts/windows/provision-smb-lab.ps1 with a password made for the run
- Lab constraints: VMs are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| C1 | Host readiness is verified before the run: VM running, SSH, SMB port, encrypted share reachable |
| C2 | With the smb flag off the provider is not offered and an SMB connection is refused |
| C3 | The SMB account is in no group and reaches the one share only |
| C4 | A file backup to the Windows share succeeds |
| C5 | The restored files have the same SHA-256 hashes as the source |
| C6 | Turning the flag off again fails closed: no new backup and no restore through the existing connection |
| C7 | A killed agent leaves an unfinished upload that is removed once the paused run is cancelled and the agent is back |
| C8 | After a killed agent, the run resumes, succeeds and adds only its final file to the share, with the default retry policy |
| C9 | While the server still holds the earlier upload open the resumed run pauses without a second name, and succeeds once it is released |
| C10 | After the VM network link is cut during an upload and restored, the run succeeds and adds only its final file to the share |
| C11 | The VM is shut down after the run |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| C1 | PASS | virsh reports running, SSH and port 445 answered, encrypted share listed; Microsoft Windows 11 Pro |
| C2 | PASS | provider absent from the list and connection creation answered 404 |
| C3 | PASS | no group membership, the share grants Change to this account only, 2 other shares including C$ refused |
| C4 | PASS | run Succeeded and 1 published file on the share, no partial |
| C5 | PASS | 21 of 21 restored files match by SHA-256 |
| C6 | PASS | run request answered 409, restore ended Failed, no file added, removed or resized on the share |
| C7 | PASS | partial of 19 MiB stayed while the agent was stopped and the run cancelled, removed after restart with an agent.abort_cleanup audit event, earlier artifact untouched |
| C8 | PASS | partial of 19 MiB stayed while the agent was stopped, the run resumed and succeeded and the share gained only the final file of 96 MiB |
| C9 | PASS | held open on the server for 100 seconds, the resumed run paused again under the same name, then succeeded after the release and only the final file was added |
| C10 | PASS | link down for 92 seconds, first network pause observed 77 seconds after the cut (bound 180), run was Running then Paused during the cut, then Paused then Running then Paused then Running then Succeeded, one new file of the artifact's size added and no partial left |
| C11 | PASS | virsh reports shut off, account disabled, stack removed |

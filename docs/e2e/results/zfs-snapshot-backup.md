# Lab scenario: ZFS snapshot backup on disposable Fedora VM disk

- Commit: 38374064
- Date: 2026-12-25
- Environment: Fedora 44 VM (virtual-fedora) with disposable disk serial BP884-ZFS-DISK, OpenZFS pool bp884pool, API stack https://192.168.122.1:49733
- Inputs: file sources e2ezfs (Zfs snapshot) and e2ezfslive (live fallback), central storage destination, job retryPolicy maxAttempts=1
- Lab constraints: VMs are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| C1 | The disposable disk is identified by serial and exact size before any pool command, and the pool exists only on it |
| C2 | A file backup on the ZFS dataset with a snapshot and a restore succeed with matching SHA-256 trees |
| C3 | The ZFS snapshot path is observed during the backup before cleanup is tested |
| C4 | No bp_ snapshot remains after the run |
| C5 | A controlled snapshot failure leaves the live source readable and the fallback backup succeeds |
| C6 | The sanitized result record is committed and the disposable disk is detached and removed |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| C1 | PASS | /dev/vdb serial BP884-ZFS-DISK size 4294967296; pool vdev /dev/vdb1  ONLINE       0     0     0 |
| C2 | PASS | snapshot backup and restore SHA-256 trees match |
| C3 | PASS | observed 1 bp_ snapshot(s) on bp884pool/data during the backup |
| C4 | PASS | no bp_ snapshot remains |
| C5 | PASS | The run fails with SnapshotFailed and does not go on without a snapshot. The live source stays readable, and a separate backup from a source without a snapshot succeeds and restores with matching hashes. |
| C6 | PASS | pool destroyed; disk detach and VM shutdown performed by the launcher |

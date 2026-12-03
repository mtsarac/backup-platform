# Release candidate draft

**App release version:** `v0.3.0`. Agent packages use the same plain `0.minor.patch` scheme; the proposed agent package is `0.3.0`. The earlier `1.0.x` agent series (last published `1.0.10`) is retired, and agents refuse every `1.0.x` release. This draft does not create a tag, release or update package.

## Changes since the quota and central-storage work began

- Standard storage packages provide decimal 1, 2, 5, 20 and 50 GB limits. Platform administrators can assign, change or remove a package; finite limits apply across all backup destinations.
- New jobs default to Managed Storage. Agents upload central backups over HTTPS; the platform verifies the stored size and SHA-256 before accepting the backup, and restores read through the platform. A shared mount remains an opt-in option for trusted internal networks.
- Central uploads support resumable transfers and recovery of abandoned partial uploads and reservations. The platform reports central capacity and stops uploads before the configured free-space reserve is consumed.
- For a first backup without a size estimate, a supported agent stages and measures the backup before the platform decides whether it fits. Older agents that cannot make this decision are refused with an update instruction.
- Tenant administrators receive quota threshold notifications; platform administrators can find tenants near or over their limits. Backup staging checks report insufficient local space.
- Expired subscriptions stop new backups. After the 90-day retention period, backup deletion follows the normal deletion path and keeps content-free records. Tenant administrators receive warnings, platform administrators can pause deletion, and reassignment cancels pending deletion where physical deletion has not started.
- Manual agent builds include Linux x64 and Windows x64 update packages. Release builds and the agents the platform serves embed operator-approved public update keys, preserve configured trust overrides, and report safe update-deferral reason codes.
- Agent versions follow the app: release tags and manual agent builds must be plain `0.minor.patch`, and agents installed from the platform start at `0.0.0` and take the newest published release. Agents still on `1.0.x` do not move to `0.x` by themselves and must be reinstalled; there are no customer agents yet.
- Deletion failures expose a redacted exception type, and replica deletion avoids retrying failures that require operator action.

## Before owner approval

- Complete and record the shortened expiry flow, including both warnings, pause, reassignment and physical deletion records.
- Complete the final-build end-to-end matrix and Linux and Windows installer checks. Earlier proofs on other builds do not establish a final-build pass.
- Resolve or obtain explicit owner acceptance for open release blockers, including #434 and #437. Inventory each test item before cleanup and record anything the product cannot remove.
- Before publishing agent `0.3.0` to nexus-pi: reinstall the agents that run `1.0.x` (Customer: virtual-fedora and virtual-win11 on `1.0.10`; e2e-campaign: fedora-campaign-2 on `1.0.8` and win11-campaign on `1.0.0`), publish the signed `0.3.0` packages, prove an update, then retire `1.0.10`. Verify the approved update public key, deployed configuration, database backup and rollback procedure first.

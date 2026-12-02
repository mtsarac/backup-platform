# Release candidate draft

**Proposed version:** `1.0.11`, subject to owner approval and a fresh check of all published and retired agent update versions. The latest agent update published during this work was `1.0.10`; the product and its agent packages use the release version together. This draft does not create a tag, release or update package.

## Changes since the quota and central-storage work began

- Standard storage packages provide decimal 1, 2, 5, 20 and 50 GB limits. Platform administrators can assign, change or remove a package; finite limits apply across all backup destinations.
- New jobs default to Managed Storage. Agents upload central backups over HTTPS; the platform verifies the stored size and SHA-256 before accepting the backup, and restores read through the platform. A shared mount remains an opt-in option for trusted internal networks.
- Central uploads support resumable transfers and recovery of abandoned partial uploads and reservations. The platform reports central capacity and stops uploads before the configured free-space reserve is consumed.
- For a first backup without a size estimate, a supported agent stages and measures the backup before the platform decides whether it fits. Older agents that cannot make this decision are refused with an update instruction.
- Tenant administrators receive quota threshold notifications; platform administrators can find tenants near or over their limits. Backup staging checks report insufficient local space.
- Expired subscriptions stop new backups. After the 90-day retention period, backup deletion follows the normal deletion path and keeps content-free records. Tenant administrators receive warnings, platform administrators can pause deletion, and reassignment cancels pending deletion where physical deletion has not started.
- Manual agent builds include Linux x64 and Windows x64 update packages. Release builds embed operator-approved public update keys, preserve configured trust overrides, and report safe update-deferral reason codes.
- Deletion failures expose a redacted exception type, and replica deletion avoids retrying failures that require operator action.

## Before owner approval

- Complete and record the shortened expiry flow, including both warnings, pause, reassignment and physical deletion records.
- Complete the final-build end-to-end matrix and Linux and Windows installer checks. Earlier proofs on other builds do not establish a final-build pass.
- Resolve or obtain explicit owner acceptance for open release blockers, including #434 and #437. Inventory each test item before cleanup and record anything the product cannot remove.
- Verify the approved update public key and signing process, deployed configuration, database backup and rollback procedure, and the highest published or retired agent update version before choosing the final version.

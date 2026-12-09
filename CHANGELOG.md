# Release v0.3.1

Agent packages use the same `0.minor.patch` version scheme. Agents on the earlier `1.0.x` series do not update to `0.x` automatically and must be reinstalled.

## Changes since the quota and central-storage work began

- The theme control in every header is one button that cycles system, light and dark; its name and tooltip state the current mode and the next one.
- Disabling a backup job cancels its queued and retry-pending runs and stops retries of its failed runs (a manual retry answers `409` with `reason: job_disabled`). A run already executing finishes.
- `Authentication:TrustedProxies` is one comma-separated list of proxy IP addresses and CIDR ranges that works behind nginx, Traefik and Caddy. `docker-compose.traefik.yml` takes `TRUSTED_PROXIES` instead of `TRAEFIK_IP`.
- Changing the password ends the account's other sessions, counts wrong current passwords against the sign-in limit, and is refused while a session still waits for its second factor. The IP sign-in limit covers a client's whole IPv6 /64 prefix.
- Standard storage packages provide decimal 1, 2, 5, 20 and 50 GB limits. Platform administrators can assign, change or remove a package; finite limits apply across all backup destinations.
- New jobs default to Managed Storage. Agents upload central backups over HTTPS; the platform verifies the stored size and SHA-256 before accepting the backup, and restores read through the platform. A shared mount remains an opt-in option for trusted internal networks.
- Central uploads support resumable transfers and recovery of abandoned partial uploads and reservations. The platform reports central capacity and stops uploads before the configured free-space reserve is consumed.
- For a first backup without a size estimate, a supported agent stages and measures the backup before the platform decides whether it fits. Older agents that cannot make this decision are refused with an update instruction.
- Tenant users see their own usage against the package quota and what their own storage connections report. Capacity and free space of the central storage are visible to platform administrators only, in the API and the web UI.
- Tenant administrators receive quota threshold notifications; platform administrators can find tenants near or over their limits. Backup staging checks report insufficient local space.
- Expired subscriptions stop new backups. After the 90-day retention period, backup deletion follows the normal deletion path and keeps content-free records. Tenant administrators receive warnings, platform administrators can pause deletion, and pausing or assigning a package takes pending deletions back, newest first, only while they fit the package limit (the rest stays pending and is deleted at the normal deadline) where physical deletion has not started.
- Manual agent builds include Linux x64 and Windows x64 update packages. Release builds and the agents the platform serves embed operator-approved public update keys, preserve configured trust overrides, and report safe update-deferral reason codes.
- Agents installed from the platform start at `0.0.0` and can update to the newest supported release.
- Deletion failures expose a redacted exception type, and replica deletion avoids retrying failures that require operator action.
- Platform administrators can delete a workspace with explicit confirmation. Deletion revokes its agents and tokens, removes stored secrets and data, and shows pending replica deletions; force-finish records replicas or legacy secrets that could not be verified.
- Ordinary retention preserves the newest successful backup per job that has an available verified replica. Manual deletion and subscription expiry remain independent.
- Agent-direct downloads work with default Edge and Chrome settings: for a browser offer that hides its address behind a `.local` name, the platform adds a candidate at the address the browser connected from.
- A direct upload that loses the backend while it registers or resolves its storage access now retries and pauses with its checkpoint kept instead of failing the backup. A bandwidth profile holds at most 200 schedule windows.
- Cancelling a pending backup deletion answers `409` with `restore_exceeds_quota` when restoring its bytes would push a tenant on a finite package past its limit.
- The newest successful backup of a job stays repairable (manual repair and automatic discovery) after its retention period passed, like it stays protected from retention.
- Editing a backup job's database login deletes the login it replaces unless another job, restore or discovered instance still uses it, and a login stored for a restore form that is never submitted is removed after an hour.
- The platform demo request list is paged, searchable and sortable on the server, newest first by default. `GET /api/demo-requests` answers `{ items, totalCount, page, pageSize }` like the other platform lists.

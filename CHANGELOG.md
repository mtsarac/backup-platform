# Changelog

All notable changes to this project are documented in this file.

The format is based on Keep a Changelog.

## [Unreleased]

### Changed
- api: deleting the last restorable backup of a job, or one whose other backups cannot be confirmed, is refused with `last_backup` or `other_backups_unconfirmed` until the request carries `seenWarning`
- storage: central storage is declared only by platform storage areas, and the central root, reserve and mount environment settings are removed
- backup: a job's single schedule and backup type are replaced by a per-type backup plan (full required, differential and transaction log optional); jobs and their schedules, chains and old recovery kits are deliberately reset at upgrade, interrupted backups and restores are cancelled, and preproduction state does not survive
- recovery: split the kit's shares with the vetted SecretSharingDotNet library in a versioned `BPSHARE2:` format
- recovery: old `BPSHARE1:` share files are refused explicitly; the kit reset is procedural, with no migration or old reader
- recovery: keep the matching old kit and `bp-recovery` executable for a retained artifact until it is retired, and get owner approval before resetting retained data
- backup: run admission refuses a system database or snapshot on a chain plan, a copy-only chain plan, a second chain-enabled job on one database, a missing agent backup capability, and a typed manual run without a chain; a manual run accepts a backup type
- backup: every plan entry keeps its own cron, time zone, grace and effective-from, occurrences are recorded per backup type, and coinciding due types are admitted full, then differential, then log while the others are recorded as overlap skips

### Added
- backup: the delete dialog warns before the last restorable backup of a job is deleted and explains why a deletion is refused
- platform: serve a Prometheus metrics endpoint with token or isolated-listener authentication and a bounded label set
- storage: central storage is tested on setup and periodically, with retry
- platform: list each plan's workspaces and the workspaces without a plan on the overview

### Fixed
- security: the inbox and the pre-tenant membership list read only the signed-in user's rows, a tenant session no longer reaches other users' notifications, and the runtime role may change only the read and recognized state of a notification
- backup: retention cuts off only the old end of each database: everything from the newest full that is confirmed to exist at or before the keep period stays, with all its copies; single logs, differentials and surplus copies are no longer removed
- backup: the job's current keep period decides, and the newest backup that is confirmed now stays, also for a database that has failed for weeks; retention switched off deletes nothing
- backup: the decision is checked again before the backend deletes and before an agent picks the task up; when it cannot be confirmed, the backup stays
- backup: deleting a backup by hand is refused only while a later differential or log backup still needs it, so a single SQL Server full and the newest backup may be deleted
- backup: tenant deletion also takes over failed, stopped and quarantined copies
- backup: retention counts a copy only when the object has the recorded size and can be read, takes its time from the database, and cancels a deletion at the end of its lease
- backup: a full that a log backup reaches past does not cut off the older chain; the next full without one does
- backup: a delete that was attempted and is no longer allowed makes the copy available again 15 minutes after its lease, once it can be read; until then it is checked hourly
- ui: the platform settings menu entry is highlighted on its pages, the job summary and schedule step use the translated backup type names, every search box and the agent log search match Turkish letters alike, lists keep missing values last, and picked days for a plan end and artifact filters end in the application time zone
- storage: an abandoned SFTP or SMB upload now has its partial file removed, also by the agent cleanup after a restart
- security: a stored database login that nothing uses is deleted after a grace period, and saving a job, restore or discovery instance with a deleted login asks for it again
- download: a transfer that fails after its share was revoked is recorded as cancelled by revocation
- backup: name a server without TLS instead of invalid configuration
- docs: the command that removes the recovery shares from the server now removes them; if you ran the earlier one, run it again and list the kit directory
- docs: the security model states the enforced password minimum of 8 characters, and 12 for the bootstrap administrator
- security: the bootstrap administrator password is checked against the common password list
- security: a failed passkey registration or second factor request answers a fixed error code and logs the cause instead of returning the exception text
- security: SFTP hosts are filtered by the same address rules as S3 and notifications; a private or special range that only SFTP accepted must be added to `Backups:Sftp:AllowedPrivateNetworks` on the API or `Agent:Backup:Sftp:AllowedPrivateNetworks` on the agent

## [0.4.0] - 2026-12-12

### Added
- install a second agent per host with an instance name
- frontend: establish neutral design foundation
- add public product page
- frontend: streamline panel shells and tenant landing
- frontend: add shared table for computers
- expand product page and unify product name
- add demo request workflow
- use shared data table for demo requests
- frontend: align tenant overview and lists
- unify tenant backup history pages
- finish tenant backups, restores and shares on shared patterns
- tenant pages C on shared patterns (storage, notifications, settings, account)
- platform pages on shared patterns (tenants, users, plans, storage, shares)
- finish platform pages on shared patterns (tenant detail, wrap keys, subscription history, audit badges)
- frontend: lint no em dash, no comments and raw h1
- generate OpenAPI document at build with CI drift check (#561)
- generate frontend API types from OpenAPI and migrate the agents feature (#562)
- web: explain the single-tenant membership refusal (#566)
- generate tenant frontend API types from OpenAPI (#563)
- type platform API responses and generate platform frontend types (#564)
- recovery: prove a recovery kit opens a real artifact
- agent: list file-source folders under allowed roots
- server: file-browse polling task with server-side path validation
- frontend: wizard folder picker for file sources
- default new backup jobs to encryption on (#641)
- recovery: provision the platform recovery kit at install (#642)
- default API-omitted encryptionPolicy to Required (#641)
- api: provision agent mTLS issuer at bootstrap (#644)
- scripts: add signed agent update publish and retire commands
- frontend: code-split routes and enforce bundle budget (#686)
- frontend: password show/hide toggle and skip link on auth pages (#688)
- frontend: password toggle on security and passkey reauth fields (#688)
- frontend: add sample privacy policy page (#689)
- account: disable on deletion request and delete after 30 days (#690)
- release: generate changelog and release notes

### Changed
- frontend: cleanup old components, aliases and lint rule becomes error
- derive quota and schedule types from generated schemas (#563)
- reuse the vault request builder for destroy (#588)
- delete handwritten API request types and document the remaining routes (#565)
- derive transports and quota policy list types from generated schemas (#565)

### Fixed
- clear shellcheck SC1007 in the Linux installer scripts
- let a named Windows agent instance pass its own enrollment bootstrap
- downloads: add the observed client address next to mDNS host candidates (#511)
- validate ICE candidates and resolve trusted proxy chains
- frontend: clarify migration and preserve test viewport
- use shared product page patterns
- frontend: update vulnerable websocket dependency
- address product page review findings
- align product catalog with translation checks
- address demo request review findings
- keep mobile demo preferences view only
- frontend: apply tenant page review findings
- frontend: drop em dash placeholder in dashboard row
- platform pages review findings (pager clamp, mobile view-only tenant detail)
- keep plan row actions visible at desktop width
- restore: keep the staged backup readable by the engine service under a restrictive umask (#579)
- security: enforce single tenant membership and filter backup deletion records (#566)
- security: refuse a typed database login for another tenant's agent and drop it on refused job updates (#567)
- security: drop a minted login on every refused job update (#567)
- security: restrict agent-direct WebRTC candidates and refuse oversized share extensions (#568)
- security: staged restore files take the staging directory group and are created 0640 (#569)
- security: standard trusted proxy list, change-password hardening, IPv6 sign-in limit (#570)
- security: delete replaced job database login and sweep abandoned restore form logins
- keep unknown notification transport secret keys answering 400 (#564)
- destroy retired wrap keys irreversibly on every secret provider (#588)
- destroy tenant wrap keys irreversibly on purge (#594)
- keep deleting tenants out of the schedule and away-agent jobs out of the sweep batch (#572)
- update vulnerable .NET dependencies
- frontend: offer discovered named SQL Server instances in the create wizard
- frontend: drop orphaned i18n entry for the removed picker hint
- storage: show stored central backup bytes, warn on them not host disk
- sftp: show the real SFTP failure cause and unstick direct downloads
- sftp: name host-key cause on restore and stop deletion-failed headline
- test: make R1 crash-outage phase pass
- scheduling: add Quartz 4.9 fired trigger occurrence columns
- agent: recover a rejected identity on Windows reinstall
- scripts: send an Idempotency-Key when A1 creates a backup job
- frontend: show pointer cursor on clickable elements
- scripts: repeatable VM lab setup and clear bandwidth preflight errors
- frontend: compress and cache assets, add SEO files and full favicon set (#685)
- frontend: add generated favicon PNG and ICO files (#685)
- frontend: pointer cursor on select field labels and nav footer controls (#682)
- frontend: runtime validation, guarded theme storage, noUncheckedIndexedAccess (#687)
- frontend: lazy-load API contract validation to keep entry bundle under gate (#687)
- frontend: match contract generation and formats to real API responses (#687)
- storage: flag undecryptable stored secrets for reauthorization
- storage: report marking result and add i18n catalog entry
- storage: flag undecryptable secrets on backup runs for every provider
- frontend: return real 404 for unknown paths (#707)
- scripts: align bandwidth acceptance with direct Drive uploads

## [0.3.1] - 2026-12-04

Agent packages use the same `0.minor.patch` version scheme. Agents on the earlier `1.0.x` series do not update to `0.x` automatically and must be reinstalled.

### Changes since the quota and central-storage work began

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

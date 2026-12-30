# Backend (.NET 10 Solution)

[![CI](https://github.com/mtsarac/backup-platform/actions/workflows/ci.yml/badge.svg)](https://github.com/mtsarac/backup-platform/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)
![PostgreSQL 18](https://img.shields.io/badge/PostgreSQL-18-4169E1?logo=postgresql)

The backend solution behind Backup Platform: the multi-tenant ASP.NET Core API, background scheduler/workers, outward-polling database/filesystem agents, and modular domain/infrastructure providers. Open `BackupPlatform.sln`.

> 🔗 **Subsystem Hub**: [Root README](../README.md) · [Frontend Guide](../backup-frontend/README.md) · [Scripts & Tooling](../scripts/README.md) · [Domain Glossary](../GLOSSARY.md) · [Architecture Decisions](../docs/adr/)
## Layout

```text
src/
  hosts/
    api/             ASP.NET Core API, scheduler, background workers
    agent/           Agent executable (Windows service or Linux systemd unit)
  core/
    domain/          Entities and rules, no framework dependencies
    application/     Use cases and ports
    contracts/       DTOs shared by the API and the agent
    encryption/      Encryption formats and recovery helpers
    infrastructure/  EF Core, PostgreSQL, migrations
  modules/           Backend features: agents, identity, managed-service,
                     notifications, storage, tenancy
  providers/
    backup/          abstractions, file-system, mssql, postgresql
    storage/         abstractions, central, local, sftp, google-drive, s3, smb, ftp
    secret/          abstractions, data-protection (encrypted in the platform database)
  agent/             core, transport, direct-download, platform-windows, platform-linux
tests/               unit, architecture, agent, integration, windows, windows-test-probe
deploy/              Agent installers and release README files
```

The architecture tests enforce the dependency direction between these layers, so a new reference that breaks it fails the build.

## How it fits together

- PostgreSQL is the only source of truth for schedules, run state, leases, and concurrency. The backup scheduler sweeps for due jobs and expires unclaimed runs.
- Agents authenticate with an enrolled identity, poll for tasks, and renew a lease while they work. A stale agent cannot change a run that a newer one owns.
- Backup and restore engines sit behind provider interfaces. Adding an engine means adding a provider and an agent capability, not changing the pipeline.
- Secrets are stored encrypted with ASP.NET Data Protection and are not logged or returned by the API.
- Tenant data and platform-wide work use separate stores and database contexts (ADR [0003](../docs/adr/0003-tenant-and-platform-operations-contexts.md)). Tenant requests go through a tenant store on `PlatformDbContext`, bound to the request's tenant with global query filters and a write guard. Workers, agent identity and leases, authentication and platform administration use a platform-operations store on `PlatformOperationsDbContext`, which is unfiltered. Stores that served both kinds of caller are split into one interface per side. This is application-level isolation, not PostgreSQL row-level security: `PlatformOperationsContextTests` in `tests/architecture-tests` pins which files may name `PlatformOperationsDbContext` or call the `PlatformCompanion`/`PlatformSide` helpers, so a new use is a visible, reviewed allow-list change. Tenant members are all tenant administrators ([ADR 0002](../docs/adr/0002-tenant-members-are-administrators.md)).
- A successful full backup smaller than half of the previous successful full backup of the same job raises one `backup_size_small` notification with both sizes. Differential, incremental and log backups are not compared, and run completion is unaffected.

Subscription expiry starts a 90-day countdown (`subscription end + 90 days`). Tenant members read it at `GET /api/tenants/{tenantId}/backup-deletion` and platform administrators at `GET /api/platform/tenants/{tenantId}/backup-deletion`; an administrator pauses or resumes it with `PUT` and `{"paused":true|false}` (audited). Assigning any package clears the deadline and takes back deletions still waiting out their grace period. Tenant administrators get an in-app `backup_deletion_warning` 30 and 7 days before the deadline. At the deadline, `BackupDeletionWorker` queues every available backup for deletion through the normal artifact delete path (reason `PlanExpired`, the artifact's own grace period applies, agent-direct destinations are still deleted by their agent), and once all copies are gone writes a content-free record (tenant, job, backup id, size, created and deleted times, reason `subscription_expired`) readable at `GET /api/platform/tenants/{tenantId}/backup-deletion-records` and `GET /api/tenants/{tenantId}/backup-deletion-records`. For development and tests only, `ManagedService:BackupDeletion:GracePeriod` (for example `00:09:00`) shortens the 90 days and the two warnings scale with it; `ManagedService:BackupDeletion:Enabled` and `Interval` control the worker. Pausing also restores deletions still in their grace period; a physical delete that already began is not stopped. Subscriptions that ended before this feature was first deployed get their deadline counted from that deployment (now plus 90 days), never in the past, so no backup is queued on the first worker pass.

Storage packages are plans with decimal byte limits. Every deployment has the standard 1, 2, 5, 20 and 50 GB plans (1,000,000,000, 2,000,000,000, 5,000,000,000, 20,000,000,000 and 50,000,000,000 bytes). A platform administrator assigns or changes a package with `PUT /api/platform/tenants/{tenantId}/subscription` (`{"planId":"..."}`) and removes it with `DELETE` on the same path, which ends the subscription now: new backups are refused with `subscription_required`, and the deletion countdown above starts. Each step is audited (`subscription.assigned`, `subscription.changed`, `subscription.removed`) and the next backup run is admitted or refused against the new limit. The one limit per tenant covers every destination.

A finite storage package is a hard limit across every destination. The quota policy sets the accounting mode and the warning and critical thresholds; every destination is counted, and new backups, central uploads, repairs and the cancellation of a pending backup deletion (`restore_exceeds_quota`) are refused at the limit. A tenant without a limit is never refused.

Central storage areas are registered at runtime by a platform administrator and every workspace is bound to one area; see [central storage](../README.md#operations). Each tenant's folder under its area is named by its scope: `AllTenants` (true by default) derives one from the tenant id, and tenants listed in `TenantScopes` keep their configured scope. A configured scope may not be another tenant's id. With AllTenants false and no pinned scope, central uploads fail with a scope-not-configured reason instead of retrying. The storage sweep also covers these tenant directories.

Storage areas are administered by a platform administrator at `GET`, `POST`, `PUT` and `DELETE /api/platform/storage/areas`. The process-wide catalog reloads from the database immediately after an area write and every `Storage:Areas:CatalogRefreshSeconds` (default 60).

### Agent logs

The agent records an allowlist of structured operational events under its credential-store
directory in `logs/`. Messages and exception text are never copied from arbitrary log
arguments: the event code determines the safe message, level and component. The runtime
disables other logging providers so unfiltered exception text cannot bypass the allowlist
through console or system-service logs. Existing `Logging:LogLevel` settings control which
events are recorded. A segment holds at most 100 events. `Agent:Logging:MaxPendingSegments`
limits the offline queue to 100 segments by default (minimum 2), plus the active segment
of at most 100 events; set `Agent__Logging__MaxPendingSegments` to override it. When the
limit is reached, the oldest queued segments are discarded to make room for one warning
record containing the number of lost records. An in-flight segment is kept until its
delivery completes. The latest ten acknowledged segments remain locally.

The backend stores logs for 30 days after receipt by default; set
`AgentLogs:RetentionDays` to a positive number to change this. Tenant members can query
their own agent logs by agent, job, run, level, time and text. The UI can refresh
periodically and download the displayed (up to 1,000) records as JSON.

### Advisory backup health

Tenant members and platform administrators can read `GET /api/tenants/{tenantId}/backup-jobs/{jobId}/health`
and `GET /api/tenants/{tenantId}/observability/health-summary`; tenant membership
or platform administrator access is checked before reading that tenant's data.

The deterministic score weights freshness (40), usable verified replicas of the
latest successful backup (30), latest isolated restore verification (20), and
the fullest configured destination (10). Freshness takes the first scheduled
occurrence after the latest successful backup, or after job creation when the
job has never succeeded, using the saved cron schedule and its time zone. A job
that has succeeded earns 40 points until 24 hours after that occurrence and
zero with reason `backup_stale` after that; a scheduled job that has never
succeeded reports `backup_missing` until 24 hours after its first occurrence
and `backup_stale` after that. Jobs without a schedule get an explicit
unavailable freshness factor, not an assumed daily schedule. Editing a schedule
starts its first occurrence from the new effective time, so an earlier success
does not immediately mark the edited schedule stale. Queued, running,
paused, failed and other non-successful runs do not change freshness. Missing, failed,
unknown-quota, future-dated, or over-24-hour-old capacity observations earn no
capacity points. Capacity probes and health share the same thresholds: below
80% earns ten points, 80% up to (but excluding) 90% earns five, and 90% or above
is Critical and earns zero.
If the job's latest backup chain is Broken, the freshness factor is zero with reason `chain_broken`; a new conventional full backup opens an active chain and restores full freshness evaluation.

Scores of at least 80 are Healthy, 50–79 Degraded, and below 50 Critical.
Untested or expired (over 30 days) successful restore verification earns twenty
points; a failed latest test earns zero. Empty tenants return null average and
state rather than a fabricated healthy score. Summaries batch latest evidence
per job/connection and include tenant-owned capacity risks. The job detail
screen explains all four factors. Health reads never change backup admission,
leases, execution, or completion.

### Idempotent job creation

`POST /api/tenants/{id}/backup-jobs` **requires exactly one valid `Idempotency-Key`** (1-128 printable ASCII); a missing, repeated or malformed header answers `400` (`field: Idempotency-Key`) before anything is read or written. The job stores the key and a fingerprint of the normalised request: an HMAC-SHA256 over tenant, key and request, a typed database login included, keyed with a platform secret (`platform-job-idempotency-key-v1`: 32 random bytes in the shared secret store, created once under a PostgreSQL advisory lock, so every API node and restart uses the same key). A leaked job row therefore lets nobody test password guesses offline. An unconditional unique index on (tenant, key) backs it, so a disabled job keeps its key. Same key and same request answers `200` with the original job (no credential exchange, audit entry or schedule synchronisation happens again); same key and another request answers `409 idempotency_conflict`. Concurrent identical requests on any API node produce exactly one job.

The web UI keeps the key of a job-create request across a page reload: it is stored in `sessionStorage` under `bp_idem:` plus the SHA-256 of the request body (tenant included), written before the request is sent, removed once the outcome is known (success or a definite rejection) and cleared when the session ends. A lost response followed by a reload therefore retries with the same key; a different body gets a new key, and a re-login after a lost response can still create a duplicate.

`DELETE /api/tenants/{id}/backup-jobs/{jobId}` archives a job ("Korunan veriyi kaldır"): `204`, tenant `UserAdmin` only (a platform administrator or non-member gets `403`). The job is disabled for good (its schedule stops, nothing starts again), leaves `GET .../backup-jobs` (unless `?includeArchived=true`, which lists it with `archivedAt`, to feed history filters), `/dashboard` and the health summary, and answers `409 job_archived` to a second archive or to any update, schedule, retention, enable or disable request; there is no way back. The row is never deleted: runs, backup files, restores and shares stay readable (`GET .../backup-jobs/{jobId}` and `/backup-runs` still carry the job name), and an archived job's backup files expire through normal retention.

Ordinary retention keeps the latest successful backup of each job that has an available verified replica. This includes archived jobs. Manual deletion and subscription expiry still apply, and retained replicas count against quota. A verified replica is not proof that its storage, agent or decryption keys are available.

Archiving also ends the job's unfinished runs in the same transaction: queued, retry-pending and paused runs become `Cancelled` and keep their earlier attempts as history. An attempt already leased or running is not interrupted; if it then fails or is lost, its run ends `Cancelled` instead of scheduling a retry (a success stays a success). Manual retries of an archived job's runs answer `409 retry_not_allowed` (`reason: job_archived`), and nothing of an archived job is dispatched to an agent.

Disabling a job (`POST .../backup-jobs/{jobId}/disable`, or revoking its agent) cancels its queued and retry-pending runs in the same transaction; they keep their earlier attempts. Failed runs are not retried while the job is disabled: the claim and the automatic retry scan skip it, and a manual retry answers `409 retry_not_allowed` (`reason: job_disabled`) until the job is enabled again. A run already executing (leased, running or paused) finishes; if it then fails or is lost, its run ends `Cancelled` instead of scheduling a retry.

`GET /api/tenants/{id}/backup-jobs/health-timeline?timeZone=Europe%2FIstanbul` returns `{timeZone, jobs: [{jobId, jobName, days: [{date, status, attemptCount}]}]}` for non-archived jobs in that tenant. The required IANA time zone determines each local calendar day; missing or invalid names return `400`. The 14 days run oldest first through today. `date` is `yyyy-MM-dd`, and `attemptCount` counts backup runs created that day. Status is `NoJob` before the job's local creation date, `NoBackup` for an empty day, `Succeeded` if any run succeeded, `Running` for an active run today when none succeeded, otherwise `Failed`. A successful run takes priority over a running or failed run on the same day.

A typed login is stored under a reference derived from the request, after a claim row in `job_credential_claims` was written. A retry reuses the one credential. A request that creates nothing (validation error, conflict, unknown agent) deletes the credential it stored; a creation that is interrupted after storing it and never retried is removed by `JobCredentialSweepWorker` (every minute, every node) once its claim is older than one hour and no job references the credential. The sweep locks each stale claim row (`FOR UPDATE SKIP LOCKED`) from selection until the credential is deleted and the claim removed, in one transaction; a retry's claim waits on that row, then claims and rewrites the credential afresh, and a claim refreshed before the selection is not stale at all. A job therefore never ends up referencing a credential a sweep deleted. `PUT` is not idempotent. Jobs created before the migration have no key and stay valid. Other tenants' keys never match.

Invalid retention settings on job creation return `400` with `field: retention` and `code: invalid_value`, as on retention updates.

### List endpoints: paging, search and sort

A paged list endpoint accepts `page`, `pageSize` (default 25, at most 100), `search`, `sort` and `dir=asc|desc`, bound once by `ListParams` (`hosts/api/Endpoints/ListQueryBinding.cs`) into the `ListQuery` record (`Application/Lists`). `search` is a case-insensitive contains match on the endpoint's declared text columns, sent to Postgres as a bound parameter (`%` and `_` are literal). `sort` must name a field in the endpoint's `SortMap<TEntity>`; without it the endpoint keeps its own default order. `dir` defaults to the field's natural direction (dates newest first, everything else ascending). Text sorts ignore case, rows with no value sort last in both directions, and a unique tiebreaker keeps pages stable. An unknown `sort` or a bad `dir`, `page` or `pageSize` answers `400` `{ "error": "invalid_request", "field": …, "code": "invalid_value" }` once the route chains `.WithListQuery()`. A store declares its map next to its query and calls `ApplySearch`, `ApplySort` and `ToPagedResultAsync` (`Infrastructure/Lists`); `PostgreSqlPlatformAdministrationStore.ListUsersAsync` is the reference.

Platform list sort fields: tenants `name`, `memberCount`, `agentCount`, `enrollmentEnabled` (default `name`); tenant memberships `displayName`, `username` (default `displayName`); agents `hostName`, `tenantName`, `status`, `connectivity`, `lastSeenAt`, `enrolledAt` (default `enrolledAt`); plans `name`, `enabled`, `storageLimitBytes`, `tenantCount`, `createdAt` (default `createdAt`). Tenants and memberships have no stored creation date. Agent enrolment is the first credential's issue time, not agent creation; agents without a credential sort last. Tenant and plan searches match name, membership searches match display name or username, and agent searches match host or tenant name. Agent `tenantId`, `connectivity` and `status`, and plan `enabled`, remain available alongside search and sort.

Backup files (`GET /api/tenants/{id}/backup-artifacts`) sort by `createdAt` (default, newest first), `size`, `status`, `jobName` and `databaseName`, and `search` matches the job name, the database name and the stored file name (not the folder it sits in). `status` orders Available, DeletePending, Deleting, DeleteFailed, Deleted, Unverified. Unverified means no available verified replica and no deletion in progress; it does not mean a deletion was requested. The filters are `jobId`, `agentId`, `state`, `from` and `to`; the job and database names are joined in SQL.

Search is folded on both sides by one rule (`Infrastructure/Lists/TextFold.cs`, the frontend's `foldSearch` applies the same table): case is ignored, `İ`, `I`, `ı` and `i` are the same letter, and `ş ğ ç ö ü` equal `s g c o u`, so `INDIGO`, `İNDİGO` and `ındıgo`, or `Şifreli`, `ŞİFRELİ` and `sifreli`, find each other. The term is folded in C#, each column in SQL (`lower(translate(column, …))`, mapped as a database function); `%` and `_` stay literal. The fold is a scan of the already scoped rows, as the previous case-insensitive contains match was, and no index is used for it. The restores list also matches a verification restore when the folded term is part of `dogrulama` or `deneme` (the words of its label "Doğrulama denemesi"), and the platform storage connections list also searches the provider's display name ("SFTP", "Managed Storage (Central)"; the Turkish wording the page shows exists only in the frontend catalog and is not searched).

Enum-like columns sort by what the user reads: a `SortMap` key built with `Ordinal(field, key, displayOrder…)` is a SQL `CASE` that ranks the values in the order of their Turkish labels. Converted: users `role` and `isDisabled`; tenants `enrollmentEnabled`; agents `status` and `connectivity`; backup runs and restores `status`; download attempts `result`; notification deliveries `status` and `kind`; subscription history `status` (effective status); storage usage `state`. Left as stored because their label exists only in the frontend: audit `action` (a code the page translates) and notification `eventType`; backup file `status` follows the lifecycle order and its label is derived from several fields; the storage connection `provider` sorts by its type key. Plan `name` sorts naturally (`Natural`): digit runs are zero-padded to 12 digits by two `regexp_replace` calls, so `1 GB, 5 GB, 10 GB, 20 GB, Legacy Unlimited, Preview` (a number longer than 12 digits compares by its last 12).

Names that must be unique ignoring case (plans, quota policies, storage connections, notification channels) store `NameKey.Of(name)`, which lower-cases like PostgreSQL (`İ` becomes `i`); the database check constraints compare the key with `lower(btrim(name))`.

A `page` above 1,000,000, including a number beyond the integer range, is clamped to 1,000,000 instead of answering `400`; the list then answers an empty `items` with the true `totalCount` (it is not moved to the last page; the frontend does that). A `page` of zero, a negative number or text still answers `400` naming `page`.

### Request boundary

Hostile input is refused at the edge with a controlled `400`, after authentication and authorization (an anonymous or unauthorized caller still gets `401`/`403` first, whatever the id) and before any handler or database call. The body is always `{ "error": "invalid_request", "field": …, "code": "invalid_value" }`; nothing about the database or an exception is ever returned.

- **NUL characters.** PostgreSQL text cannot store U+0000, so a NUL in any JSON string or dictionary key (`NulFreeStringConverter`, registered for every JSON body of a user-facing route; `/api/agent/` bodies are validated by their own handlers, which name the offending field) or in any query-string name or value (`RequestBoundaryMiddleware`) answers `400`. Kestrel itself already refuses a NUL in the path. Sign-in accepts a 3–128 character ASCII username or a valid ASCII email; an identifier no account can have is answered `401` like an unknown user and still counts against the source IP.
- **All-zero ids.** The all-zero Guid is never issued and every typed id rejects it, so it answers `400` (`field` names the route or query parameter) in any route or query value, on every route, agent routes included. A resource that merely does not exist, or belongs to another tenant, still answers `404`. Ids inside a JSON body (agent, plan, user, job, artifact…) are checked by their handlers and never answer `500`.
- **Restore request size.** The tenant restore routes accept a body of at most 512 KiB (`RestoreEndpoints.MaximumRequestBytes`); a larger one answers `413`. The JSON is bound once, with no second parse. A `shareId` in the query string, in the `X-Share-Id` header or in the body (including `null`) answers `400` with `field: shareId`: restore never takes a share. Malformed JSON answers `400`.

Browser sessions are stored server-side. Normal sessions expire after 12 hours idle or seven days from creation; remember-me sessions expire after 30 days without an idle limit. Last activity is written at most once per minute, so idle expiry can occur up to a minute early. `GET /api/auth/sessions` lists the caller's active sessions; `DELETE /api/auth/sessions/{id}` and `DELETE /api/auth/sessions` end one or all, respectively. These writes require antiforgery tokens. Login failures are progressively delayed per normalized account and source IP, starting after five failures and capped at 15 minutes; counters age out after 24 hours. To prevent anonymous callers from probing whether a username and email belong to the same account, account-level lockouts return a generic 401 without exposing alias linkage, while IP-level lockouts return 429 with `Retry-After`.

A successful password verification clears the login failure counters of that account and of the source IP; other accounts' counters are kept. Trade-off: a caller who holds one valid credential can reset the failure count its IP shares with other users; per-account limits remain. Second-factor (`totp`, `recovery`) attempts are counted per account only, never per IP, so a shared IP cannot lock out unrelated accounts.

The API accepts `X-Forwarded-For` and `X-Forwarded-Proto` only through proxies listed in `Authentication:TrustedProxies`; by default no proxy is trusted. The setting is one comma-separated list of IP addresses and CIDR ranges as seen by the API, for example `Authentication__TrustedProxies=192.0.2.10,2001:db8::10,172.29.0.0/16`. This one setting is the whole configuration for nginx, Traefik, Caddy and any other proxy that appends the peer address to `X-Forwarded-For`; there is no per-proxy option. Settings written as indexed values (`Authentication__TrustedProxies__0`) are still read. Hostnames and invalid entries prevent startup. Do not list addresses from which untrusted clients can directly connect, and prefer exact addresses or the smallest range that covers the proxies. Restrict API access to the proxy and other explicitly authorized peers.

Forwarded addresses are processed from right to left until the first untrusted address, so a chain such as `cloudflared` → Traefik → API needs both proxy addresses in the list; an address that is not listed becomes the client address. Each proxy must append the address of its peer and preserve only verified forwarding headers; never pass an unverified client-supplied `X-Forwarded-Proto`, which controls HTTPS detection. The bundled nginx configuration appends `X-Forwarded-For` and sets `X-Forwarded-Proto: https`; use it only when the public connection is actually HTTPS and account for any upstream proxy. The login, password-reset and rate-limit counters, session addresses and download audit use the resulting client address; IPv6 clients are limited per /64 prefix.

For TLS termination, configure the proxy's IP above and forward `X-Forwarded-Proto: https`; otherwise the API sees the backend connection's scheme, which can cause HTTPS redirects or agent authentication failures. Only the rightmost forwarded scheme is used. Session cookies remain `Secure` and require HTTPS at the browser. Without a trusted proxy, the direct peer is used for IP throttling, so clients behind a proxy share a limit. The API disables ASP.NET Core's automatic `ASPNETCORE_FORWARDEDHEADERS_ENABLED` handling; configure only `Authentication:TrustedProxies`.

For a Cloudflare Tunnel → `cloudflared` → Traefik → API chain, list Traefik's actual TCP source IP as seen by the API and the `cloudflared` address appended by Traefik. Give both proxies stable addresses and update the allow-list when they change. Configure Traefik's entrypoint `forwardedHeaders.trustedIPs` with the actual `cloudflared` peer address, never `forwardedHeaders.insecure`; prevent other clients from connecting from that address. Cloudflare's edge must be the only route to the tunnel and must replace untrusted client forwarding headers. Verify the final headers at the API and forward the verified public `https` scheme.

Passkey ceremonies require `Authentication__Passkeys__RelyingPartyId` (the public domain, without scheme or port) and an explicit origin allowlist, for example `Authentication__Passkeys__Origins__0=https://backup.example.com`. Include each trusted browser origin with its exact scheme and port. Passkey operations answer `503 passkeys_not_configured` (the UI explains it and offers password sign-in) if either setting is absent; request headers never add trusted origins. A browser rejects a relying party ID that is an IP address, so a deployment reached only by IP cannot use passkeys.

### Artifact download sessions

`GET .../backup-artifacts/{id}/downloads/{sessionId}/content` starts the transfer (the session moves `Ready` → `Streaming` → `Completed`), so it is a GET with a side effect. That is accepted without a separate download ticket, because the session already is one: its id is `Guid.NewGuid()` (122 random bits, never guessable), the row is bound to tenant, artifact, creating user and channel (ordinary or support) and is served only to that user under the channel's authorization policy. The claim is a compare-and-set under a row lock, so one session serves its bytes once: a completed, failed, cancelled or interrupted session answers `409` and never resumes, and a session that is not started within 15 minutes is expired (`download_expired`). Refusals are bare `{ "error": code }` bodies without storage keys, paths or credentials.

The cross-site half rests on the browser session cookie: `__Host-BackupPlatform.Auth` is `Secure; HttpOnly; SameSite=Strict`, so a request started by a page of another *site* carries no cookie and answers `401` before any state changes. The API registers no CORS policy, and unsafe methods additionally need the `X-CSRF-TOKEN` header, which a foreign origin cannot read. SameSite is scoped to the site (scheme and registrable domain, ports ignored), so a page on a sibling origin of the same site (another port or subdomain) still sends the cookie; it can start a transfer only if it already knows the session id, and the `__Host-` prefix stops a sibling subdomain from planting its own cookie. Do not host untrusted pages on the same site as the API. `DownloadContentSecurityTests` pins the server side of this; `backup-frontend/scripts/download-security` proves the cross-site case in a real browser.

### Engine admission and SQL Server on Linux

A backup run is admitted only if the job's agent reported `<engine>.backup.full` (`mssql`, `postgres`, `file-system`) as Supported; otherwise the start answers `409 agent_engine_unsupported` and no run is created. A Windows agent always reports SQL Server. A **Linux agent reports SQL Server only with a valid `Mapped` staging area**: `Agent__Backup__Staging__Mapping=Mapped`, an existing, writable `AgentDirectory`, and a `ServerDirectory` (the same directory as the SQL Server process sees it) that differs from it. `SameHost` staging on Linux does not advertise SQL Server. This is capability only; the pre-check at the start of every SQL Server run still proves the login and that the server really sees the staging path (`server-unreachable`, `authentication-failed`, `staging-mapping-mismatch`, ...) and fails the run fast without an artifact.

### Capacity task routing and history

On-prem probes return HTTP 202 with `status: "Pending"` and a task identifier.
Task envelopes use `type: "capacity-probe"`. A Local connection targets its unique configured job
Agent, including jobs using the provider's default connection. Multiple distinct
job writers are ambiguous and unavailable. Without a job writer, exactly one
authorized compatible online Agent is required; an offline writer never falls
back to a different host. SFTP may use any authorized compatible online Agent.
Named Local volumes resolve only through the Agent's configured local roots.
SFTP private-network access requires the operator's narrow
`Agent:Backup:Sftp:AllowedPrivateNetworks` allowlist. An SFTP server without
usable statvfs falls back to the server's own `df -Pk` over an SSH exec channel
(same pinned host key); if that fails too it reports CapacityUnavailable. The
Agent never substitutes its own host filesystem's capacity.

SFTP login and host-key failures are reported apart, in the connection test and in a run. The client sends no credentials until the server's key matches the pinned `hostKeyFingerprint`. A key that does not match gives the test code `host_key_mismatch` and the run failure code `StorageHostKeyMismatch` (reason `storage-host-key-mismatch`); a server that refuses the user, password or key gives `authentication_failed` and `StorageAuthenticationFailed` (reason `storage-authentication-failed`). Neither is retried, and neither message carries a credential, the fingerprint or the library's exception text. `PermissionDenied` stays for a missing permission (for example on the remote directory). `AuthenticationFailed` is the database login only. An SFTP upload is written to a temporary `.partial` file and renamed on success; a `.partial` file can stay on the target when an upload is aborted while the server cannot reach it.

S3 and FTP expose no capacity or quota to the platform, so their probe and GET return
`status: "NotMeasurable"` immediately: nothing is queued to an Agent and no
snapshot is stored. SMB capacity is measured by an online Agent from the share's
file system (total, used and free bytes). Capacity whose total or used/free amount is unknown is
never evaluated as Available; it is CapacityUnavailable.

Capacity and health reads use the same current routing/liveness checks. Expired
or retry-exhausted tasks are unavailable immediately, without GET-side writes;
the periodic worker persists terminal task state. Capacity GET returns the latest
30 measurements, newest first, with `historyLimit: 30`. Snapshot, threshold audit,
notification condition/event, and outbox delivery commit atomically.
Snapshots older than 90 days are pruned in the same transaction as each new snapshot; a
connection's newest snapshot and its newest measured snapshot are always kept.


### Scheduled upload bandwidth

Tenant members and platform administrators manage weekly profiles through
`/api/tenants/{tenantId}/bandwidth-profiles` and assign them using the upload-bandwidth
`tenant/profile`, `agents/{agentId}/profile`, or `jobs/{jobId}/profile` routes.
The most specific assignment wins: job, then agent, then tenant. A static ceiling
is a hard cap that a profile never lifts. The selected profile's current window
value is combined with the static ceiling of the same scope by taking the lower
one (outside its windows the static ceiling alone applies, or no limit when there
is none), and the static ceilings of the other scopes stay in force. A zero window
pauses the transfer whatever the static ceilings are.

Job and agent ceilings cap one transfer and the agent they belong to; the tenant
ceiling (static, profile, or the lower of both) is an aggregate shared by all
concurrent uploads of the tenant across its agents, split by the slice mechanism
whichever scope the profile is on. An agent runs one backup attempt at a time and
one run writes its destinations one after another, so the agent ceiling is also
the aggregate of that agent's uploads; a test fails if destinations start to
upload in parallel.

Windows use the selected IANA time zone, include their start and exclude their
end. An end earlier than its start means the following day; equal endpoints
are invalid. Overlaps are rejected across midnight and the Saturday/Sunday
week boundary. Both occurrences of a repeated DST hour are evaluated, and a
skipped hour changes the limit at the actual clock jump. Agent upload-policy
refreshes are shortened to the next effective transition.

A profile holds at most 200 windows; a request with more is refused with 400.

A window's `bytesPerSecond: 0` explicitly pauses transfers; positive rates must
still meet the normal minimum, and zero is not valid for static ceilings.
The agent cancels active direct uploads when their policy enters a pause window;
lease responses also signal schedule pauses for all upload topologies. The
existing checkpoint and staged artifact are retained, completion records
`Paused` / `TimeRule`, and the attempt releases its lease. Resume is manual,
obtains a fresh lease, and pauses again without uploading if the window is
still active. Leaving a pause window does not automatically resume a run.

Operators pause and resume a run with `POST /api/tenants/{tenantId}/backup-runs/{runId}/pause` and `/resume`. Each
request writes a `backup_run.pause_requested` or `backup_run.resumed` audit event with the acting user
in the same transaction as the change.

## Run it

You need the .NET 10 SDK and PostgreSQL 18.

```bash
dotnet restore BackupPlatform.sln
dotnet build BackupPlatform.sln -c Release -p:ContinuousIntegrationBuild=true -warnaserror

dotnet tool restore
export BACKUP_PLATFORM_MIGRATION_CONNECTION_STRING='Host=localhost;Port=5432;Database=backup_platform;Username=<owning role>;Password=...'
export BACKUP_PLATFORM_CONNECTION_STRING='Host=localhost;Port=5432;Database=backup_platform;Username=<runtime role>;Password=...'
dotnet ef database update --context PlatformDbContext --project src/core/infrastructure
dotnet run --project src/hosts/api -- --bootstrap-user   # creates the first platform admin
dotnet run --project src/hosts/api
dotnet run --project src/hosts/agent
```

Package restore is locked: each project has a committed `packages.lock.json` (enabled in `Directory.Build.targets`, except for the Windows agent platform and RID-specific or self-contained publishes, which write their lock file under `obj/`). CI and the `Dockerfile` run `dotnet restore --locked-mode`, so a package version change must come with an updated lock file (a plain `dotnet restore` rewrites it). The Dockerfile base images are pinned by digest.

In the container image `docker-entrypoint.sh` runs the EF migration bundle (`/app/efbundle`) before the API, retrying up to 30 times two seconds apart when `BACKUP_PLATFORM_MIGRATION_CONNECTION_STRING` is set and the bundle exists. If it never succeeds the script exits with status 1 and does not start the API; `EFBUNDLE` points the script at another bundle (`DockerEntrypointTests` uses this). The API itself connects with `BACKUP_PLATFORM_CONNECTION_STRING` as the restricted runtime role and refuses to start when that role is a superuser, inherits BYPASSRLS or DDL rights, owns protected tables, or holds unexpected privileges. It also refuses to start when a mapped table is missing from the inventory or a protected table has row level security disabled, not forced, or without its expected read and write policy. The release archive's backend never migrates by itself, see `deploy/release/README-backend.txt`.

`--bootstrap-user` reads `BACKUP_PLATFORM_BOOTSTRAP_LOGIN`, `BACKUP_PLATFORM_BOOTSTRAP_EMAIL`, `BACKUP_PLATFORM_BOOTSTRAP_PASSWORD`, and `BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME`. It creates a platform administrator without tenant membership and refuses if one already exists. The password is the real sign-in password, must contain 12–1024 characters, and is never printed. Supply it through a protected environment or secret store, not command-line arguments. The .NET tools do not load dotenv files, so export variables or use a secret store.

The master key is created on the first use of the recovery file action under Platform settings, which also asks for the PlatformAdmin's current password, returns the encrypted recovery file with its recovery code once, and stores the private half encrypted in the secret store. Renewing makes a new file and code for the same key. See [DISASTER_RECOVERY.md](../DISASTER_RECOVERY.md#install-and-the-recovery-file).

Platform administrators manage accounts through `/api/platform/users`. Creation requires a username,
email, initial password and role; `UserAdmin` accounts also require at least one tenant ID, while
`PlatformAdmin` accounts cannot have memberships. Usernames and email addresses are case-insensitively
unique, and either can be used to sign in. Existing bootstrap credentials without an email can be
updated by a platform administrator. Account and membership changes are audited without passwords.

For the Google Drive test on the deployed instance, sign in as PlatformAdmin, create a customer workspace under Platform administration, and create a separate UserAdmin under Users with that workspace selected. Supply the initial password privately; do not put it in a command, issue, or log. Sign out, sign in as the new UserAdmin, change the initial password when prompted, and configure Google Drive in that workspace. Existing backups remain in their current workspace; grant the customer user membership in that workspace if those backups must remain accessible.

A PlatformAdmin can assign a temporary password (`POST /api/platform/users/{id}/temporary-password`), which ends the
user's sessions and forces a change at the next sign-in, and can disable or enable an account
(`POST /api/platform/users/{id}/disable|enable`). The last active PlatformAdmin cannot be disabled.

Email verification and self-service password reset are optional. They are available when the platform email
transport is saved and enabled and `Notifications:PublicBaseUrl` is set; the links in these messages point to
`{PublicBaseUrl}/verify-email` and `{PublicBaseUrl}/reset-password`, so that URL must serve the frontend. Without
them the platform runs normally, `GET /api/auth/email-recovery` answers `{ "available": false }` and recovery goes
through a temporary password. Security events on an account always create an in-app notification and, for a verified
address, an email.

Download attempts are listed at `GET /api/platform/download-attempts` (PlatformAdmin) and
`GET /api/tenants/{tenantId}/backup-shares/download-attempts` (UserAdmin) with the shared list query above (`search` matches backup file, user, tenant and result; `sort` is one of `startedAt` (default, newest first), `endedAt`, `artifact`, `user`, `tenant`, `result`, `bytes`) and the filters `shareId`, `artifactId`, `userId` and `result` (the platform route also `tenantId`). Audit and share history retention is read
and changed at `GET`/`PUT /api/platform/settings/audit-retention` (`{ "retentionDays": 365 }`, default 365) and pruned
hourly; active shares and running downloads are never pruned. The security model is described in
[SECURITY.md](../SECURITY.md).

To enroll an agent, see [Agents](../README.md#agents) in the root README.

The `Dockerfile` builds the API image. The image runs as the non-root `app` user (uid 1654) and has a `HEALTHCHECK` that requests `/health/live` on port 5000; `/health/ready` is the traffic and deploy gate. `/app/dp-keys` belongs to `app`; a volume created by an older root-run image keeps root ownership and must be fixed once, for example `docker run --rm -u 0 -v <volume>:/v alpine chown -R 1654:1654 /v`. `docker-compose.yml` in the repository root starts it with PostgreSQL and the frontend (nginx, TLS); the one-time first-admin step is `docker compose run --build --rm bootstrap` (see the [root README](../README.md#quick-start)).

### Data Protection key ring encryption

The key ring (`Secrets__DataProtection__KeysDirectory`) protects stored storage credentials, so it is encrypted at rest with a certificate (`ProtectKeysWithCertificate`). In `Production` the API creates `data-protection.pfx` and `data-protection-password.txt` in that directory on first start when no certificate is supplied. Existing keys or stored secrets with a missing, damaged or half-written certificate stop the start with a clear message; nothing is regenerated.

| Setting | Meaning |
|---|---|
| `Secrets__DataProtection__CertificatePath` | Optional supplied PKCS#12 (`.pfx`) file, a path inside the container such as `/app/dp-keys/supplied.pfx`. When set it wins and nothing is generated. |
| `Secrets__DataProtection__CertificatePassword` | Password of the supplied file, if it has one. |
| `Secrets__DataProtection__PreviousCertificatePaths__0` | Old certificate(s), used only to read keys during rotation. |

Back up the whole key directory: the key ring, the certificate and its password. A generated certificate next to its keys protects a stolen database but not a stolen server. On the first start every `key-*.xml` that still holds its master key in clear text is rewrapped in place (one time; encrypted files are skipped). Without the certificate the ring, and every credential sealed by it, is unreadable. Key ids do not change, so existing sessions and sealed credentials keep working; the restart itself is the only interruption.

Rotation: mount the new certificate, set it as `CertificatePath` and move the old one to `PreviousCertificatePaths__0`. Keys already wrapped with the old certificate keep working; new keys use the new one. Drop the old certificate only after every key has been replaced (default key lifetime is 90 days).


### Email notifications

Email notifications stay off until three things are set. `Notifications:PublicBaseUrl` (environment `Notifications__PublicBaseUrl`) is the absolute http(s) URL recipients reach the API at; confirmation and unsubscribe links are built from it, and without it the policy reports `transports.email.available=false`, channel tests answer `409 transport_not_configured` and deliveries fail with `public_url_not_configured`. The platform email transport (SMTP host, port, security, sender and optional login) must be saved by a PlatformAdmin under `/platform/notification-transports`; credentials require TLS (plain SMTP is accepted only without them). `Notifications:AllowedPrivateNetworks` (array of CIDR ranges, for example `Notifications__AllowedPrivateNetworks__0=192.168.0.0/16`) is needed whenever the SMTP relay or a webhook/SMS target sits on a private, loopback or link-local address: such addresses are refused with `network_denied` before any connection, and the list is empty by default.

The alert language is one setting in the tenant's notification policy: `language` is `turkish` (default) or `english` and applies to every alert to that tenant (mail, SMS and the test message). Platform alerts to the platform administrator stay Turkish; account mail keeps its own language rule.

Platform administrators can list failed deliveries at `GET /api/platform/notifications/deliveries/failed` and retry one with `POST /api/platform/notifications/deliveries/{id}/retry`. Notification history retention is independent of audit retention; `GET` and `PUT /api/platform/notifications/history-retention` read or update `{ "retentionDays": 90 }` (1–36500 days, default 90). Pruning runs hourly and preserves events with pending or in-progress deliveries.

The `backup_stale` warning uses the same freshness rule as the panel: a scheduled job is stale once the first scheduled occurrence after its last successful backup, or after job creation when it has never succeeded, is more than 24 hours in the past. Queued, running, paused, failed and other non-successful runs do not clear it; only a later successful backup resolves the warning and sends the recovery notification. Editing the schedule's backup time reanchors its effective time, and editing or disabling the schedule retires the old warning silently without a recovery notification. User-addressed events are written with `UserNotificationWriter.RecordAsync` in the business transaction. The inbox infrastructure does not itself produce events; future business event producers must invoke the writer in their deciding transaction. Users list their inbox at `GET /api/notifications/in-app` and mark an item read with `POST /api/notifications/in-app/{id}/read`. The browser hub at `/hubs/notifications` uses PostgreSQL notifications as hints and reconciles against the database. External channel delivery remains at-least-once: a transport can accept a message before a worker crashes, so a retry can send it again. Lease fencing prevents stale database updates, but cannot stop an already-running external send after the lease expires.

### Feature flags

A feature that can be switched off is one line in `Features` (`src/core/contracts/Flags/FeatureFlags.cs`, shared by the API and the agent) with its default. The operator overrides it with configuration `Features:{key}` (environment `Features__{key}=true|false`). A disabled feature's routes are not registered (404), handlers on shared routes ask `FeatureFlags.IsEnabled`, and the UI reads every flag once at startup from the anonymous `GET /api/features`.

| Key | Default | Off means |
|---|---|---|
| `sms` | off | SMS transport, secrets and channels are hidden or rejected; queued deliveries wait until re-enabled |
| `windowsVss` | off | agent-side: the agent refuses to start with a file source whose `SnapshotKind` is `Vss` (set `Features__windowsVss=true` in the agent's environment). Windows VSS uses the native requester API and needs `NT SERVICE\BackupAgent` in Backup Operators (`install.ps1 -BinaryDirectory .\bin -EnableVss`, see `deploy/release/README-agent-windows.txt`); a missing membership is reported as `PermissionDenied`, other snapshot errors as `SnapshotFailed` / `InvalidConfiguration`, never as `StagingInvalid` |
| `replicaRepair` | **on** | policy exception so multi-destination repair keeps working; off removes the manual repair routes and stops automatic repair |

Disabling SMS retains existing resources; re-enabling it permits queued deliveries to resume. SMB is always available and has no feature flag.

## 3-2-1 and protected external storage

The existing tenant storage-connection APIs and connection wizard support `s3`
and `smb`; credentials use the same encrypted secret store, write-only secret
rotation API and tenant authorization as other connections. A referenced
connection cannot change its endpoint/bucket/share or lose its credentials.
Disabling a connection prevents new admissions, not retention or existing reads.

Enable `configuration.enforceThreeTwoOne`, set `sourceSite`, and require at least
three verified replicas. Connections accept optional `site` and `mediaClass`
(`disk`, `object-storage`, or `tape`). Site labels are operator-supplied physical
failure domains, not inferred from a hostname or ownership. Defaults are disk
for Local/Central/SFTP/SMB/FTP and object-storage for S3/Drive. A remote site counts
only when a stored replica independently passes checksum read-back verification.
Same-site, deleted or failed copies do not satisfy the off-site requirement; a
successful connection probe alone never establishes compliance. Site/media facts are snapshotted at run
admission; changing a connection never rewrites an old run's compliance.
Policy failure keeps every successfully verified copy available and accounted
for while reporting the run failed.

For hard storage limits, admission reserves an estimate from the previous artifact.
After staging and hashing, the agent requests an atomic adjustment for the actual
artifact and its counted destinations before writing to any destination. If the
remaining capacity is insufficient, the run fails without writing a destination;
concurrent runs cannot reserve the same capacity.

S3 configuration requires an HTTPS `endpoint` (origin only), `bucket`, and
signing `region`. Secrets are `accessKey`, `secretKey`, and optional
`sessionToken`. Transfers go directly from the agent to the S3-compatible
service using AWS Signature V4, multipart upload and conditional publication;
the backend records a quota-bounded upload intent before bytes move. Each part
is staged privately on the executing host and checked with Content-MD5; the
complete input SHA-256/size is validated before publication, then the published
object is read back for independent verification. Failed uploads abort their
multipart session. Give credentials access only to the intended bucket and
`tenants/{tenantId:N}/connections/{connectionId:N}/` prefix.

S3 traffic that leaves the API process, including connection tests, downloads,
retention deletes, verification and repair, goes through an address rule. The
endpoint host is resolved once and every answer must be public; loopback, private,
link-local, carrier-grade NAT, multicast and reserved addresses are refused,
including encoded IPv6 variants. Connections use the checked address, and
redirects and environment proxies are not followed. A refused connection test
returns `failed` / `network_denied` regardless of port state. Ask the platform
operator to configure `Backups:S3:AllowedPrivateNetworks` with the required CIDR
range, for example `Backups__S3__AllowedPrivateNetworks__0=192.168.0.0/16`.
The allowlist is empty by default. Agent uploads do not make API-managed
downloads, retention deletes or repairs reachable from the platform.
The connect step ends after `Backups:S3:ConnectionTimeoutSeconds` (default 10)
and a connection test after 30 seconds, each with a `timeout` code.

For WORM, create a versioned bucket with Object Lock enabled, set
`objectLockMode` to `COMPLIANCE` or `GOVERNANCE`, and `retentionDays` to 1–36500.
The provider verifies bucket protection and the service's returned object
retention; it never sends a governance-bypass header. Deletion addresses the
actual version and refuses unexpired retention/legal hold rather than hiding
the object behind a delete marker. Existing service-side retention survives
credential rotation and later connection changes. Credentials need bucket
access, multipart upload/abort, object read/delete-version and retention/legal
hold read permissions, plus PutObjectRetention when protection is enabled.
S3 connection tests authenticate bucket access and protection without creating
an unaccounted locked probe; the UI distinguishes this from a write/delete test.
Configure the bucket's incomplete-multipart lifecycle rule as crash cleanup.

SMB configuration is `host`, `share`, optional `folder` (default `/backup-platform`)
and `username`; secret fields are `password` and optional `domain`. Windows and
Linux use the same managed SMB client (SMBLibrary, LGPL-3.0, linked dynamically;
see `src/providers/storage/smb/THIRD-PARTY-NOTICES.txt`) over TCP 445 with NTLMv2 and SMB 2.1 to 3.1.1;
no mount privilege, `cifs-utils` or Windows logon session is used. SMB 1 is never
used. Every session requires signing and guest sessions are refused; SMB 3
encryption (AES-128-CCM) is used whenever
the server offers or requires it; a server without encryption is
accepted. Kerberos-only servers, servers that allow only AES-GCM, and DFS paths
are not supported on either system; a share that refuses for such a reason
reports `unsupported_security` (backup, restore and repair code
`StorageUnsupportedSecurity`) instead of a rejected credential. Content is
written to a hidden `.partial` file, validated and renamed (atomic publish); a
`.partial` file can stay on the share when an upload is aborted while the server
cannot reach the share; reparse points are never followed; each operation opens its own session and a
read stream keeps its session until closed. Failures are distinguishable:
rejected credentials, missing share, access refused, unreachable server, and
unsupported sign-in or encryption method. Writes are verified by read-back. The
backend tests SMB connections with a write, verify and delete probe and lists
folders through the same connection; private networks need the operator's
`Backups:Smb:AllowedPrivateNetworks` allowlist (empty by default). Agents allow
private networks by default and accept `Agent:Backup:Smb:AllowedPrivateNetworks`.
When the backend network policy refuses the address, the connection test reports
`agent_side_storage` and the agent authenticates the share during the backup.
The managed client waits 60 seconds for each response and moves 1 MiB blocks, so
an upload or a read-back slower than about 140 kbit/s per transfer cannot finish
and starts again from the beginning on every retry.

SMB access is issued only while the run lease is valid. The response carries
the share, a run-scoped path (never the connection root), the username, the
password, an expiry no longer than the remaining lease, and no-store; every
issuance is audited with the run, agent, destination and expiry and without the
secret. SMB servers cannot mint scoped capabilities and the platform cannot end
an authenticated session, so an issued password can stay usable until the
server ends the session. The server's permissions and session handling are the
real boundary, not the response expiry. A dedicated account with write access
only to the backup folder is recommended, not required. Server permissions and
session behavior are exercised only in the manual Windows-share lab
(`docs/e2e/PLAN.md`), not in CI.

FTP configuration is `host`, optional `port` (default `21`), `username`, optional
`folder` (default `/backup-platform`), `encryption` (`ftps` or `none`) and an
optional `certificateFingerprint`; the only secret field is `password`. FTPS is
explicit TLS on both the control and data connections and never falls back to
plain FTP; plain FTP is offered with a visible warning. A filled fingerprint pins
exactly that SHA-256 certificate; an empty one requires a system-trusted
certificate whose host name matches. The FTP client is FluentFTP (MIT, see
`src/providers/storage/ftp/THIRD-PARTY-NOTICES.txt`), uses passive mode only and
ignores the server's advertised data-connection address in favour of the already
checked control host. CR, LF and NUL are refused in user names, passwords,
folders and file names; connection tests, backups, restores, downloads, repairs
and deletions report certificate, TLS-not-offered, missing-folder, authentication
and session-reuse failures as distinct codes. FTPS servers that require TLS
session reuse on the data connection accept the upload when `host` is a host
name; a host entered as an IP address can still be refused with its own message
telling the user to enter the host name instead. Private networks need `Backups:Ftp:AllowedPrivateNetworks` on the API
(empty by default) and accept `Agent:Backup:Ftp:AllowedPrivateNetworks` on
agents, which allow private networks by default. Capacity is not measurable.
Connection tests and folder browsing use the same provider; changing host, port
or folder is refused while backups reference the connection, and a changed
fingerprint is live-tested before it is saved.

## Agent Auto-Update and Deployment

Signed self-update is supported for `linux-x64`, `linux-arm64`, and `win-x64` using ECDsa P-256 release metadata (`AgentUpdateManifest`). Packages are streamed bounded to disk without whole-memory buffering, pinned against operator public keys, and extracted only after exact length and digest match. Untrusted archive entries (path traversal, symlinks/hardlinks, duplicates, unsafe POSIX modes, ZIP64/multi-volume structures, and decompression bombs) fail before publication. Releases never ship or overwrite configuration or identity files.

Agent packages use plain `0.minor.patch` versions, the same scheme as the app; the agents the server builds into its image are `0.0.0` and take the newest published release after enrollment. An agent only moves to a strictly higher version.

Updates are deferred whenever active work is queued or executing (backup, restore, download, cleanup, deletion, or probe); active jobs are never interrupted.

Release CI and the API image build require the repository variable `AGENT_UPDATE_TRUSTED_KEYS`, a JSON object mapping key IDs to independently verified ECDSA P-256 public PEM keys. They embed these public keys in each agent and its installer, including the packages the server offers at `/api/agent-dist`; never place a private key in this variable. A nonempty `TrustedKeys` setting overrides the embedded keys and is preserved on reinstall. Existing installations with no embedded or configured key must have the verified public key provisioned before they can accept an update. An empty key list is not a trust-all setting.

Update deferrals report fixed reason codes: `untrusted_key` means the signing key ID is not trusted, `invalid_trust_key` means a configured public key is malformed, `invalid_signature` means the signed manifest failed verification, `package_size` and `package_hash` identify package integrity failures, and `unsafe_archive` means extraction was refused. Check the signing key, package and release workflow before publishing again; these codes contain no path or provider message.

### Linux (systemd)
- Installer: `deploy/linux/install-agent.sh` is the only one (online one-liner or local build, see [`scripts/README.md`](../scripts/README.md)); archives exist for `linux-x64` and `linux-arm64`, there are no deb/rpm packages.
- Executable: `/opt/backup-platform-agent/supervisor/BackupPlatform.Agent.Host --supervise-update /etc/backup-platform-agent/update-settings.json`
- Service account: unprivileged `backup-agent:backup-agent` with `Restart=always`
- Releases: `/opt/backup-platform-agent/releases/{version}`
- Active pointer: atomic symlink `/opt/backup-platform-agent/current -> releases/{version}`
- Supervisor: tracks child startup lifecycle. If an unacknowledged release crashes or fails to signal readiness within 60 seconds, the supervisor atomically rolls `/opt/backup-platform-agent/current` back to `.previous` and kills failed child instances.

### Windows (Windows Service)
- Service: `BackupAgent` running as `NT SERVICE\BackupAgent` with `start= delayed-auto`
- Executable ACL: protected read/execute (`(OI)(CI)RX`) owned by Administrators/SYSTEM; the service account never has write permissions to its executable or binaries.
- Privileged Helper: fixed Scheduled Task `BackupAgentUpdate` running as `SYSTEM` pointing strictly to the original protected binary `BackupPlatform.Agent.Host.exe --apply-update "<settingsPath>"`. The service account holds `GRGX` permissions (can trigger via `schtasks /Run /TN BackupAgentUpdate`, but cannot edit or replace the action).
- Staging & Rollback: downloads stage into protected `%ProgramData%\BackupAgent.updates`. The helper revalidates package digest and signature before extraction, stages into `releases\{version}`, waits for old host clean termination via lease lock, updates `binPath`, starts the updated service, and monitors the startup health acknowledgement. If startup fails or times out, the helper rolls back `binPath` to the previous release executable and restarts the service.

## PostgreSQL restore privileges

NewDatabase restores use a superuser to preserve archive ownership, grants, tablespaces and database-level settings. A login with CREATEDB but without superuser privileges instead restores objects under its own ownership without archive grants or tablespaces or database-level settings. PostgreSQL default privileges apply and may allow different access; review them before restoring. Extensions that require superuser privileges cannot be restored with this login. ReplaceExistingDatabase still requires a superuser. Restore only trusted archives because their SQL executes with the restore login's privileges.

## Tests

Run from this directory.

| Suite | Command | Needs |
|---|---|---|
| Unit | `dotnet test tests/unit-tests -c Release` | nothing |
| Architecture | `dotnet test tests/architecture-tests -c Release` | nothing |
| Agent | `dotnet test tests/agent-tests -c Release` | nothing |
| PostgreSQL integration | `dotnet test tests/integration-tests -c Release --filter "FullyQualifiedName!~MsSql&FullyQualifiedName!~BackupPipelineSmoke&FullyQualifiedName!~StorageCapacityAgentHostSmokeTests" -- xUnit.MaxParallelThreads=4` | Docker and current/older client tools; see scripts README |
| MSSQL integration | `dotnet test tests/integration-tests -c Release --filter "FullyQualifiedName~IntegrationTests.MsSql\|FullyQualifiedName~BackupPipelineSmoke"` | Docker |
| Windows | `dotnet test tests/windows-tests -c Release` | Windows host |

**Frozen features' tests.** Tests of Windows VSS carry `[Trait("Category", "Frozen")]` and are left out of every `dotnet test` run: `Directory.Build.props` points all test projects at `tests/default.runsettings` (`Category!=Frozen`), and a `--filter` you pass replaces that filter. Run them on demand with `scripts/integration/run-frozen-tests.sh`, or per project with `dotnet test tests/unit-tests -p:IncludeFrozenTests=true --filter "Category=Frozen"` (the Windows VSS test: `tests/windows-tests`, on Windows). Replica repair stays on by default, so its tests are not frozen. A new test of a frozen feature takes the same trait.

The integration fixtures start their own PostgreSQL 18 Alpine, SQL Server 2025 (plus a second one for the cross-instance restore row) and SFTP (`atmoz/sftp`) containers with Testcontainers, and the real-Agent.Host smokes publish the agent from this repository once per test run (`dotnet publish` without the Go direct-download helper, which these tests never use). Samba (`dockurr/samba`) runs in its own network without published ports and with mandatory SMB signing for the SMB integration tests. Docker and the .NET SDK are the only prerequisites; no variable has to be set.

Each test process uses a separate Docker bridge network for those servers. The Testcontainers reaper removes it after the run when the reaper starts successfully. Docker's default address pool must have room for one network per concurrent test process, and the default bridge must have room for the reaper.

To run the real-agent tests against your own disposable SQL Server instead, set `BACKUP_PLATFORM_TEST_MSSQL_HOST`, `_PORT`, `_USER`, `_PASSWORD`, `_STAGING_SERVER_DIR` and `_STAGING_AGENT_DIR` together (the login must be sysadmin; SQL Server must write the staging directory and the agent must read and delete the same files through the agent-side path; these tests create and drop databases). The cross-instance restore row then also needs `BACKUP_PLATFORM_TEST_MSSQL_RESTORE_TARGET_PORT`, a second instance on the same host with the same login and staging mount. `BACKUP_PLATFORM_TEST_AGENT_HOST_PATH` points at an already published host instead of publishing one. For your own SFTP server set `BACKUP_PLATFORM_TEST_SFTP_HOST`, `_PORT`, `_USER`, `_PASSWORD` and `_FINGERPRINT` (`SHA256:` host key), and optionally `_BASE_DIR` (default `/upload`) and `_PRIVATE_KEY_FILE`.

On Linux, from the repository root, `scripts/database/with-disposable-databases.sh --restore -- ./scripts/integration/run-mssql-tests.sh --provider --agent --restore` provisions disposable servers through the variables above; see the scripts README for image prerequisites. A Docker host-port collision during Testcontainers startup is an environment bind failure, not a SQL authentication failure; the fixtures start each server again with a fresh container up to eight times before failing, so a failure that survives that points at a process or container occupying the reported host port. A SQL Server deadlock victim (error 1205) in fixture DDL is rerun the same way.

Other integration test variables:
- `BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY`: absolute directory containing runnable PostgreSQL 18 `pg_dump` and `pg_restore`; if unset, the process `PATH` is searched.
- `BACKUP_PLATFORM_TEST_POSTGRES_OLD_TOOLS_DIRECTORY`: required absolute directory containing older `pg_dump` and `pg_restore` for compatibility-refusal tests (PostgreSQL 16 clients work against the test server).
- Limit collection parallelism on high-core hosts to avoid exhausting the database connection limit.

CI runs the unit, architecture and a fast subset of the agent tests in the Backend job, and pull requests run affected integration slices in guarded parts; the nightly workflow runs the complete integration suite in six parts. Windows tests run only through the manual `windows.yml`. For the helper scripts that start disposable databases and run the integration suites, see [scripts/README.md](../scripts/README.md).

## Windows file permissions

File-system manifests store each regular file and directory's effective Windows
DACL. The Windows platform adapter freezes inherited rules into a protected DACL,
so restoring under a more permissive parent does not grant extra access. Files
receive their ACL inside private restore staging before installation; newly
created directories receive theirs after their children are installed. Existing
destination directories keep their current ACL rather than changing permissions
on unrelated contents.

The agent account must be able to read source ACLs and install the restored
objects. Ownership and privileged SACL/audit settings are not changed. Windows
ACL manifests require the Windows adapter to restore; another platform rejects
them before replacing selected files instead of silently discarding access
restrictions. Unix permission bits continue to use the native Unix path.

ACL regressions are covered by the platform-safe file-provider unit tests and
`WindowsFilePermissionsTests` in the Windows suite; the latter requires Windows
and exercises real inherited allow/deny rules against a broader restore parent.

## Retained transfer cleanup and S3 recovery

Paused transfers retain a durable local journal and pins for the exact staged
artifact. The normal staging sweep asks the authenticated backend whether that
tenant/agent's attempt is terminal before releasing those pins. Paused, queued
for resume, actively held, unknown, and unreachable attempts remain protected.
After cancellation or another terminal outcome, the next successful sweep
releases the journal and applies the usual staging minimum-age cleanup.
Keep staging cleanup enabled to reclaim cancelled retained transfers.

Local volumes (the default store and every `Agent:Backup:LocalStorage:Volumes` entry) keep a checkpointed `.partial`
upload only while its attempt can still resume. A cancelled or failed destination removes its own retained file
immediately; the file is identified by the destination key and the checkpoint's temporary name, never by a pattern
over the directory. If the agent is killed, the same staging sweep removes a leftover `.{name}.{hex}.partial` once it
is older than the staging minimum age, nobody has it open, its key names an attempt of this agent in the managed
layout, and the backend reports that attempt terminal. Paused, queued and unknown attempts keep their partial file.
For Local and Central storage on Unix, fail-if-exists publication requires filesystem support for atomic no-replace rename or hard links. If neither is available, the upload fails instead of replacing an existing backup; use a compatible volume.

S3 resumes verify every checkpointed part across all `ListParts` pages.
Temporary service failures (HTTP 500/502/503/504/429), request timeouts, and
response-body disconnects enter the same checkpoint-based network recovery
path as connection failures; checksum mismatches remain terminal integrity
errors rather than being retried as network faults.

## Upload stall detection

A storage that accepts connections but never answers raises no error of its own.
Every upload attempt therefore has a no-progress timer: bytes read from the
artifact or reported by the provider re-arm it, and when it fires the transfer
pauses as `PausedByNetworkError` (resumable, checkpoint kept). The default is two
minutes; set `Agent__Backup__UploadStallTimeout` (for example `00:05:00`) to
allow links that need longer for one storage chunk (one S3 part of at least
8 MiB). The run's own destination timeout (6 hours) still bounds the whole copy.

File backup admission and task claiming both require the agent to advertise
`file-system.backup.full`; unsupported agents cannot receive a file-system job.
S3 connection tests fail closed if the provider cannot authenticate bucket access;
an access check never claims that backup bytes or retention have been verified.

## File-source configuration

Configure agent-local roots, for example
`Agent__Backup__FileSources__documents__RootDirectory=/srv/documents`.

With no `FileSources`, the picker browses the whole computer: `/` on Linux and
every ready fixed or removable drive on Windows, minus a fixed list of system
and sensitive paths: on Linux `/proc`, `/sys`, `/dev`, `/run`, `/tmp`,
`/var/tmp`, `/lost+found`, the agent's own directories
(`/etc/backup-platform-agent*`, `/opt/backup-platform-agent*`,
`/var/lib/backup-platform-agent*`), active swap files and the configured disk
folder; on Windows the Windows, Program Files, Program Files (x86), ProgramData
and Recovery trees, `$Recycle.Bin`, `System Volume Information`, the paging
files and the agent's own directories. Narrow that default at install time with repeated
`--file-roots DIR` (Linux installer) or `-FileRoots DIR` (Windows installer); the values
are stored as `Agent__Backup__BrowseRoots__0=DIR`.

The customer never types the `documents` reference. In the job wizard the
customer picks a configured root, then browses it like a file manager: folders
open one level at a time with a breadcrumb trail, the current level can be
searched by name, and several folders and single files can be ticked in one
job. Each row shows the name, its kind (folder, file or link) and, for files,
its size. The selection is stored as the root reference plus root-relative
paths, never an arbitrary host path, and the full root path is never shown.
The backend re-validates every path and entry, the agent lists one directory level
at a time (folders first), refuses traversal and absolute paths, and shows a
symbolic link without ever entering it. An invalid entry (a bad name, a relative
root, an unknown snapshot kind, or a snapshot whose feature is off) is logged
and skipped at startup; it never stops the agent or its database backups.
Include/exclude wildcards and symlink Skip/Preserve apply to
that selection. Optional root settings are `SnapshotKind`, `SnapshotSource` and
`ExcludedPaths`; Windows VSS snapshot sources require the native tools and
privileges described in [deploy/release/README-agent-windows.txt](deploy/release/README-agent-windows.txt).
Without a snapshot, locked, unreadable, or changing files fail the backup rather
than silently producing an incomplete artifact.

File restore writes a new folder under the agent's ready restore folder and
never overwrites an existing file. The wizard requires a successful precheck;
replacing an existing database requires explicit confirmation. Selected files
are manifest/checksum-verified before publication; changing the selection or
destination invalidates precheck.
Preserved symlinks must have confined relative targets without intermediate
symlink components. Link chains are rejected rather than resolved, including
chains planned by the selected manifest and paths hidden by `.`/`..` normalization.
All selected links are checked before any file is restored.

## Sealed audit

Enable new audit signatures with `Audit:SigningKeyPemPath` (absolute path to an
operator-provisioned ECDSA P-256 private key) and `Audit:SigningKeyId`. Keep the key
outside the database and repository. Retain previous public PEM keys under
`Audit:VerificationKeys:{keyId}` when rotating; never reuse a key ID for a
different key. Without a signing key, records are explicitly unsealed.

Platform administrators can inspect `/api/platform/audit/integrity`, with
optional `after` and `limit` (1–1000), to distinguish Verified, Invalid,
UnknownKey and Unsealed records. Per-record signatures detect changed payloads,
not deletion of whole records; export records and public keys to independently
controlled storage for deletion-resistant audit retention.

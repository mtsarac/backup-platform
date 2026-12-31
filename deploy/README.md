# Deploying

This is the single deployment and configuration guide. Run commands from the repository root.

## Target and limits

* Scale target: 100 customers, about 1,000 computers and 50 TB. One API instance serves this release; do not start a second one.
* Self-hosted on premises or with another hosting provider. Central storage uses local disks and folders, never a cloud object store.
* Upload and move reservations and the in-memory area catalog are per process and are lost on a restart. The area catalog rows, workspace bindings, move fences, move progress, alert conditions and delivery records are durable in PostgreSQL. A second replica would need shared reservations, shared catalog invalidation and shared fencing; none of those exist.
* One API container and one PostgreSQL container. There is no Prometheus, Grafana or collector container.
* Not measured: load at 100 customers, 1,000 computers and 50 TB; first-backup timing; accessibility measurements on a deployed host; S3 capacity.
  * SMB is covered by the CI Samba integration tests; a Windows 11 share with a linux-x64 agent and synthetic files of up to 96 MiB is recorded separately ([record](../docs/e2e/results/smb-windows-vm-share.md)).
  * SMB fencing covers only the issuance of new credentials; a credential already issued keeps working until the account is changed on the SMB server, and the stated expiry is advice to the agent that the server does not enforce ([access record](../docs/e2e/results/smb-windows-vm-share-access.md)).
  * Linux arm64 agent self-update was exercised on nexus-pi with signed test versions ([record](../docs/e2e/results/linux-arm64-agent-update.md), [scenario](../docs/e2e/PLAN.md#linux-arm64-agent-self-update-on-nexus-pi-d-19)).

## Prepare the host

1. Install Docker Engine and the Compose plugin.

   * Open the HTTPS port (443 in production), the HTTP redirect port if used, and the PostgreSQL port only on the trusted management network.
   * Plan the proxy trust: `Authentication__TrustedProxies` must be the fixed Traefik address on `traefik-net` (`172.30.0.10` in the example below), so the API trusts `X-Forwarded-For`, `X-Forwarded-Proto` and the forwarded agent certificate only from that container; see step 3.

2. Set `DATA_DIR` and `$DC`, then create the host directories before the first start.

   * Example `DATA_DIR`: `/srv/backup-platform-data`. `$DC` selects the compose file; this guide uses the Traefik compose. For nginx use `DC="docker compose -f deploy/docker-compose.prod.yml --env-file .env.prod"`.
   * `DATA_DIR` and the directories below belong to the Traefik compose. The nginx compose keeps PostgreSQL, Data Protection, agent CA and agent update data in named Docker volumes, so skip the `DATA_DIR` directories for nginx.
   * The API image runs as the non-root `app` user (UID 1654) and PostgreSQL as `postgres` (UID 70 in `postgres:18-alpine`).
   * Run steps 2 to 4 as root (`sudo -s`); the compose commands then use the same root-owned `.env`.

```bash
DATA_DIR=/srv/backup-platform-data
DC="docker compose -f deploy/docker-compose.traefik.yml --env-file .env"
umask 077
install -d -m 0700 "$DATA_DIR"
install -d -m 0700 -o 1654 -g 1654 "$DATA_DIR"/dp-keys "$DATA_DIR"/agent-ca "$DATA_DIR"/agent-updates
install -d -m 0755 -o 70 -g 70 "$DATA_DIR"/postgres
```

3. Create a private environment file and the Traefik dynamic file.

   * Generate every password with `openssl rand`; never type secrets or put them in shell history:

```bash
umask 077
cat > .env <<EOF
IMAGE_TAG=replace-with-commit-sha
DATA_DIR=$DATA_DIR
PUBLIC_HOST=backup.example.com
TRUSTED_PROXIES=172.30.0.10
POSTGRES_PASSWORD=$(openssl rand -hex 32)
POSTGRES_OWNER_PASSWORD=$(openssl rand -hex 32)
POSTGRES_RUNTIME_PASSWORD=$(openssl rand -hex 32)
EOF
chmod 600 .env
set -a; . ./.env; set +a
```

   * Replace `IMAGE_TAG` with a commit SHA built by the Images workflow and `PUBLIC_HOST` with the public DNS name.
   * nginx (`deploy/docker-compose.prod.yml` with `.env.prod`) needs `IMAGE_TAG`, `POSTGRES_PASSWORD`, `POSTGRES_OWNER_PASSWORD`, `POSTGRES_RUNTIME_PASSWORD`, `PUBLIC_HOST`, `TLS_CERT_FILE` and `TLS_KEY_FILE`. Traefik (`deploy/docker-compose.traefik.yml` with `.env`) additionally needs `DATA_DIR` and `TRUSTED_PROXIES`.
   * `DATA_PROTECTION_CERT_FILE`, `DATA_PROTECTION_CERT_PASSWORD`, `AGENT_MTLS_ISSUER_PFX_PATH` and `AGENT_MTLS_ISSUER_PASSWORD` are optional. Without them the API creates the Data Protection certificate in `dp-keys` and the agent mTLS issuer in `agent-ca` on first start. `DATA_PROTECTION_CERT_FILE` and `AGENT_MTLS_ISSUER_PFX_PATH` are paths inside the API container, for example `/app/dp-keys/supplied.pfx` or `/app/agent-ca/supplied.pfx`; place the file in that mounted folder or add a matching bind mount to the api service.
   * `websecure` is Traefik's HTTPS entrypoint on port 443 in the operator's static config. Its public certificate comes from the operator's resolver or a supplied certificate, never from the API.
   * Never add BasicAuth or a login in front of these routers: agents authenticate with their client certificate and share links are anonymous. HSTS, `X-Content-Type-Options` and `Referrer-Policy` are sent by the frontend nginx (`backup-frontend/snippets/security-headers.conf`, included by both nginx configs). With Traefik serving the frontend directly, add a headers middleware in the operator's dynamic config if those headers are wanted.
   * Pin Traefik's container to a fixed address on the external `traefik-net` network (example subnet `172.30.0.0/24`, Traefik `172.30.0.10`) in the operator's Traefik compose, and set `TRUSTED_PROXIES` to that exact address, never to a CIDR of the shared network:

   ```yaml
   services:
     traefik:
       networks:
         traefik-net:
          ipv4_address: 172.30.0.10
   networks:
     traefik-net:
       external: true
   ```

   * Add a dynamic file under Traefik's watched dynamic directory (for example `/etc/traefik/dynamic/backup-platform.yml`) for Traefik v3:

   ```yaml
   tls:
     options:
       backup-mtls:
         clientAuth:
           clientAuthType: RequestClientCert
   ```

   * `RequestClientCert` requests without requiring a client certificate, so browsers and anonymous share links pass while enrolled agents present theirs; the API validates agent certificates against the issuer and requires them on agent routes. Traefik watches the dynamic directory and loads the file without a restart.
   * With a wrong or stale `TRUSTED_PROXIES`, the API drops the forwarded agent certificate and enrolled agents stop connecting, every client appears to come from Traefik so login and agent rate limits share one bucket and sessions and audit show the proxy, and `X-Forwarded-Proto` is ignored so the API sees plain http.
   * If that stale address is later held by another container on `traefik-net`, it can send `X-Forwarded-For`, `X-Forwarded-Proto` and an agent's public certificate in `X-Forwarded-Tls-Client-Cert` with no private key and authenticate as that agent.

   * Google Drive OAuth uses `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` and `GOOGLE_REDIRECT_URI`. Passkey relying-party ID and origin come from `PUBLIC_HOST`.

4. TLS certificates. The public HTTPS certificate for clients belongs to nginx or Traefik, not to the API; the stack never creates it. The API only observes the certificate the proxy presents when `Monitoring__PublicHttps__Endpoint` is set. The internal agent mTLS issuer and Data Protection certificate are created by the API on first start when not supplied; both compose files are the same here.

5. Provision every central storage area directory on the API host before the first start.

   * Mount each disk or folder at a stable absolute path and give UID 1654 write access: `chown 1654:1654 /srv/backup-area-1`, `chmod 0750 /srv/backup-area-1`.
   * Keep the mount point root-owned, mode 755 or stricter, and empty when the mount guard is used.
   * Add a matching bind mount to the `api` service volumes in `deploy/docker-compose.traefik.yml` (or `deploy/docker-compose.prod.yml`), for example `- /srv/backup-area-1:/srv/backup-area-1`. Without it the API rejects the root with `invalid_path`.
   * Recreate only the API container after changing its mounts: `$DC up -d --no-deps --force-recreate api`.
   * Register the area later in the UI; see [Register the storage area](#register-the-storage-area).

6. PostgreSQL starts with `POSTGRES_PASSWORD` and `deploy/postgres/init-roles.sh` creates `backup_platform_owner` (migrations) and `backup_platform_runtime` (API, no superuser, BYPASSRLS or DDL rights) on an empty data directory. The API refuses to start if the runtime role's posture is wrong. On an existing data volume, create the two roles and grant their passwords once by hand before switching.
7. The retired central root settings have no effect and must not be set on the API: `Backups__Storage__Central__RootDirectory`, `Backups__Storage__Central__ReservedFreeBytes`, `Backups__Storage__Central__RequireMount`, `Backups__Storage__Central__HostMountInfoPath` and `Backups__Storage__Central__HostMountPoint`. `Backups__Storage__Central__AllTenants` and `Backups__Storage__Central__TenantScopes` remain for folder naming only.

Test installs from before v0.5 have no upgrade path. Remove the old database and volumes and install from scratch; the single baseline migration creates the schema on an empty database.

## Start

The compose files assume a checkout-like layout on the deploy host:

* `deploy/docker-compose.traefik.yml` resolves `./postgres/init-roles.sh` and `../backup-frontend/nginx.traefik.conf` relative to the compose file.

Development (`docker-compose.yml`) exposes PostgreSQL, uses a self-signed certificate and plaintext HTTP on port 5174. Do not expose it publicly. Replace `POSTGRES_PASSWORD` and `PUBLIC_HOST` in `.env`, then run:

```bash
cp .env.example .env
docker compose up --build -d
docker compose ps
```

Production with nginx:

```bash
DC="docker compose -f deploy/docker-compose.prod.yml --env-file .env.prod"
$DC up -d
```

Production with Traefik:

```bash
DC="docker compose -f deploy/docker-compose.traefik.yml --env-file .env"
$DC up -d
```

Open the site right after starting and finish setup. While no PlatformAdmin exists, every page leads to setup and the first visitor becomes the administrator. If someone else became the administrator, delete the database and install again. Setup creates the first PlatformAdmin and the master key and hands over the recovery file and its recovery code: download the file, keep two copies and keep the code in another place.

* The API creates the agent mTLS issuer CA in `agent_ca` (nginx) or `${DATA_DIR}/agent-ca` (Traefik) and the Data Protection certificate in `api_dp_keys` (nginx) or `${DATA_DIR}/dp-keys` (Traefik) on first start when neither is supplied.
* Back up the issuer directory, the Data Protection key ring and its certificate with the server data; losing the issuer means every enrolled agent must re-enroll, and losing the Data Protection material makes stored credentials and the master key unreadable.
* Sign in as PlatformAdmin and open Platform settings (Platform ayarları), then Recovery file (Kurtarma dosyası) to renew the recovery file and code for the same master key. See [DISASTER_RECOVERY.md](../DISASTER_RECOVERY.md#install-and-the-recovery-file).

After the stack is up, `https://<PUBLIC_HOST>/health/ready` answers 200 with `no_area_configured` until an area is registered. Probes are described in [Monitoring](#monitoring).

## Register the storage area

Host directories and mounts must already exist before this step.

* Sign in as PlatformAdmin and open the Storage menu (Depolama), Areas tab (Alanlar).
* Add an area with a display name, an absolute root directory exposed to the API container, an optional reserve (default 5 percent of the volume), an optional mount check (required plus expected mount source), and an enabled flag.
* The API rejects paths that do not exist, are not directories or writable by UID 1654, overlap another area, or fail the mount check.
* A fresh installation starts with zero areas; platform administration works with zero areas, while workspace creation refuses with `storage_area_unavailable` until one is healthy and enabled. Deleted areas do not reappear after a restart.

Areas live only in the database. A new workspace is placed on the healthy enabled area with the most allocatable bytes, then by name, then by identifier. Areas on the same physical volume share one allocatable budget. A tenant never sees or chooses an area. `Backups__Storage__Central__AllTenants` is true by default and gives each tenant its own scope under its assigned area; `Backups__Storage__Central__TenantScopes__<tenant-id-without-hyphens>` pins a specific scope and overrides the derived one. With AllTenants false, a tenant without a pinned scope has no central folder and its uploads fail until the platform administrator fixes the setting. The tenant ID in the environment variable omits hyphens.

Moving a workspace between areas requires an explicit maintenance confirmation for that workspace. The move takes a durable fence, drains active streams for up to `Storage__Move__DrainTimeoutSeconds` (default 60), and refuses with `workspace_busy` if they do not drain. After a full SHA-256 verification of every copied file, one transaction switches the binding, then cleanup removes the source idempotently. A failed move leaves the workspace on its source; a restart restores the fence before serving work and resumes the move. `cleanup_failed` stays visible and can be retried from the UI while the workspace serves from the target.

## First workspace and backup

* Create a workspace under Workspaces (Çalışma alanları) and assign a plan on its Subscription (Abonelik) tab; plans are managed under Plans (Planlar). Without a subscription a backup run is refused with `subscription_required`.
* Create a workspace administrator under Users (Kullanıcılar) with the `UserAdmin` role and a membership in that workspace; the user chooses a password at first sign-in.
* Sign in as that user, open Backup computers (Yedekleme bilgisayarları) and create a single-use enrollment key, then install the agent as described in the [root README](../README.md#agents).
* After the agent shows online, create a backup job with the source and the central storage destination, run it with Run now (Şimdi yedekle), then restore the copy and compare the restored files with the source.

## Mail

Email stays off until three things are set: `Notifications__PublicBaseUrl` on the API, the platform email transport (SMTP host, port, security, sender and optional login) saved by a PlatformAdmin under Platform settings (Platform ayarları), Notifications (Bildirimler), and a verified recipient. Credentials require TLS. Without `Notifications__PublicBaseUrl`, channel tests answer `409 transport_not_configured` and deliveries fail with `public_url_not_configured`. Confirmation and unsubscribe links use `{PublicBaseUrl}/verify-email` and `{PublicBaseUrl}/reset-password`.

Platform alerts use the same email transport for active PlatformAdmins and can also use a platform `webhook` transport configured in the same settings page. The webhook secret stays in the secret store; delivery records are redacted. Private notification destinations require `Notifications__AllowedPrivateNetworks` CIDR entries. Reminder intervals, the hourly cap and recovery notices come from the `Monitoring__*` settings and are not editable at runtime.

## Certificates

* Agent mTLS: both production compose files use the `agent_ca` folder (`/app/agent-ca`): the API creates `issuer.pfx`, `issuer-password.txt` and `issuer.cer` there on first start when none is supplied. A supplied issuer wins: place `issuer.pfx` and `issuer-password.txt` in that folder, or set `AGENT_MTLS_ISSUER_PFX_PATH` and `AGENT_MTLS_ISSUER_PASSWORD`. Nothing is generated for a supplied issuer, and an existing issuer is never regenerated. Back up the issuer folder with the server data; losing it means every enrolled agent must re-enroll. Agent certificates expire by default after 30 days and renew through the existing certificate renewal path. The issuer is monitored separately from agent certificates.
* Data Protection: in Production the API creates `data-protection.pfx` and `data-protection-password.txt` in `Secrets__DataProtection__KeysDirectory` on first start when no certificate is supplied. A supplied certificate wins through `Secrets__DataProtection__CertificatePath` and `Secrets__DataProtection__CertificatePassword` (`DATA_PROTECTION_CERT_FILE` and `DATA_PROTECTION_CERT_PASSWORD` in compose); nothing is generated for it. Existing keys or stored secrets with a missing, damaged or half-written certificate stop the start with a clear message and nothing is regenerated. It encrypts the key ring that protects stored credentials. Back up the whole key directory (`dp-keys`): the key ring, the certificate and its password. A generated certificate next to its keys protects a stolen database but not a stolen server. Rotation uses `Secrets__DataProtection__PreviousCertificatePaths__0`.
* Public HTTPS: the certificate clients receive belongs to the operator's proxy. Set `Monitoring__PublicHttps__Endpoint` to an absolute https URL to observe it. The API uses ordinary TLS validation and records valid, expiring, expired, unreachable or unknown. Without the endpoint no public HTTPS line or alert exists. The platform does not issue or manage the proxy certificate.

## Monitoring

System status on the Platform overview (Platform özeti) shows area fullness, silent agents, failed backups in 24 hours and nearest certificate expiry, each linking to its explaining page. The card and the background alert evaluator use the same conditions. A silent agent is an enabled, non-revoked, seen agent whose heartbeat is at least `Monitoring__SilentAgentAfterMinutes` (default 15) old. Failed backup runs are sent as a bounded digest (default interval 3600 seconds, at most 50 runs). Conditions raise once, remind at most once every `Monitoring__ReminderHours` (default 24), send a recovery notice when cleared if enabled, and are capped per transport by `Monitoring__AlertHourlyCap` (default 20) with recorded overflow. Failed deliveries appear under Platform settings, Failed deliveries (Başarısız gönderimler), and can be retried independently.

The API serves two anonymous probes:

* `/health/live` answers 200 while the process serves and checks no dependency. The image `HEALTHCHECK` uses it on port 5000 inside the container; it is not routed through the public proxy. A broken database never restarts a working process.
* `/health/ready` checks PostgreSQL (`database`), pending migrations (`migrations`) and storage areas (`storage`). Traffic and deploy gates use it and must never trigger a restart. It answers 503 when the database or migrations fail, or when enabled areas exist and none is usable. It answers 200 when at least one area is usable, including one broken area among usable ones, a full disk, zero areas (`no_area_configured`), or all areas disabled with one usable (`no_enabled_area`). The anonymous body contains stable check codes, outcomes and state codes only, never area names, paths, database details or exception text. An administrator sees the detail in System status and the storage area responses.

`/metrics` serves Prometheus format and is off by default (`Metrics__Enabled=false`, 404). When enabled on the ordinary listener it requires `Authorization: Bearer <Metrics__Token>`, and the API refuses to start without a token. Set `Metrics__Listener` to an absolute http or https URL with a loopback or private address and no path (for example `http://127.0.0.1:9464`) to serve `/metrics` on an isolated listener without a token; the ordinary listener then answers 404. Never publish or publicly route the metrics port. Scrape it from another container on the compose network or add a deliberate private mapping. Neither shipped compose file publishes 9464 and nginx never proxies `/metrics`. The fixed series bound is 366; configured storage areas add zero series. See [METRICS.md](../backup-backend/src/hosts/api/Observability/METRICS.md).

Both proxies route exactly `/health/ready` to the API, never to the web app. Remove client-supplied certificate headers before forwarding the handshake certificate and trust only the proxy address. An intermediary that terminates TLS before Traefik cannot forward the agent client certificate.

## Update

An install from before v0.5 cannot be updated. The API entrypoint applies the single baseline and fails with `relation "audit_events" already exists`, retries 30 times (~60 seconds) and then refuses to start; if the API binary is started without the entrypoint, `/health/ready` stays 503 with `migrations: fail`. Remove the old database and volumes and install from scratch.

Never build images on a small deploy host. The [Images workflow](../.github/workflows/images.yml) builds `linux/arm64` on native arm runners and pushes `ghcr.io/mtsarac/backup-platform-api` and `ghcr.io/mtsarac/backup-platform-frontend` tagged with the commit SHA. Run it for a branch or PR with `gh workflow run images.yml --ref main -f ref=<branch>` (or `-f ref=refs/pull/<n>/head`). For private packages, run `docker login ghcr.io` with a token that has only `read:packages`. Set `IMAGE_TAG` to the new SHA and run `$DC up -d`; migrations are applied by the API entrypoint before serving.

Signed agent updates use ECDSA P-256 release keys.

* Put the trusted signing public key in `AGENT_UPDATE_PUBLIC_KEY` as a double-quoted `.env` value with newlines escaped as `\n`, which Docker Compose unescapes.
* The key id in compose (`AgentUpdates__TrustedKeys__release`) must match the key id in the agent's `update-settings.json` and in `scripts/agent-update.py --key-id`.
* Both compose files set `AgentUpdates__PackagesDirectory` and `AgentUpdates__TrustedKeys__release` and mount `/app/agent-updates` (`DATA_DIR/agent-updates` in the Traefik compose, the `agent_updates` volume in the nginx compose). Copy packages there or publish through the platform routes; without a trusted key updates cannot be published.
* Build `linux-arm64` self-update archives with `.github/scripts/package-release.sh agent-update-linux-arm64 <version> <output-dir>` on GitHub or a workstation, never on the deploy host. That flat-root archive is distinct from the `agent-linux-arm64` distribution package installed by `install-agent.sh`.
* Publish and retire packages with `scripts/agent-update.py` or the platform routes. A retired update is hidden from new manifest and package requests without deleting its files; requests and downloads already in flight are not revoked.
* Retirement changes are audited, but the filesystem change and audit write are not atomic, so verify the release state after an API failure.

## Problems

* `migrations` fails with `relation "audit_events" already exists`: the database is a pre-v0.5 test install. There is no upgrade path; remove the old database and volumes and install from scratch.
* Readiness fails: query `/health/ready` for the stable check code. `database` means PostgreSQL is unreachable, `migrations` means the entrypoint was skipped or failed, and `storage` means no enabled area is usable. An administrator sees the per-area reason in System status.
* A storage area reports missing, not a mount, not writable or out of space: fix the host mount or permissions, then retry. A lost mount must never be replaced by an empty directory on the host disk. If the API container was created before the mount was remounted, recreate only the API container: `$DC up -d --no-deps --force-recreate api`.
* A move is refused: check `workspace_busy` (active streams did not drain within `Storage__Move__DrainTimeoutSeconds`) or `insufficient_space` (target volume plus reserve). A `cleanup_failed` move serves from the target and its cleanup can be retried in the UI.
* Email or webhook alerts do not arrive: check `Notifications__PublicBaseUrl`, the platform transport settings under Platform settings, Notifications, the per-hour cap overflow under Platform settings, Failed deliveries, and the retry state there. Secrets are never shown in delivery records.
* Recovery file, code and key custody: see [DISASTER_RECOVERY.md](../DISASTER_RECOVERY.md).

## Configuration reference

Every key below is read from the API options class, appsettings or compose file named in the last column. Environment form uses `__` for `:`. Defaults are the values set in code.

| Key | Default | Effect | Code |
|---|---|---|---|
| `Storage:Areas:CatalogRefreshSeconds` | 60 | Process-local area catalog reload interval; admin writes reload it immediately (1 to 3600). | `backup-backend/src/hosts/api/Storage/StorageAreaCatalog.cs` |
| `Storage:Move:DrainTimeoutSeconds` | 60 | Bounded drain of active streams before a move fences a workspace (1 to 3600). | `backup-backend/src/hosts/api/Storage/WorkspaceOperationGate.cs` |
| `Storage:Move:PollSeconds` | 5 | Move worker poll interval (1 to 3600). | `backup-backend/src/hosts/api/Storage/WorkspaceOperationGate.cs` |
| `Storage:Move:WorkerEnabled` | true | Enables the in-process move worker. | `backup-backend/src/hosts/api/Storage/WorkspaceOperationGate.cs` |
| `Storage:ConnectionTest:Interval` | 6 hours | Interval between successful connection tests for a storage connection. | `backup-backend/src/modules/storage/StorageConnectionTestSchedule.cs` |
| `Storage:ConnectionTest:RetryDelay` | 5 minutes | Delay before testing a connection that failed. | `backup-backend/src/modules/storage/StorageConnectionTestSchedule.cs` |
| `Storage:ConnectionTest:Timeout` | 1 minute | Timeout of one connection test. | `backup-backend/src/modules/storage/StorageConnectionTestSchedule.cs` |
| `Backups:Storage:Central:AllTenants` | true | Gives each tenant its own folder scope under its assigned area. Set false to give central storage only to tenants listed in TenantScopes. | `backup-backend/src/hosts/api/Backups/BackupStorageOptions.cs` |
| `Backups:Storage:Central:TenantScopes` | empty | Maps a tenant ID without hyphens to a fixed folder scope. | `backup-backend/src/hosts/api/Backups/BackupStorageOptions.cs` |
| `Backups:Storage:Local:RootDirectory` | unset | Absolute root for backend-executed local storage destinations; setting a root alone does not change where a destination executes. | `backup-backend/src/hosts/api/Backups/BackupStorageOptions.cs` |
| `Monitoring:AlertsEnabled` | true | Enables alert evaluation and platform alert email. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:SilentAgentAfterMinutes` | 15 | Heartbeat age at or beyond which an eligible agent counts as silent. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:SweepIntervalSeconds` | 300 | Alert condition sweep interval (at least 5). | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:ReminderHours` | 24 | Reminder interval for an active condition (0 to 168). | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:AlertHourlyCap` | 20 | Per-transport alert deliveries per hour before overflow is recorded (1 to 200). | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:RecoveryNotificationsEnabled` | true | Sends a recovery notice when a delivered condition clears. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:ConditionRetentionDays` | 30 | Prunes resolved conditions and their deliveries after this many days. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:AgentCertificateWarningDays` | 7 | Agent mTLS certificate expiry warning window (0 to 3650). | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:IssuerCertificateWarningDays` | 30 | Issuer certificate expiry warning window (0 to 3650). | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:DeliveryMaxAttempts` | 6 | Maximum attempts per alert delivery row (1 to 20). | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:DeliveryRetryBaseSeconds` | 30 | First retry delay for a failed alert delivery. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:DeliveryRetryMaxSeconds` | 3600 | Upper bound for alert delivery backoff. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:FailedRunDigest:IntervalSeconds` | 3600 | Least interval between failed-run digests (60 to 604800). Exposed as `MONITORING_FAILED_RUN_DIGEST_INTERVAL_SECONDS` in compose. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:FailedRunDigest:MaxRuns` | 50 | Most failed runs represented in one digest (1 to 1000). Exposed as `MONITORING_FAILED_RUN_DIGEST_MAX_RUNS` in compose. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:PublicHttps:Endpoint` | unset | Absolute https URL of the operator's proxy for certificate observation. | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:PublicHttps:TimeoutSeconds` | 10 | Timeout of one public HTTPS certificate probe (1 to 300). | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Monitoring:PublicHttps:WarningDays` | 14 | Public HTTPS certificate expiry warning window (0 to 3650). | `backup-backend/src/hosts/api/Monitoring/MonitoringOptions.cs` |
| `Metrics:Enabled` | false | Enables `/metrics` on Prometheus format. | `backup-backend/src/hosts/api/Observability/MetricsOptions.cs` |
| `Metrics:Token` | unset | Bearer token required when `Metrics:Enabled` is true and `Metrics:Listener` is unset. | `backup-backend/src/hosts/api/Observability/MetricsOptions.cs` |
| `Metrics:Listener` | unset | Isolated loopback or private listener for `/metrics` without a token. Exposed as `METRICS_LISTENER` in compose. | `backup-backend/src/hosts/api/Observability/MetricsOptions.cs` |
| `Notifications:PublicBaseUrl` | unset | Public URL for email confirmation, unsubscribe and recovery links, and for the links in alert mails. | `backup-backend/src/modules/notifications/NotificationOptions.cs` |
| `Notifications:AllowedPrivateNetworks` | empty | CIDR allowlist for private notification destinations. | `backup-backend/src/modules/notifications/NotificationOptions.cs` |

## Linux agent file access

* The service runs as the non-root `backup-agent` user with only `CAP_DAC_READ_SEARCH` as ambient capability and in its bounding set, plus `NoNewPrivileges=true`, `SystemCallFilter=~open_by_handle_at` and `DOTNET_EnableDiagnostics=0`.
* `ProtectSystem=strict` and `ProtectHome=read-only` stay. By default the unit can write only to `/opt/backup-platform-agent` (sticky `1775` `root:backup-agent`, with `supervisor` owned by `root:root` and `releases`/`current` writable by the agent for signed self-update) and `/var/lib/backup-platform-agent`.
* By default the agent may read the whole computer. Left out of browsing, estimates, backup, directory creation and own-disk use: `/proc`, `/sys`, `/dev`, `/run`, `/tmp`, `/var/tmp`, `/lost+found`, and every `backup-platform-agent*` instance folder (and its known subfolders including `identity`, `staging`, `updates`, `supervisor`, `releases`, `current`) under `/etc`, `/opt` and `/var/lib`, compared as text against the resolved path. A bind mount of the agent's own folder at another place, which only root can make, is not recognised. Only regular files are read; sockets, FIFOs and device nodes are skipped; symbolic links are judged by their own place and are not followed out of the chosen source.
* Programs started by the agent (`pg_dump`, `pg_restore`, discovery, snapshot tools) go through the `BackupPlatform.Agent.Host --exec-unprivileged` wrapper, which resolves the program via `PATH` (`execvpe`), clears the environment before applying child settings, restores default signal handlers, and drops all ambient, bounding, permitted, inheritable and effective capabilities before `execvpe`.
* Narrow readable folders with `--file-roots DIR` (repeatable, existing absolute directories). If an older unit without the capability is left after a self-update, the precheck says to remove the agent with its identity and install it again.
* File restores write only to a new subfolder of the agent's ready folder `/var/lib/backup-platform-agent/restored` (mode 0700, owned by `backup-agent`), named with the restore time, job name and a short random suffix. The finished restore shows that folder and the copy line `sudo cp -r --preserve=timestamps "<folder>/." "<target>"`; the copied files belong to root, change the owner if needed. An administrator copies the files from there, or the customer downloads single files in the panel. Writing to the original place or any other folder is not offered.
* Own-disk backups on another drive: pass `--disk-folder <mounted drive>` to the installer. It creates `<drive>/backup-platform` owned by the agent user before download and enrollment, refuses drives without Unix ownership (exFAT, FAT, NTFS), sets `Agent__Backup__DiskFolder` in `disk-folder.conf` and adds `"-<drive>/backup-platform"` to `ReadWritePaths`. The drive folder is left out of every file source and accepted as an own disk also with `--file-roots`. No ACL is used. The ready storage folder `/var/lib/backup-platform-agent/storage` (mode 0700) is preselected in the disk picker and cannot be used as a general local storage target.
* Owner, mode and times are preserved as far as the unprivileged agent may set them.

# Backup Platform

Backup Platform is a multi-tenant backup system for files, PostgreSQL and Microsoft SQL Server. A central API schedules and tracks work; Windows and Linux agents discover sources and execute backups and restores.

## Architecture

```text
Browser -> nginx or Traefik -> frontend / API and scheduler -> PostgreSQL
                                  ^
                                  | HTTPS, agent client certificate
                              Windows / Linux agents -> sources and storage
```

The API coordinates jobs, identities, storage connections and audit records. Agents connect outward to the API and report their capabilities. Storage execution differs by provider: not every payload bypasses the API. nginx or Traefik can terminate TLS; the API must trust only the configured proxy and validate forwarded client certificates.

## Screenshots

The web console, running with sample data:

| Backup jobs | Backup history |
|---|---|
| ![Backup jobs](docs/images/backup-jobs.png) | ![Backup history](docs/images/backup-runs.png) |

| Restore | Storage targets |
|---|---|
| ![Restore](docs/images/restore.png) | ![Storage targets](docs/images/storage-targets.png) |

## Capabilities

Backup Platform backs up files, PostgreSQL and Microsoft SQL Server databases from Windows and Linux computers, keeps the copies encrypted in the destinations a tenant chooses, and restores them on demand. A central API schedules and tracks the work, and an agent on each computer runs it.

| Area | What it does | Platforms and limits |
|---|---|---|
| Files | Backs up and restores folders and files, with include/exclude filters and symlink handling. The job wizard browses the agent's allowed roots with a folder picker. Snapshots: LVM, Btrfs and ZFS on Linux, VSS on Windows. | Linux and Windows. Each snapshot kind needs its OS tools and privileges. |
| PostgreSQL | Logical, physical (WAL fetch) and streaming full backups. Logical copies restore into a new or replacement database; physical copies capture the whole cluster and are recovered offline, see [recovery instructions](e2e/README.md#postgresql-physical-and-streaming-copies). | Linux and Windows. Physical modes need PostgreSQL 13+ and matching client tools. |
| SQL Server | Full backup and new or replacement database restore. Differential and log backups are not supported. | Windows. On Linux, SQL Server 2022 in a container with `Mapped` staging: bind mount the same directory into SQL Server and set the paths each side sees. The agent reports the engine unsupported without mapped staging. |
| Discovery | Finds PostgreSQL and SQL Server instances and verifies credentials. | Linux and Windows. |
| Scheduling and retention | Cron schedules, overlap policies, retention and bandwidth profiles. | |
| Replicas and restore | Replica repair, restore prechecks, verification, cancellation and error handling. | |
| Encryption and sharing | New jobs encrypt before storage by default with platform-managed keys, and the platform recovery key opens copies offline. Shares can be created, revoked and downloaded by ticket or SFTP. | |
| Agent lifecycle | Enrollment, mTLS certificates, revocation, reinstall and signed updates. | Linux x64/arm64 and Windows x64 packages. |

## Storage

A tenant can send backups to one or more destinations:

| Provider | Notes |
|---|---|
| Local agent volumes | Disk on the agent host. |
| Central (Managed Storage) | Lives on the API host. Agents upload over HTTPS and the API stores each tenant's data under its own scope. |
| Google Drive | OAuth connection. |
| S3-compatible | The API needs network access; private endpoints require an explicit CIDR allowlist. The connection test reports `agent_side_storage` because the agent, not the platform, reaches this storage. Capacity is not measurable. |
| SFTP | The server host key is pinned. Private networks need an allowlist. |
| SMB | Behind a feature flag, off by default. Not proven end to end. |

S3 capacity is reported as not measurable. Configure private S3 access with `Backups__S3__AllowedPrivateNetworks__0` on the API, using the narrowest appropriate CIDR. The default is empty. Notification destinations use the separate `Notifications__AllowedPrivateNetworks__0` allowlist. These settings do not replace routing, TLS trust or credentials.

## Install and deploy

### Quick Start

`docker-compose.yml` is for development only: it exposes PostgreSQL, uses a self-signed certificate and exposes plaintext HTTP on port 5174. Do not expose it publicly.

```bash
cp .env.example .env
# Set POSTGRES_PASSWORD, BOOTSTRAP_ADMIN_PASSWORD and PUBLIC_HOST in .env.
docker compose run --build --rm bootstrap
docker compose up --build
```

The bootstrap account is created once. The example passwords are public and must not be reused. The HTTPS UI defaults to `https://localhost:5173`; trust a self-signed certificate only after verifying it.

The bootstrap step also creates the platform recovery key and writes its offline kit to the `recovery_kit` volume. Once the stack is up, copy the shares out and delete them from the server; the API reads `recovery-public.pem` from the same volume:

```bash
docker compose cp api:/app/recovery-kit ./recovery-kit
docker compose exec api sh -c 'rm -f /app/recovery-kit/recovery-share-*.bpshare'
docker compose exec api ls /app/recovery-kit
```

The listing must show only `recovery-public.pem`. Hand each share to a different custodian. See [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md#install-and-the-recovery-kit).

The bootstrap step also creates the agent mTLS issuer CA in the `agent_ca` volume, and the API loads it automatically, so agent enrollment needs no PKI setup: back the volume up with the server data, because losing it means every enrolled agent must re-enroll against a new issuer.

### Production

Production and Traefik compose files and the deploy guide live in [deploy/](deploy/README.md).

### Agents

Create a single-use enrollment key in the Agents page. The Linux installer needs root, systemd, Python 3, curl and trusted HTTPS. Replace the example host and token:

```bash
curl -fsS https://backup.example.com/api/agent-dist/install-agent.sh -o install-agent.sh
sudo bash install-agent.sh --server https://backup.example.com --token '<one-time-token>' --name "$(hostname)" --language en
```

On Windows, run the installer from an elevated PowerShell:

```powershell
& ([scriptblock]::Create((irm 'https://backup.example.com/api/agent-dist/install.ps1'))) -Interactive -Language en
```

If enrollment fails after a key is sent, create a new key. Installers are designed for one agent per host. For certificate enrollment, renewal, rotation, service permissions and offline installation, see the [agent guide](e2e/README.md#agent-mtls-enrollment-and-rotation).

With the development quick start the server certificate is self-signed, so the agent machine must trust it once before the installer can download over HTTPS. The certificate is published over HTTP for exactly this: verify it out of band if you can, then on Linux run `curl -fsSL http://PUBLIC_HOST:5174/cert.crt -o /usr/local/share/ca-certificates/backup-platform.crt && update-ca-certificates` (Fedora: save it to `/etc/pki/ca-trust/source/anchors/backup-platform.crt` and run `update-ca-trust`), and on Windows run `Invoke-WebRequest http://PUBLIC_HOST:5174/cert.crt -OutFile "$env:TEMP\backup-platform.crt"; Import-Certificate -FilePath "$env:TEMP\backup-platform.crt" -CertStoreLocation Cert:\LocalMachine\Root`. Replace `PUBLIC_HOST` and the HTTP port with the stack's values. Skip this step when the server uses a publicly trusted certificate.

Signed agent updates use trusted ECDSA P-256 release keys. Traefik compose stores packages in `DATA_DIR/agent-updates` and accepts `AGENT_UPDATE_PUBLIC_KEY` under key ID `release`; without a trusted key, updates cannot be published. Publish and retire packages with `scripts/agent-update.py` or the platform update routes. Packages for Linux x64, Linux arm64 and Windows x64 can be built using [release packaging](e2e/README.md#linux-agent-packages-and-platform-providers); the Linux arm64 update was not exercised. See [update and rollback behavior](backup-backend/README.md#agent-auto-update-and-deployment).

Platform administrators can retire a specific update with `PUT /api/platform/agent-updates/{platform}/{version}/retirement` and restore its availability with `DELETE` on the same path. Retirement hides the release from new manifest and package requests without deleting its files; another non-retired version may be offered instead. Requests already in flight and packages already downloaded or staged are not revoked. Retirement changes are audited, but the filesystem change and audit write are not atomic. After an API failure, verify the release state before retrying and investigate any missing audit record.

## Operations

The API entrypoint applies migrations before starting. Back up agent update packages and any configured storage separately; a database dump does not contain those files.

Central storage (Managed Storage) lives on the API host. Agents upload each central backup to the API over HTTPS; the API stores it under the tenant's own scope, computes its size and SHA-256 and enforces the tenant's package while writing, so customers mount nothing. Register central storage areas from the platform storage page on the API, so every tenant, including a new one, is bound to a disk without editing compose or restarting; `Backups__Storage__Central__AllTenants=true` gives each tenant its own scope, and `Backups__Storage__Central__TenantScopes__<tenant-id-without-hyphens>` still pins a named scope for a tenant. The environment-variable tenant ID omits hyphens because container entrypoint shells can discard names containing them. Agents upload by default (`Agent__Backup__CentralUpload` defaults to `true`).

The API tests each central storage connection on setup and then every six hours; a failed test retries after five minutes. Tune it with `Storage__ConnectionTest__Interval`, `Storage__ConnectionTest__RetryDelay` and `Storage__ConnectionTest__Timeout`.

Sharing the central filesystem with agents through a mount is an option only for a trusted internal network the platform operator runs itself (`Features__mountedCentral=true` on the API, `Agent__Backup__CentralUpload=false` and `Agent__Backup__CentralStorage__*` on those agents). Its limits and the mount guard are described in [CENTRAL-STORAGE-MOUNT.md](backup-backend/CENTRAL-STORAGE-MOUNT.md).

## Roles, tenancy and security

`UserAdmin` operates within its tenant. `PlatformAdmin` has platform-wide administrative access, including access to tenant operations; this is audited, not a tenant-isolation boundary against the platform operator. Tenant isolation and platform access are audited.

The system supports passwords, TOTP and recovery codes, passkeys, session management and email-based password recovery. Agent identities use client certificates when mTLS is configured; enrollment keys are single-use. Backups are encrypted before storage by default with platform-managed keys, and a tenant recovery key opens the copies sealed to it offline. Protect proxy trust, signing keys, database backups, certificates, data-protection keys and provider credentials as production secrets. See [SECURITY.md](SECURITY.md). Rebuilding a lost server or opening backups with the offline recovery key is covered in [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md).

A user can request deletion of their account from the account settings page. The account is disabled immediately, its sessions are revoked, and a background sweep deletes it 30 days later; a PlatformAdmin can cancel the request within that window. The frontend also serves a privacy page.

### Encryption and key custody

Encryption is server managed. Every encrypted artifact is sealed to the tenant's wrap key, and the platform holds that key in its secret store (Database, Vault or AWS Secrets Manager). An operator who has both the stored backup files and the platform's keys can decrypt tenant backups: encryption protects copies at rest, not against the platform operator. An artifact can carry two optional recovery recipients: the platform recovery key, whose private key exists only as offline shares, and a tenant recovery key, whose private key the tenant keeps. The tenant recovery key is the customer's independent offline path and needs no running platform. A recovery key opens an artifact only when the artifact names it as a recipient. An artifact with no matching recovery recipient can be opened only with the platform's stored keys or a tenant key it was sealed to. The platform has no zero-knowledge mode.

## Notifications and languages

Email and webhooks deliver notifications. Webhooks support unauthenticated, Bearer and HMAC delivery; private destinations require the notification network allowlist. SMS is feature-flagged off by default. Events include backup failures, stale backups, offline agents, quota, replica and storage health, size anomalies, shares and security events.

The interface supports Turkish and English.

## Known limitations

* SMB storage is behind a feature flag and has not been proven end to end.
* First-backup timing and some accessibility measurements are not covered.
* ZFS snapshots were not exercised.
* Physical PostgreSQL backups need offline cluster recovery; the logical restore workflow rejects them.
* S3 and SMB expose no capacity or quota to the platform.

## Development and tests

Fast CI runs backend build, unit, architecture and fast agent tests, frontend lint, typecheck, unit tests and build, E2E static checks, dependency advisories, and the committed-image guard on pull requests. Integration tests run locally through `scripts/integration/run-integration.sh` and nightly on `main` through [Nightly CI](.github/workflows/nightly.yml). Playwright browser tests are manual only: run them locally with `e2e/run-browsers.sh`, or dispatch the [Playwright workflow](.github/workflows/playwright.yml). See [CI](.github/workflows/ci.yml), [Nightly CI](.github/workflows/nightly.yml) and [Playwright](.github/workflows/playwright.yml) for current commands and triggers.

From the repository root:

```bash
scripts/integration/run-backend-tests.sh
```

From `backup-frontend`:

```bash
bun install --frozen-lockfile
bun run typecheck
bun run lint
bun run test
```

Integration tests need Docker and matching PostgreSQL client tools; detailed prerequisites and targeted commands are in the [backend guide](backup-backend/README.md#tests) and [test entry points](e2e/README.md#test-entry-points). Local Playwright setup and commands are in the [Playwright guide](e2e/README.md#playwright-e2e-e2e). More references: [frontend](backup-frontend/README.md), [glossary](GLOSSARY.md), [architecture decisions](docs/adr/) and [agent engineering](docs/agents/).

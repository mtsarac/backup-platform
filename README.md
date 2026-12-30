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
| Files | Backs up and restores folders and files, with include/exclude filters and symlink handling. The job wizard browses the agent's allowed roots with a folder picker. Windows VSS snapshots on Windows. | Linux and Windows. VSS needs its OS tools and privileges. |
| PostgreSQL | Logical full backups. Logical copies restore into a new or replacement database. | Linux and Windows. Matching client tools required. |
| SQL Server | Full backup and new or replacement database restore. Differential and log backups are not supported. | Windows. On Linux, SQL Server 2022 in a container with `Mapped` staging: bind mount the same directory into SQL Server and set the paths each side sees. The agent reports the engine unsupported without mapped staging. |
| Discovery | Finds PostgreSQL and SQL Server instances and verifies credentials. | Linux and Windows. |
| Scheduling and retention | Cron schedules, overlap policies, retention and bandwidth profiles. | |
| Replicas and restore | Replica repair, restore prechecks, verification, cancellation and error handling. | |
| Encryption and sharing | New jobs encrypt before storage by default with platform-managed keys, and the recovery file and code open copies offline. Shares can be created, revoked and downloaded by ticket or SFTP. | |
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
| SMB | NAS shares on Windows and Linux with the same managed client. Kerberos-only shares, AES-GCM-only shares and DFS are not supported. Capacity is measured. |
| FTP / FTPS | Explicit FTPS is the default; plain FTP warns because credentials and data are unencrypted. An optional SHA-256 certificate fingerprint pins a self-signed certificate. Passive mode only; private networks need an allowlist. Capacity is not measurable. |

S3 and FTP capacity are reported as not measurable. Configure private S3 access with `Backups__S3__AllowedPrivateNetworks__0` on the API, using the narrowest appropriate CIDR. Configure private FTP access the same way with `Backups__Ftp__AllowedPrivateNetworks__0`; the default is empty on the API, and agents allow private networks by default unless `Agent__Backup__Ftp__AllowedPrivateNetworks` narrows them. Notification destinations use the separate `Notifications__AllowedPrivateNetworks__0` allowlist. These settings do not replace routing, TLS trust or credentials.

## Install and deploy

`deploy/README.md` is the single deployment and configuration guide. It covers host preparation, start, storage area registration, mail, certificates, monitoring, updates and problems.

Test installs from before v0.5 have no upgrade path: remove the old database and volumes and install from scratch (see [deploy/README.md](deploy/README.md#start)).

### Quick Start

`docker-compose.yml` is for development only: it exposes PostgreSQL, uses a self-signed certificate and exposes plaintext HTTP on port 5174. Do not expose it publicly.

```bash
cp .env.example .env
# Set POSTGRES_PASSWORD and PUBLIC_HOST in .env.
docker compose up --build -d
docker compose ps
```

Open the site and finish setup right away: while no PlatformAdmin exists, the first visitor becomes the administrator and receives the recovery file and code. If someone else did, delete the database and install again. Keep two copies of the recovery file and keep the code in another place. The example passwords are public and must not be reused. The HTTPS UI defaults to `https://localhost:5173`; trust a self-signed certificate only after verifying it. The API creates the agent mTLS issuer CA in `agent_ca` on first start. After setup the recovery file and code can be renewed under Platform settings as shown in [deploy/README.md](deploy/README.md#start). Back up `agent_ca` with the server data. See [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md#install-and-the-recovery-file).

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

Signed agent updates use ECDSA P-256 release keys. Publishing, retirement and deployment are documented in [deploy/README.md](deploy/README.md#update) and [agent update and rollback behavior](backup-backend/README.md#agent-auto-update-and-deployment).

## Operations

The API entrypoint applies migrations before starting. Back up agent update packages and any configured storage separately; a database dump does not contain those files.

Central storage (Managed Storage) lives on the API host. Agents upload each central backup to the API over HTTPS; the API stores it under the tenant's own scope, computes its size and SHA-256 and enforces the tenant's package while writing, so customers mount nothing. Host preparation, runtime area registration, workspace moves and storage connection test intervals are documented in [deploy/README.md](deploy/README.md#register-the-storage-area).

## Roles, tenancy and security

`UserAdmin` operates within its tenant. `PlatformAdmin` has platform-wide administrative access, including access to tenant operations; this is audited, not a tenant-isolation boundary against the platform operator. Tenant isolation and platform access are audited.

The system supports passwords, TOTP and recovery codes, passkeys, session management and email-based password recovery. Agent identities use client certificates when mTLS is configured; enrollment keys are single-use. Backups are encrypted before storage by default with platform-managed keys, and a tenant recovery key opens the copies sealed to it offline. Protect proxy trust, signing keys, database backups, certificates, data-protection keys and provider credentials as production secrets. See [SECURITY.md](SECURITY.md). Rebuilding a lost server or opening backups offline with the recovery file and code is covered in [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md).

A user can request deletion of their account from the account settings page. The account is disabled immediately, its sessions are revoked, and a background sweep deletes it 30 days later; a PlatformAdmin can cancel the request within that window. The frontend also serves a privacy page.

### Encryption and key custody

Encryption is server managed. Every encrypted artifact is sealed to the tenant's wrap key, and the platform holds that key encrypted in its database. An operator who has both the stored backup files and the platform's keys can decrypt tenant backups: encryption protects copies at rest, not against the platform operator. An artifact can carry two optional recovery recipients: the platform recovery key, called the master key, whose private half stays encrypted in the secret store and is handed out only inside an encrypted recovery file with its code, and a tenant recovery key, whose private key the tenant keeps. The tenant recovery key is the customer's independent offline path and needs no running platform. A recovery key opens an artifact only when the artifact names it as a recipient. An artifact with no matching recovery recipient can be opened only with the platform's stored keys or a tenant key it was sealed to. The platform has no zero-knowledge mode.

## Notifications and languages

Email and webhooks deliver notifications. Webhooks support unauthenticated, Bearer and HMAC delivery; private destinations require the notification network allowlist. SMS is feature-flagged off by default. Events include backup failures, stale backups, offline agents, quota, replica and storage health, size anomalies, shares and security events.

The interface supports Turkish and English.

## Known limitations

* SMB uses one managed client (SMBLibrary) on Windows and Linux, never SMB 1; every session requires signing and guest sessions are refused, with SMB 3 encryption (AES-128-CCM) whenever the server offers or requires it. Kerberos-only shares, shares that allow only AES-GCM, and DFS paths are not supported on either system. Fencing covers only the issuance of new SMB credentials: a credential already issued keeps working until the account is changed on the SMB server, and the platform's stated expiry is advice to the agent that the server does not enforce ([access record](docs/e2e/results/smb-windows-vm-share-access.md)).
* Each SMB request waits 60 seconds for its response and data moves in 1 MiB blocks, so an upload or a read-back slower than about 140 kbit/s per transfer cannot finish.
* First-backup timing and some accessibility measurements are not covered.
* S3 exposes no capacity or quota to the platform.
* FTP uses explicit FTPS by default; plain FTP sends credentials and data unencrypted. FTPS servers that require TLS session reuse on the data connection accept the upload when the server is entered by host name; a host entered as an IP address can still be refused with a clear message.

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

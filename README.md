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

## Proven capabilities

The following describes the live end-to-end campaign on Fedora and Windows 11, not every operating system version or configuration. Database coverage is PostgreSQL and SQL Server on both platforms.

| Capability | Evidence and scope |
|---|---|
| Files | **Proven:** backup and restore on Linux and Windows, including filters and symlinks. LVM and Btrfs snapshots on Linux and VSS on Windows were tested; ZFS was not tested. |
| PostgreSQL | **Proven:** logical, physical and streaming full backups on Linux and Windows. New and replacement database restores were tested for logical backups on both. Physical backups capture the entire cluster and are not eligible for the logical restore workflow; see [recovery instructions](scripts/README.md#postgresql-physical-and-streaming-copies). |
| SQL Server | **Proven:** full backup and new or replacement database restore on Windows and on Fedora with SQL Server 2022 in a container. Linux requires `Mapped` staging: bind mount the same directory into SQL Server and configure the paths seen by the server and agent. The operator must ensure SQL Server can write backups and read agent-created restore files, and the agent can read and delete server-created files. In the Fedora test, an inherited ACL granted the container's SQL Server UID read access to agent-created files. Without mapped staging, the tested agent reported the engine unsupported. Differential and log backups are unsupported. |
| Discovery | **Proven:** PostgreSQL and SQL Server on Linux and Windows, including credential verification. The Linux SQL Server container was discovered through its localhost listener. |
| Scheduling and retention | **Proven:** scheduled runs, overlap policies, retention deletion and bandwidth profiles. |
| Replicas and restore | **Proven:** replica repair, restore prechecks, verification, cancellation and error handling. File restore was checked on both platforms; database coverage is as above. |
| Encryption and sharing | **Proven:** encrypted backups and offline recovery-key decryption on both platforms; share creation and revocation, ticket download and SFTP direct download were exercised. |
| Agent lifecycle | **Proven:** enrollment, mTLS, revocation, reinstall and signed update on Linux and Windows. Certificate renewal timing is covered by tests, not a live clock-advance test. |

## Storage

| Provider | Campaign status and limits |
|---|---|
| Local agent volumes | **Proven:** backup, restore, capacity and deletion. |
| Google Drive | **Proven:** connection test, backup and matching restore on both platforms. Deletion was accepted; provider objects remained in their grace period at the recorded check. |
| S3-compatible | **Partially proven:** strict-TLS MinIO backup, restore and physical deletion passed. The API needs network access; private endpoints require an explicit CIDR allowlist. The connection test can misleadingly say `agent_side_storage` when the guard denies access ([#381](https://github.com/mtsarac/backup-platform/issues/381)). |
| SFTP | **Proven:** backup, restore, capacity and deletion; direct download was verified. |
| SMB | **Unproven:** feature flag off by default; the campaign test was blocked by network routing. |
| Central | **Proven on Fedora:** connection test, capacity, PostgreSQL logical backup and checksum-matched restore, and physical deletion. The test used a shared 50 GiB filesystem; Windows was not tested. |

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
docker compose exec api rm -f /app/recovery-kit/recovery-share-*.bpshare
```

Hand each share to a different custodian. See [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md#install-and-the-recovery-kit).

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

If enrollment fails after a key is sent, create a new key. Installers support one agent per host ([#383](https://github.com/mtsarac/backup-platform/issues/383)). For certificate enrollment, renewal, rotation, service permissions and offline installation, see the [agent guide](scripts/README.md#agent-mtls-enrollment-and-rotation).

With the development quick start the server certificate is self-signed, so the agent machine must trust it once before the installer can download over HTTPS. The certificate is published over HTTP for exactly this: verify it out of band if you can, then on Linux run `curl -fsSL http://PUBLIC_HOST:5174/cert.crt -o /usr/local/share/ca-certificates/backup-platform.crt && update-ca-certificates` (Fedora: save it to `/etc/pki/ca-trust/source/anchors/backup-platform.crt` and run `update-ca-trust`), and on Windows run `Invoke-WebRequest http://PUBLIC_HOST:5174/cert.crt -OutFile "$env:TEMP\backup-platform.crt"; Import-Certificate -FilePath "$env:TEMP\backup-platform.crt" -CertStoreLocation Cert:\LocalMachine\Root`. Replace `PUBLIC_HOST` and the HTTP port with the stack's values. Skip this step when the server uses a publicly trusted certificate.

Signed agent updates use trusted ECDSA P-256 release keys. Traefik compose stores packages in `DATA_DIR/agent-updates` and accepts `AGENT_UPDATE_PUBLIC_KEY` under key ID `release`; without a trusted key, updates cannot be published. The campaign published signed packages through `POST /api/platform/agent-updates` and verified Linux and Windows updates. Packages for Linux x64, Linux arm64 and Windows x64 can be built using [release packaging](scripts/README.md#linux-agent-packages-and-platform-providers); Linux arm64 update was not exercised. See [update and rollback behavior](backup-backend/README.md#agent-auto-update-and-deployment).

Platform administrators can retire a specific update with `PUT /api/platform/agent-updates/{platform}/{version}/retirement` and restore its availability with `DELETE` on the same path. Retirement hides the release from new manifest and package requests without deleting its files; another non-retired version may be offered instead. Requests already in flight and packages already downloaded or staged are not revoked. Retirement changes are audited, but the filesystem change and audit write are not atomic. After an API failure, verify the release state before retrying and investigate any missing audit record.

## Operations

Before an upgrade, take and verify a PostgreSQL `pg_dump`, preserve the data-protection keys and certificates with their passwords, and retain the current API and frontend image tags. The campaign used database dumps and rollback image tags before deployment. Restore the database using the PostgreSQL tools appropriate to the dump format in a controlled maintenance window; image rollback alone does not reverse database migrations. Test the combined restore procedure for your deployment before depending on it.

The API entrypoint applies migrations before starting. Back up agent update packages and any configured storage separately; a database dump does not contain those files.

Central storage (Managed Storage) lives on the API host. Agents upload each central backup to the API over HTTPS; the API stores it under the tenant's own scope, computes its size and SHA-256 and enforces the tenant's package while writing, so customers mount nothing. Set `Backups__Storage__Central__RootDirectory` and `Backups__Storage__Central__AllTenants=true` on the API so every tenant, including a new one, gets its own scope without further setup; `Backups__Storage__Central__TenantScopes__<tenant-id-without-hyphens>` still pins a named scope for a tenant. The environment-variable tenant ID omits hyphens because container entrypoint shells can discard names containing them. Agents upload by default (`Agent__Backup__CentralUpload` defaults to `true`).

Sharing the central filesystem with agents through a mount is an option only for a trusted internal network the platform operator runs itself (`Features__mountedCentral=true` on the API, `Agent__Backup__CentralUpload=false` and `Agent__Backup__CentralStorage__*` on those agents). Its limits and the mount guard are described in [CENTRAL-STORAGE-MOUNT.md](backup-backend/CENTRAL-STORAGE-MOUNT.md).

## Roles, tenancy and security

`UserAdmin` operates within its tenant. `PlatformAdmin` has platform-wide administrative access, including access to tenant operations; this is audited, not a tenant-isolation boundary against the platform operator. Tenant isolation and audited platform access were tested. Audit integrity was tested without signing configured.

The system supports passwords, TOTP and recovery codes, passkeys, session management and email-based password recovery. Agent identities use client certificates when mTLS is configured; enrollment keys are single-use. Backups can be encrypted before storage, and tenant recovery keys were tested offline. Protect proxy trust, signing keys, database backups, certificates, data-protection keys and provider credentials as production secrets. See [SECURITY.md](SECURITY.md). Rebuilding a lost server or opening backups with the offline recovery key is covered in [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md).

## Notifications and languages

Email and webhooks were exercised with live receivers. Webhooks support unauthenticated, Bearer and HMAC delivery; private destinations require the notification network allowlist. SMS is feature-flagged off by default and was not tested live. Events tested include backup failures, stale backups, offline agents, quota, replica and storage health, size anomalies, shares and security events.

The interface supports Turkish and English. Both roles and languages were included in a browser campaign; changed screens after deployment were not all rechecked.

## Known limitations

* [#381](https://github.com/mtsarac/backup-platform/issues/381): misleading private S3 connection-test message.
* [#383](https://github.com/mtsarac/backup-platform/issues/383): one installed agent per host.
* [#305](https://github.com/mtsarac/backup-platform/issues/305): intermittent encrypted SQL Server restore acceptance failure remains unexplained.
* [#352](https://github.com/mtsarac/backup-platform/issues/352): first-backup timing and additional accessibility measurement remain open.
* Linux SQL Server, ZFS snapshots and SMB were not established by this campaign. Physical PostgreSQL backups need offline cluster recovery rather than the logical restore workflow.

## Development and tests

Fast CI runs backend build, unit, architecture and fast agent tests, frontend lint, typecheck, unit tests and build, E2E static checks, dependency advisories, and the committed-image guard on pull requests. Integration tests run locally through `scripts/integration/run-integration.sh` and nightly on `main` through [Nightly CI](.github/workflows/nightly.yml). Nightly Playwright runs S1, S2, S2-sinks and S5; a manual campaign run passed all four after fixes. See [CI](.github/workflows/ci.yml), [Nightly CI](.github/workflows/nightly.yml) and [Playwright](.github/workflows/playwright.yml) for current commands and triggers.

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

Integration tests need Docker and matching PostgreSQL client tools; detailed prerequisites and targeted commands are in the [backend guide](backup-backend/README.md#tests) and [scripts guide](scripts/README.md#test-entry-points). Local Playwright setup and commands are in the [scripts guide](scripts/README.md#playwright-e2e-e2e). More references: [frontend](backup-frontend/README.md), [glossary](GLOSSARY.md), [architecture decisions](docs/adr/) and [agent engineering](docs/agents/).

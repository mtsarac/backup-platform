# Lab and test environment

> 🔗 **Subsystem Hub**: [Root README](../README.md) · [Backend Guide](../backup-backend/README.md) · [Frontend Guide](../backup-frontend/README.md) · [Domain Glossary](../GLOSSARY.md) · [Architecture Decisions](../docs/adr/)

Lab and test environment details for the local development stacks, E2E scenarios and agent distribution tools under `scripts/` and `e2e/`. Everyday commands live in [scripts/README.md](../scripts/README.md).

## Browser E2E tests (Chromium, Firefox, WebKit)

Playwright browser tests never run automatically in GitHub Actions. Run them locally on demand:

```bash
bash e2e/run-browsers.sh
```

With no arguments the command runs every slice that CI used to run (S1 auth stack, S2 stack, S2-sinks stack, S5 stack) on all three browser projects: `chromium`, `firefox`, `webkit`. Stacks come up and down one at a time; results are printed per slice and browser, and the command exits nonzero if any run fails. Prerequisites: Docker, Bun, and a system Chromium at `/usr/bin/chromium` (override with `CHROMIUM_PATH`); Firefox and WebKit builds are downloaded by the script on first use. The S2-sinks slice also needs the `192.168.122.1/32` loopback alias (`sudo ip address add 192.168.122.1/32 dev lo`); without sudo the script continues and that slice reports failures.

Pick one browser by passing it as an argument:

```bash
bash e2e/run-browsers.sh firefox
bash e2e/run-browsers.sh webkit
bash e2e/run-browsers.sh chromium firefox
```

To run a single spec file on one browser against an already running stack, use the project flag directly, for example `bunx playwright test --project=firefox tests/s1/login.spec.ts` from `e2e/`.

## Linux agent packages and platform providers

`backup-backend/deploy/linux/install-agent.sh` is the only Linux installer (there are no deb or rpm packages). Two ways to run it, both as root:

```bash
# Online: downloads backup-agent-linux-<x64|arm64> from the server, installs, enrolls and starts the service.
sudo bash install-agent.sh --server https://backup.example.com --token '<one-time-token>' --name "$(hostname)"
# Local build (no enrollment): enroll afterwards as backup-agent, then start the service.
dotnet publish backup-backend/src/hosts/agent/BackupPlatform.Agent.Host.csproj -c Release -r linux-x64 --self-contained true -p:AgentPlatform=Linux -o /tmp/backup-agent-publish
sudo bash backup-backend/deploy/linux/install-agent.sh /tmp/backup-agent-publish 0.0.0
sudo runuser -u backup-agent -- /opt/backup-platform-agent/current/BackupPlatform.Agent.Host enroll --server https://backup.example/ --store-directory /var/lib/backup-platform-agent/identity
sudo systemctl start backup-platform-agent.service
```

An enrollment key is single-use and cannot be recovered: if the command fails after the key was sent, create a new key. Online installation enrolls a client certificate and configures its password as a root-only systemd credential; certificate enrollment must be enabled on the backend. An online rerun with an existing identity for the same server preserves the identity, completes any interrupted certificate setup, restarts the service and does not use the key; a different server is refused. A host with the old `install.sh` layout (`backup-agent.service`, `/opt/backup-agent`) must have that installation removed first. Archives are built per architecture by `.github/scripts/package-release.sh agent-linux-x64|agent-linux-arm64 <version> <dir>`. The direct local-build installer's payload must be readable by the service account.

The server publishes `GET /api/agent-dist/SHA256SUMS.txt` (sha256sum format: both installers and every available package, hashed over the exact bytes served, including the server address stamped into the setup wizard). The online Linux and Windows installers verify the downloaded package against it and install nothing on a mismatch. These hashes come from the same origin as the files, so they catch corruption and stale caches but cannot authenticate a compromised server. For independent authentication pass `--sha256 <hash>` (Linux) or `-Sha256 <hash>` (Windows) taken from the release `SHA256SUMS.txt` (the file name inside is `backup-agent-linux-<x64|arm64>-<version>.tar.gz`; hash the package you expect). TLS validation is never disabled. On a disposable VM, `test-installer.sh --checksums https://backup.example.com` proves that a tampered package, an unlisted package and a wrong pin are refused before any installation.

For CI-built Linux x64 and Windows x64 test updates without a tag or GitHub release, dispatch the Release workflow on `main` with
`agent_version` and `published_version_floor`. Use plain `major.minor.patch` values. Before dispatch, inspect the
target product's update store and audit history read-only, including retired versions, and set the floor to the
highest published version across platforms. CI validates the supplied floor but cannot independently verify it.
Recheck the store before publishing. Download the `release-agent-update-linux-x64` or `release-agent-update-win-x64`
workflow artifact, verify `SHA256SUMS.txt`, confirm its commit and embedded assembly version, and review the exact
update package before signing and publishing it. Archive modes are normalized to 0644 for files and 0755 for directories
and executable Linux files. The workflow produces no Git tag or GitHub release.

### Release changelog

`CHANGELOG.md` follows Keep a Changelog. The `## [Unreleased]` section collects entries until the next tag, generated from conventional commit subjects since the previous tag: `feat` lands under Added, `fix` under Fixed, `perf` and `refactor` under Changed, and `security` under Security. Merge commits, `chore`, `docs`, `test`, `ci`, `build` and plain subjects are skipped.

Refresh the section before tagging:

```bash
python3 .github/scripts/generate-changelog.py --from "$(git describe --tags --abbrev=0)" --to main --write CHANGELOG.md
```

The Release workflow runs the same script for the tag range and publishes its output as the GitHub release notes, so the printed section is exactly what the release publishes. To backfill a range, pass the previous tag as `--from` and add `--version <version> --date <YYYY-MM-DD>` for a dated section. `bash .github/scripts/test-generate-changelog.sh` covers the grouping.

### Publishing and retiring agent updates

Publishing and retiring are operator commands, not UI actions. `scripts/agent-update.py` signs a release
manifest with an ECDSA P-256 key (`openssl` required), sends the package as the raw request body, and
signs in as a PlatformAdmin. The server must already trust the matching public key: in the Traefik compose
that is `AGENT_UPDATE_PUBLIC_KEY` under key ID `release` (see `deploy/docker-compose.traefik.yml`); in other
deployments set `AgentUpdates__TrustedKeys__<key-id>` to the public key PEM. Without a trusted key the API
refuses publication. Agents pin the same public key in their update settings.

Create the release key once and keep the private key offline:

```bash
openssl ecparam -genkey -name prime256v1 -noout -out release-signing.key
chmod 600 release-signing.key
openssl ec -in release-signing.key -pubout -out release-signing.pub
```

Put the public key PEM (with newlines escaped as `\n` in `.env` for the Traefik compose) into
`AGENT_UPDATE_PUBLIC_KEY`, recreate the API, then publish the exact package file (built as above, for
example a CI `release-agent-update-*` artifact):

```bash
export BP_AGENT_UPDATE_ADMIN_PASSWORD='<platform-admin-password>'
python3 scripts/agent-update.py publish \
  --server https://backup.example.com --username '<platform-admin-login>' \
  --package backup-agent-linux-x64-<version>.tar.gz \
  --platform linux-x64 --version <version> --min-supported <floor> \
  --key release-signing.key --key-id release
```

Versions are plain `major.minor.patch`; `1.0.x` is retired and refused. A release is immutable: publishing
the same platform and version again returns HTTP 409. Retire hides a release from new agent manifest and
package requests without deleting its files, and restore makes it available again:

```bash
python3 scripts/agent-update.py retire  --server https://backup.example.com --username '<login>' --platform linux-x64 --version <version>
python3 scripts/agent-update.py restore --server https://backup.example.com --username '<login>' --platform linux-x64 --version <version>
```

Agents already holding a downloaded or staged package are not revoked by retirement. Publish and retirement
are audited; if the API call fails part-way, verify the release state before retrying. For a self-signed
server, pass `--ca-bundle <ca-file>` instead of disabling TLS verification.

The unprivileged `backup-agent` account owns `/opt/backup-platform-agent/releases` and the atomic `current` symlink, allowing signed self-update without root. The installer never overwrites an existing release; upgrades preserve state and earlier releases. Configuration is root-owned `/etc/backup-platform-agent/agent.env` (0640, group `backup-agent`); identity, staging and update directories are owner-only under `/var/lib/backup-platform-agent`. Removing a package stops/disables the service but intentionally retains identity, artifacts and releases. The systemd sandbox only permits writes to the install and state trees; grant additional backup-source/storage paths explicitly with a service override.

`uninstall-agent.sh --remove-identity` removes the local identity, client certificate, password and mTLS service override but does not contact the server. Revoke the agent in the web UI to prevent its credentials from being used elsewhere.

On a **fresh disposable systemd VM only**, exercise the local installer with `sudo BACKUP_AGENT_DISPOSABLE_HOST=1 bash backup-backend/deploy/linux/test-installer.sh /absolute/publish`. To test online enrollment and reruns instead, use `sudo BACKUP_AGENT_DISPOSABLE_HOST=1 bash backup-backend/deploy/linux/test-installer.sh --online https://backup.example.com '<one-time-token>'`. The online test leaves the agent enrolled and running.

### Docker and snapshots

Docker discovery uses `GET /containers/json?all=false` over `/var/run/docker.sock` (Windows: `docker_engine` named pipe), never container environment/secret inspection. Published loopback/wildcard TCP ports become existing PostgreSQL/MSSQL network endpoints; the normal credentialed database backup pipeline is used, not `docker exec`. Unpublished ports remain visible but cannot be used as localhost endpoints. Socket access is **root-equivalent** on ordinary Docker; do not add the service account to the Docker group without accepting that trust boundary. A read-only socket API proxy restricted to container-list access is preferable where supported.

Native snapshot providers expose a disposable read-only view and perform cleanup on cancellation/failure: Windows VSS uses persistent writer-enabled shadow copies (`Win32_ShadowContext` where `Persistent`, `NoAutoRelease` and `-not NoWriters`); Linux supports LVM (`lvcreate`/read-only mount/`lvremove`), Btrfs read-only subvolume snapshots and ZFS dataset snapshots. Install the corresponding OS tools and grant only the privileges/source access your chosen snapshot operation needs. The default package grants no administrative snapshot capability. Snapshot roots/datasets are agent-local configuration, never arbitrary tenant-supplied command arguments. Size LVM COW storage for the maximum write churn during backup; exhausted snapshots must not be treated as valid copies.

Snapshot constraints per kind (`FileSources:<name>:SnapshotKind`, `SnapshotSource`, `SnapshotRelativePath`, `LvmSize`):

- **Btrfs:** `SnapshotSource` must be a subvolume, and the snapshot is created inside the agent staging directory, so staging MUST be on the same Btrfs filesystem as the source (`btrfs subvolume snapshot` cannot cross filesystems) and outside the source tree. The agent needs privilege for `btrfs subvolume snapshot -r` and `subvolume delete`. Without a same-filesystem staging directory the snapshot fails and no backup runs.
- **ZFS:** `SnapshotSource` is a dataset name (for example `tank/data`), not a path. The dataset must be mounted (the agent reads `<mountpoint>/.zfs/snapshot/<name>`, so `snapdir` access must not be disabled); `SnapshotRelativePath` is relative to the dataset mount. Staging is not used for the snapshot and may be on any filesystem. The agent needs `zfs snapshot`, `zfs get`, `zfs list` and `zfs destroy`.
- **LVM:** `SnapshotSource` is `/dev/<vg>/<lv>` and `LvmSize` (`<n>M|G|T`) is mandatory; the snapshot is mounted read-only under the staging directory.

Every snapshot the agent creates is named `bp_<32 hex>`. At start and then hourly the agent removes such snapshots that no running backup owns (a crash or a failed rollback leaves them behind): Btrfs subvolumes `bp_*` in the staging directory, ZFS snapshots `<dataset>@bp_*`, LVM volumes `bp_*` (unmounting `<staging>/bp_*` first). Only kinds configured in `FileSources` are swept; VSS shadow copies are not swept. Do not name your own snapshots `bp_<32 hex>`.

### PostgreSQL physical and streaming copies

For physical copies set `Agent__Backup__PostgreSql__BackupMode=Streaming` (concurrent WAL streaming, recommended) in the service environment; `Physical` (WAL fetch) collects WAL only at the end and fails on a busy server that has already removed it. The default `Logical` retains `pg_dump`/`pg_restore`. Physical modes require PostgreSQL 13+ and matching-major `pg_basebackup`, `pg_verifybackup` and `pg_waldump` in `Agent__Backup__PostgreSql__ClientToolsDirectory` or `PATH`, a replication-enabled login, replication access in `pg_hba.conf` and available WAL senders (two for streaming). Streaming uses PostgreSQL's temporary slot lifecycle, not a persistent replication slot. WAL fetch requires enough WAL retention through the end of the copy (`wal_keep_size`), otherwise the backup fails with `WalSegmentRemoved`.

Physical mode captures **the whole cluster**, including other databases and roles, even though a job names one database for ownership/reporting. Only enable it where the tenant owns the cluster. All external tablespaces are remapped into the owned staging workspace; `pg_verifybackup` validates the SHA-256 backup manifest and required WAL before tar/gzip packaging. The existing pipeline hashes, encrypts and verifies stored replicas. Allow staging space for both the unpacked cluster and final archive.

Artifacts explicitly report `backup-scope=cluster`, `archive-format=physical-tar` or `physical-tar-gzip`, and `restore-method=offline-cluster`. They are **not logical restore inputs**: the logical restore provider rejects non-`PGDMP` files before invoking `pg_restore`. Recover on an offline, matching-major PostgreSQL installation: safely extract the archive to a private directory, inspect `backup-platform.json`, place `data/` as the new data directory, preserve the sibling `tablespaces/` layout (relative `pg_tblspc` links), set PostgreSQL account ownership, and start only after verifying configuration, ports and the intended recovery target. Never extract over a running cluster.

### Agent mTLS enrollment and rotation

Backend configuration: `AgentSecurity:Mtls:Enabled=true`, `LifetimeDays` (1–90, default 30; or `Lifetime` as an explicit `TimeSpan` between `00:01:00` and `90.00:00:00`), and one issuer source: absolute `IssuerDirectory`, or absolute `IssuerPfxPath` with its password supplied at runtime via `AGENT_MTLS_ISSUER_PASSWORD`. With `IssuerDirectory` the bootstrap install step generates the CA once into that directory (`issuer.pfx`, `issuer-password.txt`, `issuer.cer`, each private file 0600) and the API reads the password from the directory, so a fresh install needs no PKI setup; an existing issuer there is never regenerated, and an explicitly configured `IssuerPfxPath` always wins. Back the issuer directory up with the server data: losing it means every enrolled agent must re-enroll against a new issuer. The server signs CSRs only for the authenticated caller's agent/tenant/credential generation, with client-auth-only usage. Private agent keys never leave the agent. TLS client certificate headers from proxies are not trusted.

The online Linux installer enrolls the client certificate and configures the systemd credential automatically. For manual enrollment, stop the service and run `certificate enroll /var/lib/backup-platform-agent/identity` as `backup-agent`. The PFX password comes from the file named by `AGENT_MTLS_CERTIFICATE_PASSWORD_FILE` (created with a random 32-byte password when it does not exist yet) or, if that is unset, from `AGENT_MTLS_CERTIFICATE_PASSWORD` (at least 12 characters). The command acquires the existing exclusive enrollment lock and atomically writes an encrypted owner-only `client-certificate.pfx`. Set `AGENT_MTLS_CERTIFICATE_PATH` to that absolute path and `AGENT_MTLS_CERTIFICATE_PASSWORD_FILE` to the password file, then restart. Prefer the file to the environment: an environment value is inherited by every child process the agent starts.

- **Windows:** the password file is a machine-scope DPAPI blob (written by the command), so a copy taken off the machine is useless. Never put the password in the service's registry `Environment` value: `HKLM\SYSTEM\CurrentControlSet\Services\BackupAgent` is readable by every local user. Keep `AGENT_MTLS_CERTIFICATE_PATH` and `AGENT_MTLS_CERTIFICATE_PASSWORD_FILE` (paths only) there.
- **Linux:** keep the password in a root-only 0600 file and pass it with a systemd credential: `LoadCredential=mtls-pfx-password:/etc/backup-platform-agent/mtls-pfx.pass` and `Environment=AGENT_MTLS_CERTIFICATE_PASSWORD_FILE=%d/mtls-pfx-password`.

`AgentSecurity:Mtls:RequireCertificate=true` (Traefik compose: `AGENT_MTLS_REQUIRE_CERTIFICATE=true`) makes every agent route, including the push hub, authenticate by client certificate only: a bearer credential alone, a missing certificate, a certificate from another issuer, or a certificate of a revoked or rotated credential is answered 401, and a certificate always decides the identity, never an accompanying bearer. Only `POST /api/agent/certificate/enroll` and `GET /api/agent/me` accept a bearer credential without a certificate during first-time bootstrap, and once an agent obtains or presents a valid certificate the server marks it certificate-bound so bearer-only requests are refused on those bootstrap routes too. Enable it only after every agent holds a certificate; an agent without one cannot reach the backend. While running, the agent automatically renews its certificate in-process at two-thirds of its lifetime (authenticated by the current certificate, persisted atomically to `AGENT_MTLS_CERTIFICATE_PATH`, and swapped across HTTP and push connections without restarting the service); an already-expired certificate with this setting on needs re-enrollment of the agent.

For rotation, stop the service and run `certificate rotate /var/lib/backup-platform-agent/identity`. This durably saves a pending credential, requests a fresh certificate, saves the new encrypted PFX, proves possession through `/api/agent/credential/confirm`, and promotes the credential. An interrupted rotation is resumable by rerunning the command; do not restart until it succeeds. The old certificate stops authenticating when its credential generation is revoked. Every certificate request also rechecks live agent activity, tenant ownership and credential state; disabling/revoking an agent takes effect immediately. Certificates expire, so rotate before expiry and renew the issuer before its validity would truncate a new client certificate.

### External secret storage

Backend `Secrets:Provider` selects `Database` (default), `Vault` or `AwsSecretsManager`. Vault uses KV v2 with `Secrets:Vault:Endpoint` (HTTPS), `Mount` (default `secret`) and `Prefix` (default `backup-platform`); supply `VAULT_TOKEN` at runtime. AWS uses `Secrets:Aws:Region` and `Prefix` (default `backup-platform/`) with runtime `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, and optional `AWS_SESSION_TOKEN`. Environment credentials are resolved for every operation, so a deployment can rotate them without reusing a cached token; restart a process when its inherited environment changes.

External stores receive **Data Protection ciphertext**, not plaintext credentials. Preserve the backend Data Protection key ring and keep its access separate from Vault/AWS access. Existing tenant/agent-bound reference authorization remains unchanged. Switching providers does not migrate existing ciphertext automatically: migrate it through approved deployment tooling before switching a populated system. Vault deletion soft-deletes the current KV version; AWS uses a seven-day recovery window. Grant only the configured prefix's read/write/delete operations and avoid logging provider request bodies. Never check provider tokens, PFX passwords or AWS credentials into configuration.

## Full-system e2e (`scripts/e2e`)

GitHub Fast CI runs fast backend, frontend, E2E static, advisory and image-guard checks on pull requests; Nightly CI runs the full CI including the integration project nightly and on manual dispatch.
The Playwright E2E workflow runs S1, S2 (default and sinks) and S5 on manual dispatch only; run them locally with `e2e/run-browsers.sh`.
S2 uses separate default and real-sink stacks, keeping their feature flags and
mail transport isolated; S3 and S4 still require the lab VMs.

A Python scenario harness for a lab with the real stack and agents: Linux and Windows agents, MinIO (HTTPS), Samba, SFTP, PostgreSQL and SQL Server sources. It enrolls agents, creates tenants, users, plans and storage connections, then runs backup, restore and compare matrices plus pause/resume, kill, outage, quota, revoke, authorization, notification and UI scenarios. Results go to `docs/test-environment/results.jsonl` (git-ignored, with the lab state and credentials).

- Compose files: `e2e/compose/docker-compose.e2e.override.yml` (stack) and `e2e/compose/docker-compose.e2e-targets.yml` (MinIO, Samba), with `.env.e2e` (git-ignored: `PUBLIC_HOST`, target credentials, optional `GOOGLE_*`).
- `bootstrap.py`, `enroll.py`, `connections.py`, `plans.py` prepare the lab; `matrix.py`, `ops.py`, `resilience.py`, `quota.py`, `revoke.py`, `mtls.py`, `central.py`, `webrtc.py`, `selfupdate.py`, `files_providers.py`, `authz_notify_ui.py` run scenarios (`acceptance.py` runs a bounded startup readiness check against `/api/auth/antiforgery` with accurate error reporting without scenario retries, then runs enrollment, role-denied, `mtls.py`, `central.py`, `webrtc.py`, `selfupdate.py` and then the 27-cell matrix); each takes an optional name filter. `lab-central-mtls.py` (once, before recreating the api with the compose override) writes `E2E_TENANT_A`/`E2E_MTLS_ISSUER_PASSWORD` to `.env.e2e` and creates the agent-certificate issuer CA; `configure-agents.py` also mounts the Samba share on Fedora for Central storage. `mtls.py` talks to the backend's own TLS endpoint on `:5253` (Kestrel sees client certificates; nginx does not). `webrtc.py` downloads a local-volume artifact through the UI in headless Chromium (`browser.py`, stdlib CDP driver; only the native save dialog, STUN and the host-candidate address are adapted to the lab) and compares the bytes the agent's WebRTC data channel delivers with the artifact size and SHA-256. `selfupdate.py` installs a throwaway update-capable Fedora agent with `install-agent.sh`, then checks that a tampered manifest is refused (by the api at publish time and by the agent on disk) and that a signed one updates the agent to 1.0.1 online; it needs `lab-selfupdate.py` once (release signing key, trusted by the api via the compose override; then recreate the api), `dotnet`/`go` on this PC to build the 1.0.1 package (cached in `docs/test-environment/agent-builds`), and `pip install cryptography`. `update-agents.py` replaces the agent binaries on the VMs after a rebuild.
- `setup-vms.py` makes the shared VM state repeatable: it trusts the lab stack and MinIO certificates on the Windows VM and sets the SFTP account password from `E2E_SFTP_PASSWORD` in `.env.e2e` (or `fedora.sftp_password` in the state file), recording it in `state.json`.
- `acceptance.py` also runs `large.py` after the 27-cell matrix. Before an unfiltered run, seed the Fedora `e2e_big` database from this checkout with `ssh virtual-fedora 'sudo bash -s' < scripts/e2e/seed-large-fedora.sh`; a matching name filter runs only the selected scenarios. The large cell records backup and restore durations, progress and pauses, and verifies restored data.
- Windows self-update has a separate opt-in scenario: `E2E_WINDOWS_SELFUPDATE_HOST=<disposable-elevated-ssh-host> E2E_WINDOWS_SELFUPDATE_ISOLATED=yes python3 scripts/e2e/selfupdate.py --windows`. It requires a dedicated backend with an empty Windows release store, the e2e signing key trusted by that backend, a Windows host that trusts its TLS certificate and has no `BackupAgent` service or update task, and a local .NET SDK able to publish `win-x64`. It installs and removes a throwaway service and checks signed activation and identity continuity; afterwards it deletes the release it published, so it can be repeated. This scenario does not cover tampered manifests on Windows.
  The dedicated backend is `e2e/compose/docker-compose.e2e-isolated.yml` layered last under its own project name (own containers, host ports, database and volumes). Its own checkout (or worktree) needs a `.env.e2e` copied from the lab one with different `POSTGRES_PORT`, `API_PORT`, `FRONTEND_PORT`, `FRONTEND_HTTP_PORT` and new `E2E_MTLS_PORT` and `E2E_API_CONTAINER` (the container `selfupdate.py` runs `docker exec` in), and its own `docs/test-environment/state.json`. Run `docker compose -p bpe2e-iso --env-file .env.e2e -f docker-compose.yml -f e2e/compose/docker-compose.e2e.override.yml -f e2e/compose/docker-compose.e2e-isolated.yml up --no-start --build`, copy the lab's `cert.pem` and `key.pem` into the new `frontend_certs` volume so the Windows host's existing trust applies, `up -d`, then `bootstrap.py` and `plans.py` there. Remove it with `down -v` afterwards. The ssh host must allow PowerShell scripts (`-ExecutionPolicy Bypass` is passed) and run elevated.
- `gdrive.py` runs connect (prints a Google consent URL and waits for a human), test, capacity, backup + restore with tree hash compare, multi-destination, retention delete and disconnect against the connection "E2E Google Drive" (OAuth client of type Web, redirect `http://localhost:5252/api/platform/google-drive/oauth/callback`, test user added on the consent screen). Without a platform OAuth client it exits 2 with `MISSING PREREQUISITE`; setup steps are in ticket 15.
- `claim_load.py` measures the claim path. It seeds 100 tenants and 1,000 protocol agents through the API, saturates the concurrency caps and turns attempts over, then records p50/p95/p99 claim latency, claims per second, successful, empty and capped polls, advisory lock wait and capacity counter wait and hold time as a sanitized Markdown record under `docs/e2e/results/`. It runs against a local stack only and is not part of CI: `python3 scripts/e2e/claim_load.py --small` is the smoke workload, and the committed baseline is rerun with `--baseline --baseline-commit <sha> --measured-commit <sha>`. The after-change run is the same command without `--baseline`; it reads the committed baseline record from `--baseline-report` for the paired comparison and writes `docs/e2e/results/claim-load-after.md`. `--db-command` takes a psql command for the lock and cap samples, for example `docker exec -i postgres psql -U postgres -d backup_platform_dev -At`. Unit tests run with `python3 scripts/e2e/test_claim_load_report.py`.

## Playwright E2E (`e2e/`)

`e2e/` holds the Playwright UI suites (not the Python harness above). Install once with `cd e2e && bun install --frozen-lockfile && bunx playwright install chromium`; the config launches `/usr/bin/chromium` through `e2e/chromium-isolated.sh` unless `CHROMIUM_PATH` is set (the wrapper puts Chromium in its own `pasta` network namespace so host link/address events cannot cause `ERR_NETWORK_CHANGED`; it falls back to plain Chromium without `pasta` or with `E2E_NETNS=0`; on a failed run `e2e/test-results/netdiag/` keeps one NetLog per browser launch, timestamped host and in-namespace `ip monitor` output and a clock calibration line, and is deleted on a pass), runs one worker with no retries, and trusts the self-signed certificate. Each stack script brings up its own Compose project and seeds a state file; the specs read it through `E2E_STATE_FILE`. `.github/workflows/playwright.yml` (manual dispatch only) is the reference for the exact environment of each slice. Run the stack script from the repository root, then the specs from `e2e/`:

| Slice | Stack script (compose project) | Specs | `E2E_STATE_FILE`, `E2E_BASE_URL`, `E2E_API_URL` |
|---|---|---|---|
| S1 auth | `bash e2e/auth-stack.sh` (`bps1`) | `tests/s1` (also set `E2E_MAILPIT_URL=http://127.0.0.1:8026`) | `.state-auth.json`, `https://localhost:6273` |
| S2 default | `bash e2e/up.sh` (`bpe2e`; creates `.env.e2e` with `POSTGRES_PORT=5433` if missing) | `tests/s2/pages.spec.ts tests/s2/platform.spec.ts tests/s2/settings.spec.ts tests/s2/storage.spec.ts` | `.state.json` (default), `https://<PUBLIC_HOST>:5173` |
| S2 sinks | `bash e2e/s2-stack.sh` (`bps2`) | `tests/s2/s2-sinks.spec.ts` | `.state-s2.json`, `https://localhost:7473` |
| S5 | `bash e2e/s5-stack.sh` (project `bps5-<worktree-id>`, derived ports `FRONTEND_PORT`, `FRONTEND_HTTP_PORT`, `POSTGRES_PORT` and subnet `S5_NETWORK_PREFIX=<derived>`; all overridable via the environment) | `tests/s5 tests/s5-real` | `.state-s5.json`, `https://localhost:$FRONTEND_PORT`, plus `E2E_MINIO_CONTAINER`, `E2E_POSTGRES_CONTAINER` from `bash e2e/s5-stack.sh env` |

Run a slice as, for example, `mapfile -t s5_env < <(bash e2e/s5-stack.sh env); (cd e2e && env "${s5_env[@]}" bun run test tests/s5 tests/s5-real)`. Override `COMPOSE_PROJECT_NAME`, `FRONTEND_PORT`, `FRONTEND_HTTP_PORT`, `POSTGRES_PORT` or `S5_NETWORK_PREFIX` to run S5 next to another worktree's stack; `bash e2e/s5-stack.sh down` removes only that project. `E2E_POSTGRES_CONTAINER` is used by `global-setup.ts` and `tests/s1/helpers.ts` to clear login throttle entries. All stack scripts mount the shared `e2e/compose/docker-compose.e2e-storage.yml` volume at `/app/e2e-storage` and register it as a Central storage area in `seed.ts`. The S2 default stack takes its admin password from `BOOTSTRAP_ADMIN_PASSWORD` in `.env.e2e`; CI writes `PUBLIC_HOST=localhost` there. `e2e/tests/s3` and `e2e/tests/s4` need the lab VMs and are not run by the workflow; see [`docs/e2e/PLAN.md`](../docs/e2e/PLAN.md). A failed CI run uploads `e2e/playwright-report/` and `e2e/test-results/` as the `playwright-<slice>` artifact.

S2 sink address overrides (defaults work on the compose network; CI sets `S2_SINK_HOST=192.168.122.1` after adding that loopback alias):

| Variable | Default | Used for |
|---|---|---|
| `S2_SINK_HOST` | `172.36.0.1` | Certificate SAN and SMB NAS host |
| `S2_S3_HOST`, `S2_S3_PORT` | `minio`, `9000` | S3 endpoint in `tests/s2` |
| `S2_SFTP_HOST`, `S2_SFTP_PORT` | `sftp`, `22` | SFTP endpoint in `tests/s2` |
| `S2_SFTP_SCAN_HOST`, `S2_SFTP_SCAN_PORT` | `127.0.0.1`, `2222` | Host-side `ssh-keyscan` for the SFTP fingerprint |
| `S2_MINIO_HOST`, `S2_MAILPIT_HOST`, `S2_WEBHOOK_HOST` | `bps2-minio`, `bps2-mailpit`, `bps2-webhook` | Compose DNS names in `s2-sinks.spec.ts` |
| `E2E_MAILPIT_URL`, `E2E_WEBHOOK_URL` | `http://127.0.0.1:8027`, `http://127.0.0.1:8028` | Host-side Mailpit and webhook control APIs |

S5 real-agent browser route (required for `tests/s5-real` WebRTC direct downloads from the agent container):

| Variable | Default | Used for |
|---|---|---|
| `E2E_NETNS_ROUTE` | unset | CIDR added inside the Chromium `pasta` namespace to reach the compose bridge (set to the S5 `S5_NETWORK_PREFIX.0/24`, e.g. `10.97.0.0/24`); no mDNS flag needed |
| `AGENT_CENTRAL_SCOPE` | tenant id from `realWorld()` | `Agent:Backup:CentralStorage:TenantScope` of the enrolled `s5-agent` container |

## `/tmp` policy

`/tmp` is only for disposable runtime output:

- runtime files,
- staging,
- generated artifacts,
- temporary credentials,
- disposable container data.

A script needed more than once belongs in `scripts/`.

## Session continuity

Before creating a helper:

```text
script already under scripts/?
yes -> reuse/update
no -> will this be reused?
yes -> create under scripts/
no -> /tmp is acceptable
```

## Windows VM

- Address: from your SSH config (`ssh -G virtual-win11`)
- Preferred access: OpenSSH alias `virtual-win11`
- Fallback: `WINDOWS_SSH_USER` (and optional `WINDOWS_SSH_HOST`)
- No password or private key is embedded in scripts.

```bash
scripts/windows/ssh-vm.sh -- echo hello
scripts/windows/run-powershell.sh --command '$PSVersionTable.PSVersion'
scripts/windows/check-vm.sh
scripts/windows/copy-to-vm.sh local-file 'C:\Temp\remote-file'
scripts/windows/test-agent-service.sh status
```

`windows-tests` must run in the interactive console session: over plain SSH, DPAPI (`CurrentUser`) is refused and 20+ unrelated tests fail. `scripts/windows/run-windows-tests-interactive.sh [--filter VSTEST_FILTER] [--results-dir DIR] [--plain-ssh]` builds the project here, ships it to `C:\e2e\wintest-<id>`, runs `C:\dotnet-sdk\dotnet.exe test` through a one-shot `-LogonType Interactive` scheduled task for the logged-on console user, prints the log and exit code, and removes the task and directory. The console user must be logged on (`ssh virtual-win11 query user`). The session is not elevated, so `WindowsAdminFact` tests skip. `--plain-ssh` runs the same dll in the SSH session instead, to show the DPAPI-only difference.

## Credentials

Local connection values live in the private file:

```text
docs/test-cred.yaml
```

The file is YAML with `local` and `windows11_vm` blocks, each holding `mssql` and PostgreSQL entries with `host`, `port`, `user`, and `password`. The dev stack also writes its accounts to `docs/local-development-accounts.yaml`. Override the path with `BP_CREDENTIAL_FILE` or `BP_DEV_ACCOUNTS_FILE`. The scripts parse these files with PyYAML (`pip install pyyaml`).

Rules:

- do not modify `docs/test-cred.yaml`,
- do not add it to Git,
- do not copy its contents into tracked files,
- do not hardcode passwords/secrets in scripts,
- do not print secrets to logs/console.

Scripts load it only at runtime through `scripts/lib/common.sh`:

```bash
source scripts/lib/common.sh
load_local_env
```

Successful setup only reports neutral status lines such as:

```text
MSSQL environment configured
PostgreSQL environment configured
Windows VM configuration loaded
```

## Database checks

```bash
scripts/database/test-postgres.sh
scripts/database/test-mssql.sh
scripts/database/check-databases.sh
```

The disposable database wrapper requires cached PostgreSQL 18 and SQL Server 2025 images, Docker, OpenSSL and Python. It creates fresh credentials, binds Docker-assigned ports to loopback, and removes its containers and runtime files on exit. PostgreSQL runs with `fsync=off`; never use it for durable data.

```bash
scripts/database/with-disposable-databases.sh -- ./scripts/database/check-databases.sh
scripts/database/with-disposable-databases.sh --restore -- ./scripts/integration/run-mssql-tests.sh --provider --agent --restore
scripts/database/with-disposable-databases.sh --postgres-only -- ./scripts/integration/run-postgres-tests.sh   # fsync-off PostgreSQL only, no MSSQL
```

`--postgres-only` is the fast way to run the full PostgreSQL suite (≈ 5.7 min versus ≈ 9 min against a durable `fsync=on` server, because
every `DROP DATABASE` forces an immediate checkpoint).

Random sample databases for backup/restore by hand (laptop Docker + Windows VM SQL Server and PostgreSQL; only `bpsample_*` names are ever touched):

```bash
scripts/dev/sample-databases.sh create [--target local-mssql|local-pg|vm-mssql|vm-pg|all] [--count N]
scripts/dev/sample-databases.sh list|drop [--target ...]
```

## Test entry points

```bash
scripts/integration/run-integration.sh                           # affected integration slices by changed paths (--full for entire suite)
scripts/integration/run-backend-tests.sh                         # default fast development feedback; no PostgreSQL
scripts/integration/run-backend-tests.sh --project unit --filter 'FullyQualifiedName~Retention'
scripts/integration/run-backend-tests.sh --project agent --filter 'FullyQualifiedName~DeleteReplica'
scripts/integration/run-backend-tests.sh --connectivity          # all unit/architecture/agent tests
scripts/integration/run-postgres-tests.sh --filter 'FullyQualifiedName~RetentionAudit|FullyQualifiedName~AgentReplicaDeletionAudit'
scripts/integration/run-postgres-tests.sh                        # intentional full PostgreSQL selection
scripts/integration/run-mssql-tests.sh
scripts/integration/run-mssql-tests.sh --provider --agent --restore
scripts/integration/run-full-acceptance.sh
scripts/integration/run-full-acceptance.sh --configured
git ls-files '*.cs' '*.py' '*.sh' '*.ps1' | python3 scripts/ci/check-no-comments.py   # local lint: no code comments
bash scripts/ci/check-no-comments.test.sh                       # no-comments guard self-test
```

The default development loop runs all backend unit and architecture tests, plus Agent tests excluding the existing
`ConnectivityServiceTests` external-connectivity selection. It does **not** start PostgreSQL acceptance or infer
which tests cover changed files. Choose the feature's PostgreSQL slice explicitly when database behavior changes;
before acceptance, intentionally run the full relevant suites, including the safety regressions.

`--project unit|architecture|agent` runs only that named project; `--filter` requires an explicit project and is
passed unchanged to `dotnet test`. A named Agent project has no connectivity exclusion: use an explicit filter
for a focused selection or run it unfiltered for the entire Agent suite. Build/restore is project-scoped, including
its required dependencies, rather than a full-solution build.

Both backend and PostgreSQL runners build current Release output by default. Add `--no-build` **only** after a
successful build of the matching test project/dependencies and before any further relevant edits. It is an
explicit reuse option, not an automatic optimization or an assertion that binaries are current. No runner removes
or weakens tests; every selected test must execute and pass through the shared TRX verifier.

### PostgreSQL provider tests (`Category=PostgreSqlProvider`)

The PostgreSQL Full Backup/Restore provider tests run real client tools against the disposable PostgreSQL 18 Testcontainers server. Docker must be available to the test process. The provider fixture uses its password-authenticated superuser and creates uniquely named databases and roles.

- `BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY`: absolute directory containing runnable PostgreSQL 18 `pg_dump` and `pg_restore`. If unset, absolute directories in `PATH` are searched. Physical tests also need matching-major `pg_basebackup`, `pg_verifybackup`, and `pg_waldump` (used by `pg_verifybackup`), plus replication access and available WAL senders on the server.
- `BACKUP_PLATFORM_TEST_POSTGRES_OLD_TOOLS_DIRECTORY`: **required** absolute directory containing runnable older `pg_dump` and `pg_restore` for the version-refusal tests; PostgreSQL 16 clients work against the PostgreSQL 18 server.

Install both versions separately using your platform's PostgreSQL packages or isolated client distributions; binaries and their shared libraries must be compatible with the host. For a direct `dotnet test` run, export both directory variables and, if the current clients need non-system shared libraries, include their library directory in `LD_LIBRARY_PATH`. For example, with isolated installations at `$HOME/.local/pg18` and `$HOME/.local/pg16`:

```bash
export BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY="$HOME/.local/pg18/bin"
export BACKUP_PLATFORM_TEST_POSTGRES_OLD_TOOLS_DIRECTORY="$HOME/.local/pg16/bin"
export LD_LIBRARY_PATH="$HOME/.local/pg18/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
```

The integration script loads these conventional directories and the PostgreSQL 18 library directory when present; explicit environment values take precedence. Docker-based client wrappers must expose the test server and archive paths to the container and propagate its authentication environment; pulling an uncached image may exceed the provider's client-version probe timeout. The agent separately finds its tools through `Agent:Backup:PostgreSql:ClientToolsDirectory` (absolute directory) or `PATH`.

PostgreSQL fixtures migrate one private schema template per test process, then clone a separate database for each
fixture. Tenant rows, transaction/lease state and migration changes never share a database between fixtures.
The source rejects connections after migration, so a migration round-trip or cleanup in one clone cannot mutate
later clones. Normal process exit drops the template; forced termination may leave test databases, as before.

Frontend tests use two `vmThreads` workers to reuse expensive jsdom environments while retaining file isolation.
Run `bun run test` from `backup-frontend`, or append a test-file path for an explicit focused selection.
These startup optimizations do not remove cases or change full-acceptance filters.
Tests of frozen features (VSS, Linux snapshots, SMS, size anomaly, external secrets, SMB) are excluded from default backend runs;
`scripts/integration/run-frozen-tests.sh [--no-build]` runs them (unit, agent, integration).

Storage connections smoke (real Central backup -> download -> restore,):

```bash
scripts/integration/run-storage-connections-smoke.sh
scripts/integration/run-storage-connections-smoke.sh --no-build
```

Agent service install/uninstall operations reuse:

```text
backup-backend/deploy/windows/
```

`scripts/windows/test-agent-service.sh` is only an orchestration wrapper.

Test runners capture TRX and require an executed, entirely passing selection. Missing evidence, zero selected
tests, skipped/partial tests and failures are rejected even when `dotnet test` returns zero.
`run-full-acceptance.sh` covers database/backend/MSSQL/restore suites. Its optional Windows checks only prove
infrastructure, Running/automatic service state, encrypted-file presence and HTTP reachability, **not**
DPAPI decryptability, Agent authentication, heartbeat, capabilities or frontend Online.

```bash
python3 scripts/integration/test-script-contracts.py
python3 scripts/integration/test-script-contracts.py --windows
```

The local contract self-check invokes the actual backend/PostgreSQL runner scripts with a disposable fake
`dotnet` executable to prove argument routing, help/error exits, explicit build reuse, failure propagation and
TRX rejection. It performs no .NET builds or database tests and does not substitute for the selected real suites.

The Windows contract selection uses the real configured SSH VM: remote errors must propagate, streamed
PowerShell scripts must finish without stdin EOF, literal arguments must not execute, and a binary SFTP transfer
must preserve exact bytes, refuse implicit overwrite and allow explicit `--force` replacement.
`copy-to-vm.sh` uses native SFTP through `ssh-vm.sh`'s shared security options, checks SHA-256 before moving the
staging file, and never changes an existing destination without `--force`.

## Real enrollment acceptance

Reuse `scripts/windows/Onboarding-Smoke.ps1` through `run-powershell.sh --file`, not a copied installer.
It supports `prepare`, `stage`, `install`, `verify`, `uninstall`, `reinstall`, `purge` and `cleanup`.
Use a fresh direct ProgramData child `BackupAgentSmoke-<12 lowercase hex digits>`; `prepare` refuses an existing
service and marks an administrator-only owned root. Copy the published ZIP and disposable trusted TLS certificate
with `copy-to-vm.sh`, then `stage`. Its binary folder deliberately contains spaces to exercise real SCM quoting.
`install` reads a protected runtime token JSON, calls the actual Agent.Host enrollment CLI and deletes that token
file afterward. Default `uninstall` checks preservation; `reinstall` uses the saved identity without a token;
`purge` explicitly checks removal. `cleanup` removes only the owned smoke root and its disposable trust anchor.

For Linux, `scripts/integration/enroll-agent.sh` calls the real published CLI using an owner-only token JSON.
It never echoes the token; `--certificate` adds explicit test trust via `SSL_CERT_FILE`, not a validation bypass.

Prove authenticated backend behavior after starting either platform, rather than treating an encrypted file or
a successful HTTP HEAD as enrollment success:

```bash
python3 scripts/integration/check-enrolled-agent.py \
  --server https://localhost:<api-port> \
  --credentials-file <0600-smoke-login-json> --certificate <trusted-smoke-certificate> \
  --tenant-id <tenant-id> --token-id <token-id>
```

The checker uses real cookie login/antiforgery, authorized token status and Agent details. It requires a consumed
token linked to the intended Agent, Active/Online state, a heartbeat and synchronized capability metadata.
After restart, pass `--expected-agent-id <same-id>` and `--heartbeat-after <UTC-checkpoint-after-restart>` so stale
Online state cannot satisfy acceptance. A bounded timeout fails safely; it is not success or a silent skip.
Drive **Agents → Add Agent** in the real browser as well, confirm token clearing and Online, and check the same
AgentId after restart. Assign the smoke user an explicit tenant Admin membership; PlatformAdmin alone is insufficient.

These are acceptance helpers, not a package downloader, production installer wrapper or systemd installer.

### A1 Windows lifecycle acceptance

On top of a running `scripts/frontend/run-download-smoke.sh` stack (its owned Windows service, tenant and state file), `scripts/windows/run-a1-acceptance.sh SERVER CERTIFICATE STATE_FILE WINDOWS_ROOT [--only SCENARIO]`
creates isolated `bp_a1_win_*` databases on the VM's SQL Server and runs: service/DPAPI, heartbeat/capability sync, Full Backup with stored-file SHA-256, restore discovery, NewDatabase restore with content proof,
cancellation of a running ~648 MB backup, service restart during a run and a real network cut (libvirt `domif-setlink` on the `win11` NIC, so it needs libvirt access; a Windows Firewall rule does not cut established connections).
It prints one PASS/FAIL JSON line per scenario and drops only its own databases. Stop the stack with SIGTERM to the `run-download-smoke.sh --configured` process so it uninstalls the owned service.

### Windows Agent on the persistent dev stack (A1)

```bash
export BP_DEV_PUBLIC_HOST=192.168.122.1                 # libvirt host IPv4: adds it to the dev certificate SAN and the TLS listener (opt-in; restart the dev API and Agent after the first use)
scripts/dev/start.sh
scripts/windows/dev-windows-agent.sh install            # publish win-x64, enroll 'dev-windows-agent' into the dev tenant, trusts the dev certificate on the VM
scripts/windows/run-a1-acceptance-drive.sh              # Windows Agent -> Google Drive: backup, ReadBack, download, restore, service restart and cancel during upload, delete
scripts/windows/dev-windows-agent.sh uninstall          # removes the owned service, identity, trusted certificate and files
```

Needs a connected Drive connection (`ACCEPTANCE_CONNECTION_NAME` selects one by name). Revoking one Google Drive connection invalidates every token of the same Google account and OAuth client, so disconnect only the last connection you intend to keep using.

### Installer packages on the persistent dev stack

```bash
scripts/dev/publish-agent-dist.sh        # stages backup-agent-win-x64.zip and backup-agent-linux-x64/arm64.tar.gz (official release layout, numeric version 0.0.0; BP_AGENT_VERSION overrides) in $BP_DEV_HOME/agent-dist
BP_DEV_PUBLIC_HOST=192.168.122.1 scripts/dev/start.sh   # start.sh passes AgentDistribution__PackagesDirectory and __PublicBaseUrl to the API
```

The Windows setup wizard cannot be built on Linux (Inno Setup runs on Windows; see `backup-backend/deploy/windows/installer/BackupAgentSetup.iss` for the `ISCC` command). To offer it on the dev stack, copy the built or released `.exe` into `$BP_DEV_HOME/agent-dist/backup-agent-win-x64-setup.exe`; `GET /api/agent-dist/status` then reports `win-x64-setup: true`.

The Add agent dialog then offers the guided and automatic one-line commands. The development certificate must be trusted on the target machine (the Windows VM helper already trusts it; for a Linux guest add `$BP_DEV_HOME/cert.pem` to its CA store). The enrollment endpoint currently accepts only numeric agent versions, so prerelease labels cannot be used here.


## Browser smoke environment

```bash
scripts/frontend/browser-smoke-env.sh [--no-build]
```

Starts a disposable real stack (fresh PostgreSQL database from `BACKUP_PLATFORM_TEST_CONNECTION_STRING`, EF migrations,
bootstrapped `smoke.admin` PlatformAdmin with a generated password, HTTPS backend API, Vite dev server with the `/api`
proxy). It prints `SMOKE_FRONTEND_URL`, `SMOKE_API_URL`, `SMOKE_AGENT_URL`, `SMOKE_CERTIFICATE_FILE`,
`SMOKE_STATE_FILE` (non-secret database/PID ownership metadata) and
`SMOKE_CREDENTIALS_FILE` (a 0600 JSON file, never echoed). Readiness requires actual HTTP 200 from both API and UI,
not only running processes. It runs until interrupted; on exit it stops both processes, drops the database and
deletes the runtime directory. Start it as a named service (ready log `SMOKE_READY`) and drive the frontend URL.
For a Windows VM opt in with `BP_SMOKE_PUBLIC_HOST=<host IPv4 reachable by VM>`; this binds the API to all interfaces
and adds that IPv4 to the certificate SAN. Default remains loopback-only. Import the disposable certificate through
the owned Windows smoke helper and remove it during cleanup; never disable certificate validation.

Stop with Ctrl+C or SIGTERM to the process ID in `SMOKE_STATE_FILE` so its cleanup trap can run. Original signal/
failure exit codes are preserved (SIGTERM is 143), while runtime files are still removed; database cleanup failure
is reported as failure, not silently accepted. A forced SIGKILL/process-tree kill cannot guarantee trap execution.
In that case the protected state file identifies the exact owned database for recovery; never drop every
`bp_smoke_*` database or delete unrelated runtime roots.

## R1 isolated restore verification smoke

```bash
scripts/frontend/run-r1-smoke.sh [--no-build] [--acceptance-only] [--windows] [--only SCENARIO...]
```

Starts disposable MSSQL + PostgreSQL containers and the owned browser stack (fresh platform database, HTTPS API, Vite), enrolls three real Linux Agents
(SQL Server with a good and a wrong credential, PostgreSQL with a superuser for backups and a **CREATEDB-only** `bp_r1_verifier` role for verification, and a
PostgreSQL agent whose staging volume is a 6 MB tmpfs inside `unshare -Urm`), takes real Full backups into central storage and runs
`scripts/frontend/r1-acceptance.py`: healthy/bit-flipped/truncated/missing artifacts, wrong credential and unreachable server, insufficient staging capacity,
cancel then retry, SIGKILL of the agent mid-verification, a stopped database server (failed cleanup, backoff, operator retry), an API restart during a
verification, a PostgreSQL replace restore's `bp_old_*` rollback copy (kept, removed only by an administrator who repeats its name after the guarded
retention, a decoy `bp_old_*` untouched), tenant isolation and roles. `--windows` additionally installs an owned Windows service Agent on the VM
(same `Onboarding-Smoke.ps1` root rules as the download smoke) and runs healthy/corrupt/service-restart scenarios against the VM's SQL Server.
Only databases named `bp_r1_*` and the platform's own `bp_verify_*` / `bp_old_*` databases of that run are ever created or dropped. Agents run under a
supervisor so `kill -9` is a real crash; PostgreSQL client libraries are only exposed to `pg_dump`/`pg_restore` through wrappers. Without `--acceptance-only`
the stack stays up after the API acceptance (`R1_SMOKE_READY`) for the real-browser smoke; set `BP_R1_LOG_DIR` to keep agent logs when a run fails.

## Quota browser smoke fixture

```bash
python3 scripts/frontend/quota-smoke-fixture.py --server "$SMOKE_API_URL" --certificate "$SMOKE_CERTIFICATE_FILE" \
  setup --credentials-file "$SMOKE_CREDENTIALS_FILE" --state <0600-state-file>
python3 scripts/frontend/quota-smoke-fixture.py --server ... --certificate ... publish --state <state-file> --bytes 2000000000
python3 scripts/frontend/quota-smoke-fixture.py --server ... --certificate ... quota   --state <state-file>
```

Used on top of `scripts/frontend/browser-smoke-env.sh`. `setup` creates, through the real platform/tenant APIs, a tenant, a tenant Admin user
(login/password only in the 0600 state file), an enrolled protocol-only agent and a `Queue` backup job. In the browser the PlatformAdmin assigns a
plan (Platform → Tenant → Plan ata) and the tenant Admin presses "Şimdi çalıştır". `publish` plays the agent for one Pending run and completes it
with a synthetic artifact of `--bytes` bytes (metadata only: no SQL Server, no file), so usage can be driven to any level without a huge backup.
`quota` prints the tenant's own `GET /storage-quota` view. A browser profile shares cookies across tabs: sign out of one account before signing in as
the other. Nothing here is a production agent, provider or database writer.

The fixture syncs the bounded-upload capability and refuses synthetic metadata larger than a claimed hard-quota bound.
A fresh counted job under a finite hard policy starts without a reservation. The current protocol-only fixture cannot call the measured-size decision endpoint,
so use an explicit WarnOnly policy or unlimited override for synthetic publication, then restore the hard policy before exercising reservations.
Hard-quota decisions are verified separately by PostgreSQL integration tests.

## Secure download verification (M4)

```bash
scripts/integration/run-download-tests.sh
scripts/integration/run-download-tests.sh --postgres --no-build
scripts/frontend/run-download-smoke.sh
```

The focused runner selects download unit/Agent tests and PostgreSQL download, existing restore pin and Agent deletion-race regressions.
It uses the shared TRX verifier: zero selections, skipped tests and failures are errors; the full suites are not run.

The real smoke runner reuses the disposable database starters, browser stack, enrollment CLI and Windows onboarding/copy helpers.
It publishes both Agent platforms, creates an explicit tenant Owner with a seeded 20 GB subscription, and executes actual MSSQL
`master` backups: Linux Agent → tenant-bound Central storage, and the Windows VM's Agent service → its own local storage.
Both downloads are authorized through the backend, written with bounded buffers, and checked for exact length, artifact SHA-256
and a completed lifecycle with exact transferred bytes. No synthetic artifact is used.

After `DOWNLOAD_SMOKE_READY`, open `SMOKE_FRONTEND_URL` using the Owner credentials in the private `SMOKE_DOWNLOAD_STATE_FILE`.
Use **Artifacts → backup detail → Download Backup** for both artifacts. Save native browser downloads under the owned
`SMOKE_DOWNLOAD_OUTPUT_DIRECTORY`, independently hash the saved files, and compare with `artifacts.central/local.checksum`
in the state file. The runner stays alive for this browser verification; stop it with SIGTERM/Ctrl+C to uninstall its owned Windows
service, remove the disposable certificate, stop the stack and drop only its owned databases/containers/runtime directories.
It refuses to replace an existing `BackupAgent` service.

`browser-smoke-env.sh --download` can also create just the Owner/token fixture and a registered central storage area.
`download-smoke-fixture.py` exposes `setup`, real-Agent `backup` and bounded `verify` commands; all secrets remain in owner-only
runtime files. `windows/Download-Smoke.ps1` configures only the onboarding-owned service, grants staging access to the SQL service,
no longer injects any database login: the fixtures store the SQL login through the API (`POST .../agents/{id}/database-logins`).
No 20 GB throughput/RSS benchmark is claimed by this small real-backup smoke.



## Production SFTP verification (M7b)

```bash
scripts/integration/run-sftp-smoke.sh
scripts/integration/run-sftp-smoke.sh --no-build
scripts/integration/run-sftp-smoke.sh --provider-only   # disposable real SFTP deletion/failure/restart regressions only
BP_SMOKE_UPLOAD_LIMIT=64000 scripts/integration/run-sftp-smoke.sh   # Faz 2A: the relayed upload is paced to 64 000 B/s and must not finish faster than that allows
```

Disposable integration smoke for backend-relayed SFTP storage:

- Launches a disposable SFTP container (`atmoz/sftp:debian`) with runtime-generated Ed25519 host key, random password, and RSA private key with passphrase in 0600 files.
- No host ports published; pins container bridge IPv4 address and passes exact `/32` via `Backups__Sftp__AllowedPrivateNetworks__0` to backend stack. Loopback/link-local addresses are rejected.
- Exercises tenant API connection lifecycle:
  - Validates password authentication and host fingerprint roundtrip.
  - Tests wrong host fingerprint rejection with `host_key_mismatch`.
  - Tests separate connection with `private-key` authentication and passphrase.
- Real MSSQL mapped backup via Linux Agent selecting the SFTP connection (destination `{"storageProvider":"sftp","storageExecutionLocation":"Backend","isPrimary":true}`).
- Verifies remote file exists, length and SHA-256 match artifact; confirms zero probe/temp leakage.
- Streams backend-relayed download, verifies SHA-256 and byte count against artifact.
- Tests disabled connection and platform admin lock: new backup runs denied (`admission_denied`), existing stored replicas remain available/usable and restorable.
- Tests secret rotation: invalid candidate credential rejected with HTTP 409 (`authentication_failed`), leaves existing credentials functioning; valid credential update succeeds.
- Requests artifact deletion through retention API (`DELETE /api/tenants/{id}/backup-artifacts/{id}`); retention worker removes remote SFTP file, confirms absence and quota reduced to zero.
- Cleans up only owned containers, databases, and runtime directories on exit.
- Windows evidence note: SFTP relay/storage operations are backend-relayed; Agent backup execution is portable. Windows VM onboarding remains documented under `scripts/windows/` and was not fabricated.

## Persistent local development stack (`scripts/dev/`)

Not disposable: state lives in `~/.local/share/backup-platform-dev` (override with `BP_DEV_HOME`), the PostgreSQL database is `backup_platform_dev`
in the existing `postgres` container, and accounts are written once to the git-ignored `docs/local-development-accounts.yaml` (0600).
Back up `$BP_DEV_HOME/dp-keys` together with `$BP_DEV_HOME/cert.pfx` and the password in `$BP_DEV_HOME/secrets.env`
whenever the dev database is backed up: without the ring every stored secret is unreadable and its connection is
flagged for reauthorization. See the dev stack key ring section in `DISASTER_RECOVERY.md`.

```bash
scripts/dev/start.sh [--no-build] [--no-agent]   # idempotent: MSSQL container, DB, migrations, API, seed, Vite, Linux Agent
scripts/dev/status.sh
scripts/dev/stop.sh                              # stops processes + bp-dev-mssql only; keeps every piece of data
scripts/dev/agent.sh start|stop|status
scripts/dev/mssql-test-db.sh create|create-big|verify DB|drop-restored DB
scripts/dev/acceptance.py backup|download|restore|delete|retry|all --provider local|google-drive   # ACCEPTANCE_CONNECTION_NAME selects a Drive connection by name
```

- Frontend `http://localhost:5173` (Vite, `/api` proxied to `https://localhost:7179`); API `http://localhost:5252` (the Google OAuth callback) and `https://localhost:7179` (Agent).
- Google credentials are read from `docs/client_secret_*.json` at API start into the process environment only; `GoogleDrive__FrontendOrigin` allowlists the one
  frontend origin the callback popup may `postMessage` to. In Development only, the callback path is exempt from HTTPS redirection (Google's registered URI is plain `http://localhost`).
- `bp-dev-mssql` is a dedicated container because the shared `mssql` container keeps staging in a root-only Docker volume the host Agent cannot read. Only this stack stops/starts it.
- Dev-only retention override: `DefaultDeleteGracePeriod=10s` so deletion can be exercised by hand (production default: 1 day).

### M7d.3 multi-destination execution

One backup run takes ONE SQL Server backup, hashes it once (one canonical artifact SHA-256) and copies the staged file sequentially to every snapshot destination
(bounded per destination by `DestinationTimeout`, default 6 h). Each destination is uploaded, read-back verified and recorded on its own: a failing or timed-out
destination never touches another's copy, and a verified copy is never rolled back. The staged file is removed only after the last destination.

- Engine success and replication compliance are separate. `BackupRun.Status` stays `Succeeded` while at least one copy is verified; the API adds
  `replication` (`Healthy` / `Degraded` / `InsufficientReplicas` / `Unavailable`, verified vs required vs destinations, per-destination state and failure code) to runs,
  attempts and artifacts. A run with no verified copy fails and publishes no usable artifact; cleanup-only metadata and its destination outcomes remain durable.
- Admission is capability-aware for manual and scheduled runs alike: every run snapshots a destination list, so a job is refused (`agent_multi_destination_unsupported`) unless the agent
  advertises `backup.multi-destination` (executes destination-list snapshots); such a run is also never handed to an agent that lost the capability. A denied scheduled occurrence is recorded once and is never re-run
  automatically; recovery is an operator action (fix the agent/job, then start a run). Occurrences recorded earlier as `multi_destination_execution_not_supported` stay history.
- The relay authorizes every call per destination on the server (`X-Storage-Destination` is only a selector): tenant, agent, attempt lease, snapshot membership, relayed location,
  key layout and current connection state (a disabled connection takes no new upload). Another destination's, tenant's or run's connection is refused.
- Hard quota: a counted first run without size history starts without a reservation. An agent can report the measured size to
  `/api/agent/tasks/{attemptId}/quota-decision` before transfer; the backend reserves counted bytes atomically or fails the run with `QuotaExceeded`
  and returns `quota_exceeded`. Existing agents still need the agent-side flow before they can complete such runs. History supplies the estimate for later runs,
  and the current resolved destinations supply logical or physical multiplicity. The relay independently bounds upload lengths.
  Live runs and retries retain reservations beyond the old TTL; occupied bytes consume their reservation without double charging.
- Before remote PUT, tenant/attempt/connection/key and conservative bytes are persisted as unverified intent replicas. Failed/cancelled completion retains unresolved objects
  even with zero verified copies; successful completion preserves verified copies. Existing retention leases/retries recover after restart, fence stale workers and defer
  cleanup while the upload advisory lock is held. No remote sweep/listing is required for cataloged object cleanup.
- SFTP deletion proves absence of both the final object and its deterministic partial sibling; absent parent/root is idempotent success, never a blanket success for
  permissions, authentication, network or timeout errors. Drive saves its owned file ID before readback and deletes corrupt cataloged objects by identity.
- `Succeeded` remains engine/artifact success; an independent last-24h replication-insufficient metric/alert prevents monitoring it as fully compliant.
  Timeouts remain 6 h per destination (maximum 16 sequential destinations, no aggregate deadline); lease heartbeat and cancellation remain independent.
- Not in this phase: repair, background replica retry, restore source fallback.

Real acceptance against the dev stack (needs the Google Drive connection from `acceptance.py`; starts a disposable SFTP container; restarts only the dev API/Agent):

```bash
scripts/dev/multi-destination-acceptance.sh [--no-build]   # healthy 3 replicas, SFTP down -> Degraded, required 3 -> InsufficientReplicas, then deletes its own artifacts
```

### M7c hardening and operating limits

- Refresh/rotation, OAuth callback and disconnect reuse PostgreSQL tenant locking. All nodes must share PostgreSQL, secret storage and Data Protection keys.
  The lock spans Google HTTP and durable credential persistence; slow Google responses can delay tenant management/quota work. External token rotation
  cannot be atomic with a local secret write: a crash or storage outage can still require reauthorization.
- `reauthorizationRequired` is server-controlled and ordinary configuration updates preserve it. OAuth state is consumed atomically; the Google Drive
  migration Designer now has the full target model matching the snapshot.
- Replica lookup requires tenant/connection/key identity; reupload updates the catalog's complete Drive identity. Replacement uploads preserve the old
  file until commit. Restore relay checks the authenticated target Agent. Staging rejects excess bytes and uses owner-only Unix permissions.
- There is no aggregate/concurrent staging reservation or crash-file sweeper. Use a protected staging volume, restrictive Windows ACLs and operational
  concurrency/free-space monitoring. The current free-space probe does not reliably identify a separately mounted staging volume.
- Completed-object retries verify content, but resumable session/offset state is not persisted across process restarts. Lost completion/session expiry
  and concurrent folder creation can leave duplicate/orphan objects; session-expiry retries have no independent bound.
- Drive reason-code mapping and external-drift telemetry are incomplete. Browser consumers should verify the published SHA-256; streaming can deliver
  bytes before a final integrity failure. Restore checksum verification should remain enabled.
- The earlier `BackendRelayedRestoreSources` migration still has an empty Designer target model; rollback/downgrade remains an operational risk.

Focused PostgreSQL regression command (no MSSQL acceptance suite):

```bash
scripts/integration/run-postgres-tests.sh --filter 'FullyQualifiedName~GoogleDrive|FullyQualifiedName~StorageRelay_RejectsAnotherAgentEvenWithTheCorrectRestoreLease|FullyQualifiedName~StorageConnectionApiIntegrationTests'
```

## Proven lab script commands

Each command below was actually run against disposable containers/stacks and passed, except where a limitation is noted. Disposable runners remove their containers and runtime files on exit.

```bash
bash scripts/ci/check-no-images.test.sh
python3 scripts/integration/test-run-integration.py
python3 scripts/integration/test-script-contracts.py
python3 scripts/bpe-reference/test_vectors.py
bash backup-frontend/scripts/nginx-smoke.sh
bash scripts/database/with-disposable-databases.sh -- bash scripts/database/check-databases.sh
bash scripts/integration/run-storage-connections-smoke.sh
bash scripts/frontend/run-restore-smoke.sh
bash scripts/frontend/run-r1-smoke.sh --acceptance-only
bash scripts/integration/run-sftp-smoke.sh --provider-only
bash scripts/windows/check-vm.sh
bash scripts/windows/run-powershell.sh --command '$PSVersionTable.PSVersion'
bash scripts/windows/copy-to-vm.sh local-file 'C:\Temp\remote-file'
```

Notes and limitations:

- `run-restore-smoke.sh` and `run-download-smoke.sh` stay running after printing `*_SMOKE_READY` by design (the owned stack is kept for browser checks); stop them with SIGTERM so their traps clean up.
- `run-r1-smoke.sh --acceptance-only` records per-scenario PASS/FAIL lines; in the last audit run 23 scenarios passed and the final crash-outage phase failed with `InsufficientDiskSpace`, so treat a green exit code as required, not the PASS lines alone.
- `run-sftp-smoke.sh` without `--provider-only` additionally runs the full SFTP backup/restore smoke; its download verify step timed out in Preparing in the last audit run. Use `--provider-only` for the proven provider tests (7/7). The disposable SFTP image must be cached locally first.
- `run-download-smoke.sh` needs a private `BP_CREDENTIAL_FILE` with working Windows SQL credentials for its Windows agent-local part; without it only the Central part is proven.
- The quota, download and storage fixtures are subcommands of the runners above (`scripts/frontend/*-smoke-fixture.py`); there is no standalone quota runner.
- `backup-frontend/scripts/a11y/audit.mjs` needs a lab state file with a tenant account and an enrolled agent; it was not proven in the audit (setup blocked before the audit ran).
- `scripts/dev/` acceptance flows and the `scripts/e2e/` Python lab harness predate the current two-role user model; their unit tests pass (`python3 scripts/e2e/test_*.py`, compileall and `bash -n` clean) but a full lab run was not proven against the current API.
- Deleted as non-working leftovers: `backup-frontend/scripts/a11y/contrast-audit.mjs` (selector timeout against the real stack), `backup-frontend/scripts/download-security/` (two-node lab with hardcoded artifact ids), `scripts/e2e/results-report.py` and `scripts/e2e/triage-run-20261105.json` (default input evidence directory no longer exists), `scripts/e2e/notify.py` (Greenmail service removed from the e2e compose targets).

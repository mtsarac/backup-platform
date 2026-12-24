# Disaster recovery

How to bring the platform and customer backups back after a breach, a failed drive or the total loss of the server.
Two independent things are needed:

1. **The recovery kit** (offline key shares) opens encrypted backup artifacts without the running platform.
2. **A platform database backup plus the Data Protection key ring** rebuilds the platform itself (accounts, tenants,
   jobs, storage connections).

Losing either one narrows what can be recovered, so keep both.

## What the recovery key is

`bp-recovery generate` creates an RSA-4096 key pair and splits the private key into Shamir shares (3 of 5 by default).
Only the public key goes onto the platform, as `Encryption:PlatformRecoveryPublicKeyPem` or as `recovery-public.pem` in
`Encryption:PlatformRecoveryKitDirectory`. The private key never exists in one piece except while shares are combined on an isolated machine.

Share files use the qualified SecretSharingDotNet format behind a `BPSHARE2:` version marker. A kit written by an
earlier release (`BPSHARE1:`) is deliberately not readable: keep that kit and its matching old `bp-recovery` binary
until every artifact sealed to its key is retired, and regenerate a new kit for this release. The reset procedure is
below.

Every encrypted artifact header names its recipients by key id. A backup can carry up to three:

| Recipient | Opened by | Purpose |
|---|---|---|
| `tenant-wrap` | The platform's wrap key (online) | Normal restore and download |
| `platform-recovery` | The offline recovery shares | Operator disaster recovery |
| `tenant-recovery` | The tenant's own recovery key | The tenant, without the platform |

The recovery key is a last resort. It opens artifacts, not the platform database, and it is not needed while the
platform's own keys are available.

## Install and the recovery kit

The documented install (`docker compose ... run --rm bootstrap`) generates the platform recovery key when neither a
key nor a kit exists yet, and writes a 3-of-5 kit to the `recovery_kit` volume (`Encryption__PlatformRecoveryKitDirectory`
is `/app/recovery-kit` in the compose files). The API reads `recovery-public.pem` from that directory when
`Encryption__PlatformRecoveryPublicKeyPem` is not set; an explicitly configured PEM wins. An existing kit is never
regenerated, because its shares are the only way to open artifacts already sealed to it.

Once the stack is running, copy the shares to offline media and remove them from the server:

```sh
docker compose cp api:/app/recovery-kit ./recovery-kit
docker compose exec api sh -c 'rm -f /app/recovery-kit/recovery-share-*.bpshare'
docker compose exec api ls /app/recovery-kit
```

The listing must show only `recovery-public.pem`. An earlier form of the removal command, without `sh -c`, reported success
and removed nothing: if you used it, run the two `exec` commands on that server now.

For a production deployment prefix all three commands with
`docker compose -f deploy/docker-compose.prod.yml --env-file .env.prod` (or use the Traefik compose file). Hand each
share to a different custodian and keep `recovery-public.pem` where the platform reads it.

## Deliberate recovery kit reset

The `BPSHARE2:` format is a deliberate reset, not a migration. The platform has no reader for `BPSHARE1:` shares, no
compatibility code and no automatic conversion: an old share file is refused explicitly instead of being misread.
Shares minted for a new RSA key also cannot recover artifacts sealed to the old key, because every artifact header
names its recipients by key id.

The reset is a procedure, not an upgrade step:

1. On an isolated machine, generate the new kit with `bp-recovery generate --out-dir new-kit` and distribute the new
   shares.
2. Install `recovery-public.pem` where the platform reads it and, when the key version is recorded, increment
   `Encryption__PlatformRecoveryKeyVersion`.
3. Drill the new kit with `bp-recovery verify` against a newly written artifact.

Preproduction data is disposable, so a preproduction install can reset and discard the old kit with no further work.

For any artifact you retain, keep its matching old kit and the old `bp-recovery` executable that reads those shares
until the artifact is retired: restored, re-backed up under the new key, or deleted. The new release ships a new
`bp-recovery` that refuses old shares, so copy the old executable aside before upgrading. Owner approval is required
before resetting any retained data, including the old shares, the old kit or the artifacts they open.

Bootstrap keeps its existing behavior: it creates a kit only when neither a key nor a kit exists, writes share files
owner-only, and returns early when a key is configured or a kit is already present. An externally configured
`Encryption__PlatformRecoveryPublicKeyPem` wins over the kit directory.

## Keep in the recovery kit

- [ ] Every share (`recovery-share-N-of-M.bpshare`) with a different custodian, offline, in separate places
- [ ] `recovery-public.pem` and the threshold and share count
- [ ] Regular `pg_dump` backups of the platform database
- [ ] The Data Protection key ring (`Secrets__DataProtection__KeysDirectory`) and its certificate (`.pfx` and password)
- [ ] Storage connection settings and provider credentials for every storage target
- [ ] TLS certificate and key for the public host, and the agent mTLS issuer `pfx` and password if agents use mTLS
- [ ] The deployment `.env` file and the release image tag that matches the database backup

Without the Data Protection ring and certificate, stored storage credentials in the database stay unreadable, even
when the database itself is restored.

## Dev stack key ring

The non-compose dev stack (`scripts/dev/start.sh`) keeps its Data Protection key ring at `$BP_DEV_HOME/dp-keys`
(default `~/.local/share/backup-platform-dev/dp-keys`), and the certificate that encrypts it at `$BP_DEV_HOME/cert.pfx`
with its password in `$BP_DEV_HOME/secrets.env` (mode 0600). Back these up together with a dump of the
`backup_platform_dev` database: the ring, the certificate and the password are a set, and a database backup alone
cannot read back any stored secret (Google Drive refresh tokens, storage credentials, database logins) when the
ring is later lost or replaced. Nothing recreates a lost ring; affected connections are then flagged
`reauthorizationRequired` in the UI and must be reconnected or have their credentials re-entered. Never delete
or regenerate `$BP_DEV_HOME/dp-keys` while the dev database holds secrets sealed by it.

## Drill before you need it

A drill proves that the shares in the kit open a real artifact. It writes no plaintext.

```sh
bp-recovery verify --public recovery-public.pem --share recovery-share-1-of-5.bpshare \
  --share recovery-share-3-of-5.bpshare --share recovery-share-5-of-5.bpshare \
  --artifact customer-backup.bpe
```

Expected output: `OK: 3 shares reconstruct recovery key <id> and open customer-backup.bpe.`

Without `--artifact` the tool only checks that the shares reconstruct the configured public key. Run the drill
after every custodian or share change, and at least once a year.

## Rebuild the platform on a new server

1. Install the same release on the new host (`IMAGE_TAG` from the kit) with a fresh PostgreSQL.
2. Restore the platform database into a new, empty database:

   ```sh
   createdb -h <host> -U postgres backup_platform
   pg_restore --no-owner --dbname backup_platform platform.dump
   ```

3. Put the Data Protection key ring back at `Secrets__DataProtection__KeysDirectory` and mount the same
   certificate at `Secrets__DataProtection__CertificatePath`.
4. Restore `recovery-public.pem` into the `recovery_kit` volume, or configure the recovery public key so new backups
   keep a platform recovery recipient:

   ```sh
   Encryption__PlatformRecoveryPublicKeyPem="$(cat recovery-public.pem)"
   Encryption__PlatformRecoveryKeyVersion=1
   ```

5. Restore the TLS material and `.env`, point `BACKUP_PLATFORM_CONNECTION_STRING` at the restored database, and
   start the stack.
6. Sign in as a PlatformAdmin and check tenants, storage connections and backup history. Retry a storage
   connection test before restoring anything.
7. Restore customer backups from the UI, or use the offline path below when the platform keys are gone.

If the platform's wrap key or Data Protection ring is lost, the platform cannot restore encrypted artifacts by
itself. That is when the recovery shares take over.

## Last resort: open backups offline with the recovery shares

The `bp-decrypt` tool needs no backend, network or database, only the artifact and either a private key or the shares.

```sh
bp-decrypt --in customer-backup.bpe --out customer-backup.dump \
  --share recovery-share-1-of-5.bpshare --share recovery-share-3-of-5.bpshare --share recovery-share-5-of-5.bpshare
```

Work on an isolated machine, then restore the plaintext with the engine's own tool:

- PostgreSQL: `pg_restore --dbname <target> customer-backup.dump`
- SQL Server: `RESTORE DATABASE <target> FROM DISK = 'customer-backup.bak'`
- File backups: unpack the archive into the original root

Delete the plaintext and any temporary directory when the restore is verified. If the shares must be combined into
one private key for a tool that needs a PEM, `bp-recovery combine --out key.pem --share ...` writes it once, warns
on stderr, and the file must be shredded afterwards.

## When the database and its dump are both gone

The platform rows (tenants, jobs, storage settings, history) cannot be rebuilt, but the customer data can: the
artifacts in storage plus the shares are enough.

1. Collect the artifacts from every storage target, keeping their relative paths: the `<scope>/...` folders under each registered central storage area root, or the SFTP, S3 or SMB replica.
2. Each `.bpe` artifact describes itself well enough to restore without the platform. Its header lists the
   recipient key ids, and the recovery key must be one of them (`bp-decrypt` names every recipient when the
   supplied key does not match). After decryption the engine archive carries its own header, for example the
   PostgreSQL custom-format header with the source database name.
3. For each artifact, run `bp-decrypt` with the shares, then restore the plaintext with the engine tool as above.
4. Rebuild the platform empty (bootstrap a PlatformAdmin), recreate tenants, enroll agents and re-add storage
   connections, then start new backups. The old history, shares and job definitions are lost with the database.

## After a breach: rotate the keys

A stolen key opens every backup sealed to it, including backups made before the theft was noticed. Rotation stops
the stolen key from opening new backups. It does not re-seal old artifacts, so treat everything already sealed to
the stolen key as exposed.

### Platform recovery key

1. On an isolated machine, run `bp-recovery generate --out-dir new-kit` and distribute the new shares.
2. Set `Encryption__PlatformRecoveryPublicKeyPem` to the new `recovery-public.pem` and increment
   `Encryption__PlatformRecoveryKeyVersion`, then restart the API.
3. Every encrypted artifact written from now on names the new key id. The old shares cannot open them; the test
   `RotatingThePlatformRecoveryKeyKeepsOldBackupsOpenableAndLocksTheStolenKeyOutOfNewOnes` proves both directions.
4. Keep the old shares while artifacts sealed to the old key still matter: they are the only way to open them.
   Restore those artifacts, back them up again under the new key, then destroy the old shares.
5. Drill the new kit with `bp-recovery verify --public new-kit/recovery-public.pem --share ... --artifact <new artifact>`.

### Tenant keys

- **Tenant wrap key** (`POST /api/platform/tenants/{tenantId}/wrap-keys/rotate`, PlatformAdmin): the new key becomes
  Active and the previous one DecryptOnly. New artifacts seal to the new version and the old key cannot open them
  (`RotatingTheTenantWrapKeyLocksTheStolenOldKeyOutOfNewArtifacts`). Retiring the old version destroys its private
  half, so retire only after its artifacts have expired or been restored and re-backed up.
- **Tenant recovery key** (`PUT /api/tenants/{tenantId}/encryption/recovery-key`, tenant administrator): replacing it
  bumps the version. Artifacts keep naming the version they were sealed to, and a stolen old key cannot open new
  ones (`ReplacingTheTenantRecoveryKeyLocksTheStolenOldKeyOutOfNewArtifacts`).
- Also rotate anything else the breach may have exposed: the Data Protection certificate, storage credentials, agent
  enrollment and mTLS issuer material, and end every account session.

## What this does not cover

- The recovery key does not recover user passwords, sessions or API keys: those live in the platform database.
- A backup with no `platform-recovery` recipient cannot be opened with the shares. Older artifacts may predate the
  key; check the recipient list with `bp-decrypt` (it names every recipient when the supplied key does not match).
- Shares held by one person or one place are one compromise away from being lost together.

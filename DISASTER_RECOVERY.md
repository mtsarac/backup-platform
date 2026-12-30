# Disaster recovery

How to bring the platform and customer backups back after a breach, a failed drive or the total loss of the server.
Two independent things are needed:

1. **The recovery file and its recovery code** open encrypted backup artifacts without the running platform.
2. **A platform database backup plus the Data Protection key ring** rebuilds the platform itself (accounts, tenants,
   jobs, storage connections, and the master key).

Losing either one narrows what can be recovered, so keep both.

## What the master key is

The platform has one platform recovery key pair, the master key. The API creates it on the first use of the recovery
file action under Platform settings (the setup screen will use the same service). Its private half is kept encrypted
in the platform secret store and is never shown or handed out in the clear. Its public half is the `platform-recovery`
recipient of every encrypted artifact. The artifact format does not change.

A recovery file is the master private key as a standard password-encrypted PKCS#8 PEM. The password is the recovery
code: 160 bits of server randomness in eight groups of four characters without look-alike characters. It is shown once
and never stored or logged. Input ignores case, spaces and separators.

Every encrypted artifact header names its recipients by key id. A backup can carry up to three:

| Recipient | Opened by | Purpose |
|---|---|---|
| `tenant-wrap` | The platform's wrap key (online) | Normal restore and download |
| `platform-recovery` | The master key, through a recovery file and code | Operator disaster recovery |
| `tenant-recovery` | The tenant's own recovery key | The tenant, without the platform |

The master key is a last resort. It opens artifacts, not the platform database, and it is not needed while the
platform's own keys are available.

## Install and the recovery file

The bootstrap step creates the first PlatformAdmin and nothing else; it creates no recovery key. Sign in as
PlatformAdmin, open Platform settings (Platform ayarları) and the Recovery file (Kurtarma dosyası) page, confirm your
password and download the file. Keep the file and the code in different places, both offline and apart from the server.
The first use creates the master key. Until then, newly encrypted artifacts have no `platform-recovery` recipient and
the panel warns about it.

Renewing from the same page asks for the PlatformAdmin's current password and makes a new file and a new code for the
same master key. The renewal is audited and raises an account security notice. The newest file and code open all
backups, old and new. An old file with its old code still works too: renewal does not revoke an earlier pair and does
not rotate the master key.

## Keep for disaster recovery

- [ ] The recovery file (`.pem`) in one place and its recovery code in another, offline, in separate places
- [ ] Regular `pg_dump` backups of the platform database
- [ ] The Data Protection key ring (`Secrets__DataProtection__KeysDirectory`) and its certificate (`.pfx` and password)
- [ ] Storage connection settings and provider credentials for every storage target
- [ ] TLS certificate and key for the public host, and the agent mTLS issuer `pfx` and password if agents use mTLS
- [ ] The deployment `.env` file and the release image tag that matches the database backup

Without the Data Protection ring and certificate, stored storage credentials in the database stay unreadable, even
when the database itself is restored, and the master key kept in the secret store cannot be read back. The API still
starts and reports the platform recovery key as unavailable; new encrypted backups are refused until it is readable
again, while existing backups still open with the recovery file and code.

## Dev stack key ring

The non-compose dev stack (`scripts/dev/start.sh`) keeps its Data Protection key ring at `$BP_DEV_HOME/dp-keys`
(default `~/.local/share/backup-platform-dev/dp-keys`), and the certificate that encrypts it at `$BP_DEV_HOME/cert.pfx`
with its password in `$BP_DEV_HOME/secrets.env` (mode 0600). Back these up together with a dump of the
`backup_platform_dev` database: the ring, the certificate and the password are a set, and a database backup alone
cannot read back any stored secret (the master key, Google Drive refresh tokens, storage credentials, database logins)
when the ring is later lost or replaced. Nothing recreates a lost ring; affected connections are then flagged
`reauthorizationRequired` in the UI and must be reconnected or have their credentials re-entered, and a lost master key
must be replaced by creating a new one when that flow is available. Never delete or regenerate `$BP_DEV_HOME/dp-keys`
while the dev database holds secrets sealed by it.

## Drill before you need it

There is no separate verify tool. A drill decrypts a copy of a real artifact with only the recovery file and its code:

```sh
bp-decrypt --in customer-backup.bpe --out customer-backup.dump --recovery-file recovery-file.pem
```

`bp-decrypt` asks for the recovery code (or reads it from standard input); it never accepts the code as a command-line
argument. A missing or wrong code opens nothing and says so plainly. Delete the plaintext when the drill is done. Run
the drill after every renewal and at least once a year.

## Rebuild the platform on a new server

1. Install the same release on the new host (`IMAGE_TAG` from the kit) with a fresh PostgreSQL.
2. Restore the platform database into a new, empty database:

   ```sh
   createdb -h <host> -U postgres backup_platform
   pg_restore --no-owner --dbname backup_platform platform.dump
   ```

3. Put the Data Protection key ring back at `Secrets__DataProtection__KeysDirectory` and mount the same
   certificate at `Secrets__DataProtection__CertificatePath`.
4. Restore the TLS material and `.env`, point `BACKUP_PLATFORM_CONNECTION_STRING` at the restored database, and
   start the stack. The restored database already holds the master key in the secret store, so new backups keep
   their platform recovery recipient without any setting.
5. Sign in as a PlatformAdmin and check tenants, storage connections and backup history. Retry a storage
   connection test before restoring anything.
6. Restore customer backups from the UI, or use the offline path below when the platform keys are gone.

If the platform's wrap key or Data Protection ring is lost, the platform cannot restore encrypted artifacts by
itself. That is when the recovery file takes over.

## Last resort: open backups offline with the recovery file

The `bp-decrypt` tool needs no backend, network or database, only the artifact, a recovery file and its code, or a
tenant's own private key.

```sh
bp-decrypt --in customer-backup.bpe --out customer-backup.dump --recovery-file recovery-file.pem
bp-decrypt --in customer-backup.bpe --out customer-backup.dump --key tenant-private-key.pem
```

Enter the code when asked, or pipe it on standard input (`printf '%s\n' "$CODE" | bp-decrypt ...`). Never pass the
code as an argument: it would appear in the process list. Case, spaces and separators are ignored.

Work on an isolated machine, then restore the plaintext with the engine's own tool:

- PostgreSQL: `pg_restore --dbname <target> customer-backup.dump`
- SQL Server: `RESTORE DATABASE <target> FROM DISK = 'customer-backup.bak'`
- File backups: unpack the archive into the original root

Delete the plaintext and any temporary directory when the restore is verified.

## When the database and its dump are both gone

The platform rows (tenants, jobs, storage settings, history) cannot be rebuilt, but the customer data can: the
artifacts in storage plus the recovery file and its code are enough.

1. Collect the artifacts from every storage target, keeping their relative paths: the `<scope>/...` folders under each registered central storage area root, or the SFTP, S3 or SMB replica.
2. Each `.bpe` artifact describes itself well enough to restore without the platform. Its header lists the
   recipient key ids, and the master key must be one of them (`bp-decrypt` names every recipient when the
   supplied key does not match). After decryption the engine archive carries its own header, for example the
   PostgreSQL custom-format header with the source database name.
3. For each artifact, run `bp-decrypt` with the recovery file and code, then restore the plaintext with the engine tool as above.
4. Rebuild the platform empty (bootstrap a PlatformAdmin), create a new recovery file and code under Platform settings, recreate tenants, enroll agents and re-add storage connections, then start new backups. The old history, shares and job definitions are lost with the database.

## After a breach: rotate the keys

A stolen key opens every backup sealed to it, including backups made before the theft was noticed. Rotation stops
the stolen key from opening new backups. It does not re-seal old artifacts, so treat everything already sealed to
the stolen key as exposed.

### Platform master key

The master key stays in the secret store on the server, and this release has no master key rotation. Renewing the
recovery file and code does not change the key and does not revoke an old file with its old code. If the master key
or a recovery file and its code leaked, treat every backup that names `platform-recovery` as exposed and destroy the
leaked file and code.

### Tenant keys

- **Tenant wrap key** (`POST /api/platform/tenants/{tenantId}/wrap-keys/rotate`, PlatformAdmin): the new key becomes
  Active and the previous one DecryptOnly. New artifacts seal to the new version and the old key cannot open them
  (`RotatingTheTenantWrapKeyLocksTheStolenOldKeyOutOfNewArtifacts`). Retiring the old version destroys its private
  half and removes it from the normal online restore and download path. It no longer removes the server's ability to
  open those backups: the master key stays in the secret store and is a recipient of every encrypted artifact.
- **Tenant recovery key** (`PUT /api/tenants/{tenantId}/encryption/recovery-key`, tenant administrator): replacing it
  bumps the version. Artifacts keep naming the version they were sealed to, and a stolen old key cannot open new
  ones (`ReplacingTheTenantRecoveryKeyLocksTheStolenOldKeyOutOfNewArtifacts`).
- Also rotate anything else the breach may have exposed: the Data Protection certificate, storage credentials, agent
  enrollment and mTLS issuer material, and end every account session.

## What this does not cover

- The recovery file does not recover user passwords, sessions or API keys: those live in the platform database.
- A backup with no `platform-recovery` recipient cannot be opened with the recovery file. Older artifacts may predate
  the key, and artifacts written before the master key was created have no platform recovery recipient; check the
  recipient list with `bp-decrypt` (it names every recipient when the supplied key does not match).
- The master key cannot be rotated in this release, and an old recovery file with its old code keeps working after
  renewal. Keeping a file and its code in one place makes both easy to lose or steal together.

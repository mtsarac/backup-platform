# Backup Platform Domain

Core domain language for backup lifecycle, observability, storage transfer, and agent fleet operations.

## Language

### Observability & Storage Health (Priority 5A)

**CapacityProbe**:
A lightweight operation executed by either the Platform Backend or an Agent to query physical disk or quota availability of a storage target.
_Avoid_: DiskCheck, QuotaPoller, SpaceInspector

**StorageCapacitySnapshot**:
Point-in-time metrics recording total, used, and free bytes reported for a specific storage target or connection.
_Avoid_: DiskStats, StorageUsageRecord

**BackupHealthState**:
Composite operational health status (Healthy, Degraded, Critical) reflecting backup age, replication count, restore verification, and storage availability.
_Avoid_: HealthScoreOnly, BackupStatusFlag

**TenantHealthState**:
The BackupHealthState of a whole tenant: the worst state among its backup jobs. A tenant with no backup jobs has no state.
_Avoid_: AverageHealth, OverallScore

**BackupSizeSmall**:
A warning notification when a successful full backup is smaller than half of the previous successful full backup of the same job, without failing the backup attempt.
_Avoid_: BackupFailure, SizeMismatchError, CorruptedSize

**AgentUpdateManifest**:
Cryptographically signed release metadata specifying version, package digest, minimum supported version, and signature for agent fleet self-update.
_Avoid_: ReleasePayload, UpdateScript, AutoPatch

### Bandwidth & Transfer Recovery (Priority 6)

**BandwidthProfile**:
A named schedule defining upload rate limits (bytes/sec) across recurring time-of-day and day-of-week windows in an explicit IANA time zone.
_Avoid_: SpeedLimitRule, ThrottleSchedule

**TransferScheduleWindow**:
An active time window within a BandwidthProfile governing the maximum permitted upload bandwidth during specific hours.
_Avoid_: PacingInterval, TimeSlot

**TransferCheckpoint**:
Durable metadata recording the verified byte offset or resumable session URI reached during a transfer, enabling safe resumption after network drops or pause.
_Avoid_: UploadState, ByteCounter

**TransferPauseReason**:
The operational cause of a paused transfer: `Operator` (manual pause), `TimeRule` (a closed transfer window), or `PausedByNetworkError` (three retries exhausted).
_Avoid_: HaltFlag, WaitStatus

### Direct Storage Transfers

**AgentDirect**:
Artifact payload I/O performed by the agent against SFTP, Google Drive, S3, SMB or FTP. The backend brokers authorization, tasks, leases, quota and metadata; it is not an external-storage payload relay.
_Avoid_: BackendRelay, ProxyUpload

### Accounts & Access

**PlatformAdmin** (shown as "Platform Yöneticisi"):
The account role that operates the platform: tenants, users, plans, storage, shares shown under `Paylaşılan Yedekler`. It is not a tenant member; direct artifact downloads require a BackupShare, while restore can expose plaintext at the target.
_Avoid_: Super admin, Operator, Support user

**UserAdmin** (shown as "Kullanıcı Yöneticisi"):
The account role of a tenant's own administrator. A UserAdmin belongs to exactly one tenant and has full administrative rights in it; a tenant may have several UserAdmins. An account with no membership is disabled.
_Avoid_: Owner, Admin, Operator, Viewer, Tenant role

**Tenant data**:
Everything one tenant owns (jobs, runs, artifacts, shares, agents, restores). A tenant request sees and writes only its own tenant's data; the tenant is fixed by the validated membership of the request, never by anything the client sends.
_Avoid_: Tenant scope (for the data itself), Account data

**Platform operation**:
Work that belongs to no single tenant request: background workers, an agent's identity, heartbeat and leases, sign-in, platform administration. It may read and write across tenants, and must name the tenant it acts on from the agent's identity or the row it works on.
_Avoid_: Admin mode, Global access, System call

**Master key** (shown as "Platform kurtarma anahtarı"):
The platform's single RSA-4096 key pair for disaster recovery. Its private half is kept encrypted in the secret store and is handed out only inside a recovery file; its public half is the `platform-recovery` recipient of every encrypted artifact and does not change when the recovery file is renewed. Because the master key stays on the server, retiring a tenant wrap key no longer removes the server's ability to open its backups. There is no master key rotation in this release.
_Avoid_: Recovery key shares, Shamir shares

**Recovery file** (shown as "Kurtarma dosyası"):
The master private key as a standard password-encrypted PKCS#8 PEM. A PlatformAdmin creates or renews it under Platform settings after confirming the current password. The password is the recovery code. The newest file and code open all backups, old and new, and an old file with its old code still works; renewal does not revoke it.
_Avoid_: Recovery kit, Recovery shares

**Recovery code** (shown as "Kurtarma kodu"):
The password for a recovery file, generated by the server with 160 bits of randomness in short groups without look-alike characters. It is shown once, never stored or logged, and accepted regardless of case, spaces and separators. `bp-decrypt` asks for it or reads it from standard input, never from a command-line argument.
_Avoid_: Recovery password, Share

**BackupShare** (shown as "Paylaşım"; lists `Paylaşımlarım` and `Paylaşılan Yedekler`):
A time-limited, revocable grant that lets a PlatformAdmin download one artifact of a tenant as plaintext. Created by a UserAdmin or a PlatformAdmin with a reason, audited, notified, checked at session creation and stream start; revoking it cancels downloads in progress on every node. It never covers restore and never exposes a key.
_Avoid_: Support session, Emergency access, Temporary access

**Restore boundary**:
Restore is a tenant management operation available to tenant members and platform administrators. It never accepts a share and never returns bytes or keys to the caller, but restoring to a controlled target exposes the plaintext there; every restore is audited. See `SECURITY.md`.
_Avoid_: Restore share, Shared restore

**DemoRequest** (shown as "Demo talebi"):
A visitor's request for a demo sent from the public product page (name, company, e-mail, message). Listed for PlatformAdmins; a PlatformAdmin may opt in to an e-mail for each new one. It creates no account or tenant.
_Avoid_: Lead, Signup, Trial

### User-Facing Names

Plain-language labels shown in the interface in place of technical domain terms. The domain terms stay unchanged in code and APIs; only the displayed label differs.

**Agent** (shown as "Yedekleme bilgisayarı"):
The installed program on a customer machine that runs backups and moves payload to storage.
_Avoid_: Ajan, Client in user-facing text

**Artifact** (shown as "Yedek dosyası"):
The stored output of one successful backup run.
_Avoid_: Artifact in user-facing text

**Backup job** (shown as "Korunan veri" on the home page):
One configured backup of one source, listed on the home page as a thing being protected rather than as a job.
_Avoid_: İş, Kaynak in the home page's protection list

**Backup run** (shown as "Yedekleme denemesi"):
One execution of a backup job, successful or not.
_Avoid_: Run, Çalıştırma in user-facing text

**Discovery** (shown as "Veritabanı bulma"):
Scanning an agent's machine for databases that can be backed up.
_Avoid_: Keşif in user-facing text

**Tenant recovery key** (shown as "Kendi kurtarma anahtarınız"):
An optional public key added to future encrypted backups, and the customer's independent offline path: the tenant keeps the private key and can open sealed artifacts without the platform. Removing the public key does not change existing backups. A recovery key opens only artifacts that name it as a recipient. It has no relation to BackupShare: a share never hands out a key.
_Avoid_: Tenant anahtarı in user-facing recovery settings

**Wrap key** (shown as "Şifreleme anahtarı"):
The platform's key for opening encrypted backups, held in the secret store and managed by the platform, not the customer. Every encrypted artifact is sealed to the tenant's wrap key, so an operator with storage access and the platform keys can decrypt tenant backups. Rotation protects future backups with a new key. Retiring an older key destroys its private half and removes it from the platform's normal online restore and download path, but it does not remove the server's ability to open its backups: the master key stays in the secret store and is a recipient of every encrypted artifact. There is no zero-knowledge mode: the tenant recovery key is the customer's independent offline path, and it opens only artifacts that name it as a recipient.
_Avoid_: TWK in default user-facing text

**Full backup** (shown as "Tam yedek"):
A backup of the whole database. In a chain plan the non-copy-only full becomes the chain anchor; a copy-only full stays outside every chain.
_Avoid_: Complete backup, Base backup in user-facing text

**Differential backup** (shown as "Fark yedeği"):
A backup of everything changed since its full anchor. It is never based on another differential.
_Avoid_: Incremental backup, Delta backup

**Transaction log backup** (shown as "İşlem günlüğü yedeği"):
A backup of the transaction log that extends a chain's point-in-time coverage.
_Avoid_: Log dump, Journal backup, WAL backup

### Storage Providers

**StorageProvider**:
The kind of external or local place a backup replica is stored: `local` (the agent's own disk), `central` (the platform's managed storage), `sftp`, `google-drive`, `s3` or `smb`.
_Avoid_: StorageType, StorageKind, ProviderName

**AgentExecuted**:
A StorageProvider whose physical removal and repair only an agent performs because the backend holds no credential for it: `sftp` and `google-drive`. `s3` and `smb` are external but still handled by the backend today.

### Backup Lifecycle & Verification

**FileBackup**:
A copy-only directory archive verified against a SHA-256 manifest and restored into the source root. The API rejects non-copy-only or unchecksummed file backup configurations.
_Avoid_: FolderSync, DirectoryBackup, FileMirror

**DatabaseBackup**:
A full database backup artifact for MSSQL or PostgreSQL (`pg_dump` custom format), checksummed and read back before verification completes.
_Avoid_: DBSnapshot, SQLDump, DBExport

**RestoreVerification**:
An automated post-backup verification process that restores an artifact into a disposable temporary database, executes an integrity check, and cleans up.
_Avoid_: TestRestore, DryRunRestore, SyntheticCheck

### Backup Chains & Restore Points

**Backup chain**:
The lineage of backup artifacts that restore together: one full anchor, zero or more differentials based on that anchor, and transaction log backups continuing from the anchor or a differential. It has an identity, a tenant, a job, an agent, the source database name, a database family identifier, an anchor artifact, an admission state and timestamps.
_Avoid_: Backup sequence, Backup set, Restore chain

**Chain anchor**:
The full backup a backup chain is built on and the base of every differential in it. A copy-only full is never an anchor, and a conventional full opens a new anchor without resetting the log stream.
_Avoid_: Base backup, Root full, Parent backup

**Restore point**:
A time the platform offers to restore to: a discrete point at a full or differential, or a whole second inside a log-backed range, resolved to the ordered chain members it needs.
_Avoid_: Recovery target, Restore timestamp, Checkpoint

**Point-in-time restore**:
A restore to a chosen whole second inside a chain's proven log coverage: earlier members are restored without recovery, and the last log gets the stop time and recovery. A time beyond proven coverage is never offered.
_Avoid_: Log replay, Roll-forward restore, Time-travel restore

**Data-only recovery point**:
A restore point at a full or differential that ends recovery there instead of rolling logs forward, so it stays available even when the logs after it are broken. Transactions after it are not recovered.
_Avoid_: Partial restore point, Best-effort point, Orphan point

### Fleet & Enrollment

**AgentLease**:
A time-bounded lease renewed periodically by an agent during an active backup run to guard against stalls, detect crashes, and enforce concurrency limits.
_Avoid_: JobLock, AgentHeartbeatLock, ExecutionToken

**EnrollmentToken**:
A single-use, time-limited token created in the UI to authenticate and register a new agent instance with the platform.
_Avoid_: RegistrationKey, AgentSecret, InviteCode

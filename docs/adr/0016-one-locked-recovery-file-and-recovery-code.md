# 0016: One locked recovery file and recovery code replace recovery shares

Status: Accepted. Supersedes ADR 0011.

## Context

The owner decided in the first-run setup spec (#1265) that the 3-of-5 Shamir share scheme is too elaborate for an
install that nobody asked to be complex. Ticket #1267 replaces it with one locked recovery file and one recovery code,
deletes the share code, SecretSharingDotNet and `bp-recovery`, and removes the recovery kit volume and the platform
recovery public key settings. Nothing is in production, so there is no migration and no reader for old shares.

## Decision

- One platform recovery key pair, the master key. Its private half is kept encrypted in the existing secret store
  (Data Protection) and is never shown or handed out in the clear. Its public half is the `platform-recovery` recipient
  of every encrypted artifact and does not change when the recovery file is renewed. The artifact format is unchanged.
- The recovery file is the master private key as a standard password-encrypted PKCS#8 PEM. It is written and read by
  the .NET `RSA` class (`ExportEncryptedPkcs8PrivateKeyPem` and `ImportFromEncryptedPem`) with PBES2 AES-256-CBC,
  SHA-256 and 600,000 iterations. There is no hand-written cryptography.
- The recovery code is the password. The server generates 160 bits of randomness from a 32-character alphabet without
  look-alike characters in eight groups of four. It is shown once, never stored or logged, and input ignores case,
  spaces and separators.
- A PlatformAdmin creates or renews the pair under Platform settings after confirming the current password. A wrong
  password counts as a failed sign-in and is throttled like one. Creation and renewal are audited; renewal raises an
  account security notice. Renewal makes a new file and code for the same master key. The newest pair opens all
  backups, old and new, and an old file with its old code still works: renewal does not revoke it and does not rotate
  the master key. The page says so.
- Until the setup screen (#1268) lands, the first use of the panel action creates the master key and the bootstrap
  command creates no recovery key. The first creation is serialized so two concurrent first uses end with one master
  key and both files open it.
- `bp-decrypt` opens an artifact with a tenant's own private key or with a recovery file and its code. It asks for the
  code or reads it from standard input and never accepts it as a command-line argument. A missing or wrong code opens
  nothing and fails with a plain message.
- Removed: `BpeRecoveryKey`, `RecoveryShares`, `RecoveryKit`, the SecretSharingDotNet package and its notice,
  `bp-recovery`, the `recovery_kit` volume and the `Encryption:PlatformRecovery*` settings.

## Consequences

- Renewing the file does not revoke an old pair; the old file and code keep working by design.
- The master key stays on the server in the secret store. Retiring a tenant wrap key still removes it from the normal
  online restore and download path, but it no longer removes the server's ability to open those backups: every
  encrypted artifact names the master key as a recipient. Losing the Data Protection ring and certificate loses the
  stored master key; the recovery file and code still open existing artifacts.
- Master key rotation and revoking an earlier file and code are out of scope for this release and must be documented
  as such rather than implied by renewal.

# Security model

## Roles

There are two account roles and no per-tenant roles.

- **PlatformAdmin** operates the platform (tenants, accounts, plans, storage, notification transports, audit retention). It has no tenant membership.
- **UserAdmin** administers every tenant it is a member of. An account that loses its last membership is disabled and its sessions end.

Authorization is decided in the backend by the central authorization service; the frontend only mirrors it. The last active PlatformAdmin cannot be disabled.

## Reading backup content: BackupShare

A PlatformAdmin can download a tenant's artifact only through a **BackupShare**: a time-limited, revocable grant for one artifact, created by a UserAdmin of the tenant or by a PlatformAdmin. A PlatformAdmin can create a share from the customer workspace without tenant approval.

- The share is checked when the download session is created and again when the stream starts. A stream that has started is not cut by expiry.
- Revoking a share cancels downloads in progress on every API node.
- Creating, extending and revoking a share is audited and notified to the tenant's UserAdmins and the PlatformAdmins (except the actor).
- Every download attempt, including refused and failed ones, appears in the share history. History and audit records are kept for the audit retention period (365 days by default, set by a PlatformAdmin).
- A share never hands out an encryption key.

A UserAdmin downloads the artifacts of its own tenants without a share, optionally decrypted.

## Restore boundary

Restore is a tenant management operation available to tenant members and platform administrators.

- A restore request never accepts a share id and never returns backup bytes or keys to the caller.
- Restoring to a target writes the plaintext to that target. Whoever controls the target can read it, so a restore to a controlled target exposes plaintext.
- This exposure is **not** covered by BackupShare: no share is required, and revoking a share does not stop a restore.
- Every restore is audited with the acting user and the target.
- A database restore stages the backup, and the decrypted copy of an encrypted one, in the agent's staging directory as owner read/write and group read, in the group of that directory. Whoever is in that group can read the plaintext, so the operator grants it only to the agent and the database service. Both copies are deleted when the restore ends, whether it succeeded, failed or was cancelled.

Treat the right to restore as the right to read the data.

## Network storage: SMB

SMB destinations on private, loopback or link-local networks need the operator's `Backups:Smb:AllowedPrivateNetworks` allowlist at the API and `Agent:Backup:Smb:AllowedPrivateNetworks` at the agent (agents allow private networks by default); cloud metadata addresses are always refused. SMB access is issuance-only fencing within what an SMB server allows. The API returns the share, a run-scoped path, the username and the password only while the run lease is valid, with an expiry no longer than the remaining lease, a no-store response, and an audit record for every issuance. An SMB server cannot mint a scoped capability and the platform cannot terminate an authenticated session, so an issued password can outlive the response until the server ends the session. The server's permissions and session handling are the real boundary. A dedicated account with write access only to the backup folder is recommended, not required.

## Network storage: FTP

FTP destinations on private, loopback or link-local networks need the operator's `Backups:Ftp:AllowedPrivateNetworks` allowlist at the API and `Agent:Backup:Ftp:AllowedPrivateNetworks` at the agent (agents allow private networks by default); cloud metadata addresses are always refused. FTPS uses explicit TLS on the control and data connections and never falls back to plain FTP. When `certificateFingerprint` is set, only that exact SHA-256 certificate is accepted; when it is empty, the system-trusted chain and host name must match. Plain FTP is available only when selected and carries a visible warning because the password and backup data are sent unencrypted. Passive mode ignores the server's advertised address and connects only to the already checked control host. File names, user names, passwords and folders refuse CR, LF and NUL. The password is never returned, logged or written to audit details; like SMB, the agent receives the password and a run-scoped path only while the run lease is valid, and the server's permissions remain the real boundary. FTPS servers that require TLS session reuse on the data connection accept an upload when the host is entered as a host name; a host entered as an IP address can be refused with its own message telling the user to enter the host name.

## Encryption and key custody

Encryption is server managed. The platform generates a wrap key per tenant, seals every encrypted artifact to it, and keeps it encrypted in the platform database. Normal restore and decrypted download decrypt with that key inside the platform.

- An operator with access to the stored backup files and the platform's keys can decrypt tenant backups. Encryption protects backup copies at rest; it is not a boundary against the platform operator.
- The platform recovery key is the master key: one RSA-4096 key pair created on the first use of the recovery file action under Platform settings. Its private half is kept encrypted in the platform secret store and is handed out only inside a standard password-encrypted PKCS#8 PEM recovery file, whose password is the recovery code. Its public half is the `platform-recovery` recipient of every encrypted artifact and does not change when the file is renewed. No response other than the hand-over, log, audit record or error contains the private half, and the recovery code is never stored or logged; it is generated with 160 bits of randomness, shown once and accepted regardless of case, spaces and separators. Renewing the file and code needs the PlatformAdmin's current password (a wrong one counts as a failed sign-in), is audited and raises an account security notice; an old file with its old code still works and renewal does not rotate the master key. `bp-decrypt` asks for the recovery code or reads it from standard input, never from a command-line argument.
- Because the master key stays in the secret store on the server, retiring a tenant wrap key no longer removes the server's ability to open its backups: every encrypted artifact names the master key as a recipient.
- The tenant recovery key is an optional public key the tenant adds; the tenant keeps the private key. It is the customer's independent offline path and works without the running platform.
- A recovery key opens an artifact only when the artifact names that key as a recipient. An artifact with no matching recovery recipient can be opened only with the platform's stored keys or a tenant key it was sealed to.
- There is no zero-knowledge mode: the platform holds the keys that open tenant backups.

## Accounts

- Passwords: a password the user chooses needs at least 8 characters, has no composition rule and is checked against a bundled list of common and breached passwords. The setup administrator password uses the same rule: at least 8 characters and the common password list. There is no bootstrap password. An initial or temporary password set by an administrator has no length rule and is not checked against the list, because it must be changed at the next sign-in; until then the session can only change the password or sign out.
- Changing a password ends the account's other sessions and counts a wrong current password as a failed sign-in; a session that still waits for its second factor cannot change it.
- Second factors: TOTP and passkeys, with recovery codes. A session waiting for its second factor cannot reach any other API.
- Sign-in attempts are rate limited per account and per IP address with a counter shared by all API nodes. A successful password verification clears its account and IP counters; a user with valid credentials can therefore reset the shared IP counter, while other accounts' counters remain in force. Second-factor attempts are limited per account, not per IP. IPv6 clients share one IP counter per /64 prefix.
- Email verification is optional. Self-service password reset works only for a verified address and only when the platform SMTP relay and `Notifications:PublicBaseUrl` are configured; otherwise a PlatformAdmin assigns a temporary password. Reset and verification tokens are single-use, short-lived and stored hashed, and the reset request answers identically for known and unknown accounts.
- Security events on an account (password or email changes, temporary password, disable and enable, second factor and recovery code changes, platform recovery file renewal, suspicious sign-in) always create an in-app notification for the affected user, and an email when the address is verified. This category cannot be switched off.

## Secret store deletion

Secrets are stored through `ISecretStore`, encrypted in the platform database. Both removal operations delete the row: `DestroyAsync` for retired tenant wrap keys and the wrap keys of a purged tenant, `DeleteAsync` for database logins and all other secrets.

## Audit

Sensitive operations write an audit event with the acting user. Passwords, keys, tokens and backup plaintext are never written to audit details or logs. Audit events can be sealed with an ECDSA signature (`Audit:SigningKeyId`).

# 0010: Account deletion disables now and deletes after 30 days

A user can request deletion of their account from account settings. The request disables the account immediately: sign-in is refused, every session is revoked, and pending sign-in and email tokens are removed. A background sweep deletes the account 30 days after the request. Within that window a PlatformAdmin can cancel the request and restore the account. See [#690](https://github.com/mtsarac/backup-platform/issues/690).

Decisions:

- The request is recorded on the user row as `DeletionRequestedAt`; it is not a manual disable. `IsDisabled` includes it, so the existing sign-in and session checks refuse the account without a second mechanism. Cancelling clears the timestamp and leaves any earlier manual or security disable in place. Cancelling restores the account, but shares revoked by the request stay revoked.
- A request is refused with `409 last_tenant_admin` when the requester is the last active UserAdmin of a tenant, and with `409 last_platform_admin` when the requester is the last active PlatformAdmin. The account that would be left without an administrator must be handed over first.
- The sweep runs hourly in the API host and deletes only accounts whose request is at least 30 days old. It removes the account's sessions, sign-in history, email tokens, passkey challenges, second factor and passkey credentials, recovery codes, notifications, demo opt-ins, tenant memberships and password credential (which holds the email) before deleting the user row. No personal data survives the sweep.
- A user row that other records still reference is kept as a tombstone named `Deleted account`, with no credentials, no sessions and no personal data, rather than failing the sweep forever. This mirrors the tenant purge.
- Audit rows keep the pseudonymous user UUID as actor. The UUID is never reused and is shown as a deleted account, so history stays verifiable without personal data. Audit events have no foreign key to users and are always retained.
- Every BackupShare the user created is revoked when the request is made, and in-flight downloads on it are cancelled. Share rows stay for the audit retention period and are not reactivated by a cancellation.
- The audit trail records `user.deletion_requested`, `user.deletion_cancelled` and `user.deleted` with the affected user id.

using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Identity;

public enum TotpEnrollmentOutcome
{
    EnrolledWithRecoveryCodes,
    EnrolledWithoutRecoveryCodes,
    Conflict,
}

public enum AccountDeletionRequestOutcome
{
    Requested = 1,
    AlreadyRequested = 2,
    NotFound = 3,
    LastTenantAdmin = 4,
    LastPlatformAdmin = 5,
}

public static class AccountDeletionPolicy
{
    public const int GraceDays = 30;
}

public sealed record AccountDeletionStatus(DateTimeOffset RequestedAt, DateTimeOffset DeleteAfter);
public interface IIdentityStore
{
    Task<PasswordCredential?> FindCredentialAsync(string normalizedLoginIdentifier, CancellationToken cancellationToken);
    Task UpdatePasswordHashAsync(UserId userId, string passwordHash, CancellationToken cancellationToken);
    Task<bool> ChangePasswordAsync(UserId userId, string newPasswordHash, Guid keepSessionId, DateTimeOffset now, CancellationToken cancellationToken);
    Task CreateSessionAsync(UserSession session, DateTimeOffset now, CancellationToken cancellationToken);
    Task<SessionAuthenticationState?> ValidateSessionAsync(Guid sessionId, UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<UserSession>> ListSessionsAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> EndSessionAsync(Guid sessionId, UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
    Task EndAllSessionsAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
    Task SetSessionStateAsync(Guid sessionId, UserId userId, SessionAuthenticationState state, CancellationToken cancellationToken);
    Task RecordRepeatedLoginFailuresAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
    Task RecordLoginFailureAsync(UserId? targetUserId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PasswordCredential?> FindCredentialByUserIdAsync(UserId userId, CancellationToken cancellationToken);
    Task<bool> HasSecondFactorAsync(UserId userId, CancellationToken cancellationToken);
    Task<TotpCredential?> FindTotpCredentialAsync(UserId userId, CancellationToken cancellationToken);
    Task<TotpEnrollmentOutcome> SaveTotpCredentialAsync(TotpCredential credential, IReadOnlyList<string> recoveryCodeHashes, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> RemoveTotpCredentialAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> TryUseTotpStepAsync(UserId userId, long step, CancellationToken cancellationToken);
    Task SaveRecoveryCodesAsync(UserId userId, IEnumerable<string> codeHashes, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> TryRedeemRecoveryCodeAsync(UserId userId, string codeHash, DateTimeOffset now, CancellationToken cancellationToken);
    Task<int> GetRemainingRecoveryCodesCountAsync(UserId userId, CancellationToken cancellationToken);
    Task<bool> HasPasskeysAsync(UserId userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<PasskeyCredential>> ListPasskeysAsync(UserId userId, CancellationToken cancellationToken);
    Task<PasskeyCredential?> FindPasskeyByCredentialIdAsync(byte[] credentialId, CancellationToken cancellationToken);
    Task<PasskeyCredential?> FindPasskeyByIdAsync(Guid id, UserId userId, CancellationToken cancellationToken);
    Task<bool> AddPasskeyAsync(PasskeyCredential passkey, IReadOnlyList<string> recoveryCodeHashes, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> RemovePasskeyAsync(Guid id, UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> UpdatePasskeyUsageAsync(Guid id, uint newCounter, DateTimeOffset usedAt, CancellationToken cancellationToken);
    Task SaveChallengeAsync(PasskeyChallenge challenge, CancellationToken cancellationToken);
    Task<PasskeyChallenge?> ConsumeChallengeAsync(Guid challengeId, string purpose, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> IsUserDisabledAsync(UserId userId, CancellationToken cancellationToken);
    Task IssueEmailTokenAsync(AccountEmailToken token, CancellationToken cancellationToken);
    Task<UserId?> FindUsableEmailTokenAsync(string tokenHash, AccountEmailPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> ConfirmEmailAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> CompletePasswordResetAsync(string tokenHash, string newPasswordHash, DateTimeOffset now, CancellationToken cancellationToken);
    Task<string?> GetUserDisplayNameAsync(UserId userId, CancellationToken cancellationToken);
    Task<AccountDeletionStatus?> GetAccountDeletionAsync(UserId userId, CancellationToken cancellationToken);
    Task<AccountDeletionRequestOutcome> RequestAccountDeletionAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> CancelAccountDeletionAsync(UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<UserId>> ListDueAccountDeletionsAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);
    Task<bool> DeleteDueAccountAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken);
}

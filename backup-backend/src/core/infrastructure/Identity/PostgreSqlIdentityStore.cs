using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.Infrastructure.Downloads;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Infrastructure.Identity;

public sealed class PostgreSqlIdentityStore(DbContextOptions<PlatformDbContext> options) : IIdentityStore
{
    public async Task<PasswordCredential?> FindCredentialAsync(string normalizedLoginIdentifier, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.PasswordCredentials.AsNoTracking().SingleOrDefaultAsync(
            credential => credential.NormalizedLoginIdentifier == normalizedLoginIdentifier || credential.NormalizedEmail == normalizedLoginIdentifier, cancellationToken);
    }

    public async Task UpdatePasswordHashAsync(UserId userId, string passwordHash, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var credential = await context.PasswordCredentials.SingleAsync(row => row.UserId == userId, cancellationToken);
        credential.ReplacePasswordHash(passwordHash);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> ChangePasswordAsync(UserId userId, string newPasswordHash, Guid keepSessionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var credential = await context.PasswordCredentials.SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken);
        if (credential is null) return false;
        credential.MarkPasswordChanged(newPasswordHash);
        await context.UserSessions.Where(row => row.UserId == userId && row.Id != keepSessionId).ExecuteDeleteAsync(cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, userId, AuditActorKind.User, "user.password_changed", null,
            "user", userId.Value.ToString("D"), new Dictionary<string, object?> { ["userId"] = userId.Value.ToString("D") }));
        await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityPasswordChanged, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task CreateSessionAsync(UserSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        context.UserSessions.Add(session);
        context.RecordAudit(AuditEvent.Record(
            now, session.UserId, AuditActorKind.User, AuditActions.UserLoginSucceeded, null,
            "session", session.Id.ToString("D"), new Dictionary<string, object?> { ["result"] = "authenticated" }));
        await NoteSignInAsync(context, session, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task NoteSignInAsync(PlatformDbContext context, UserSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var device = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(session.Device)));
        var ip = session.IpAddress.Length > 64 ? session.IpAddress[..64] : session.IpAddress;
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"known-sign-in:" + session.UserId.Value.ToString("N")}, 0))", cancellationToken);
        var known = await context.KnownSignIns.SingleOrDefaultAsync(row => row.UserId == session.UserId && row.DeviceHash == device && row.IpAddress == ip, cancellationToken);
        if (known is not null)
        {
            await context.KnownSignIns.Where(row => row.UserId == session.UserId && row.DeviceHash == device && row.IpAddress == ip)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.LastSeenAt, now), cancellationToken);
            return;
        }
        var seenBefore = await context.KnownSignIns.AnyAsync(row => row.UserId == session.UserId, cancellationToken);
        context.KnownSignIns.Add(new KnownSignIn(session.UserId, device, ip, now));
        if (seenBefore) await SecurityNotifications.RecordAsync(context, session.UserId, NotificationEventTypes.SecuritySuspiciousLogin, now, cancellationToken, null, new Dictionary<string, string>
        {
            ["sessionId"] = session.Id.ToString("D"),
            ["ipAddress"] = ip,
            ["device"] = session.Device.Length > 100 ? session.Device[..100] : session.Device,
            ["deviceHash"] = device
        });
    }

    public async Task RecordRepeatedLoginFailuresAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecuritySuspiciousLogin, now, cancellationToken,
            $"{NotificationEventTypes.SecuritySuspiciousLogin}:lockout:{userId.Value:N}:{now.UtcDateTime:yyyyMMddHH}");
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<SessionAuthenticationState?> ValidateSessionAsync(Guid sessionId, UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await IsUserDisabledAsync(userId, cancellationToken)) return null;
        await using var context = PlatformOperationsDbContext.Create(options);
        var session = await context.UserSessions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == sessionId && row.UserId == userId, cancellationToken);
        if (session is null || !session.IsActive(now)) return null;
        if (session.LastActivityAt <= now.AddMinutes(-1))
        {
            var updated = await context.UserSessions.Where(row => row.Id == sessionId && row.UserId == userId && row.LastActivityAt < now)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LastActivityAt, now), cancellationToken);
            if (updated == 0 && !await context.UserSessions.AnyAsync(row => row.Id == sessionId && row.UserId == userId, cancellationToken)) return null;
        }
        return session.AuthenticationState;
    }

    public async Task<IReadOnlyList<UserSession>> ListSessionsAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var sessions = await context.UserSessions.AsNoTracking().Where(row => row.UserId == userId).OrderByDescending(row => row.LastActivityAt).ToListAsync(cancellationToken);
        return sessions.Where(session => session.IsActive(now)).ToArray();
    }

    public async Task SetSessionStateAsync(Guid sessionId, UserId userId, SessionAuthenticationState state, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await context.UserSessions.Where(row => row.Id == sessionId && row.UserId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.AuthenticationState, state), cancellationToken);
    }

    public async Task<bool> EndSessionAsync(Guid sessionId, UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var deleted = await context.UserSessions.Where(row => row.Id == sessionId && row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        if (deleted > 0)
        {
            context.RecordAudit(AuditEvent.Record(now, userId, AuditActorKind.User, AuditActions.UserLogout, null,
                "session", sessionId.ToString("D"), new Dictionary<string, object?> { ["result"] = "revoked" }));
            await context.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return deleted > 0;
    }

    public async Task EndAllSessionsAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var deleted = await context.UserSessions.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        if (deleted > 0)
        {
            context.RecordAudit(AuditEvent.Record(now, userId, AuditActorKind.User, AuditActions.UserLogout, null,
                "user", userId.ToString(), new Dictionary<string, object?> { ["result"] = "all_sessions_revoked" }));
            await context.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task RecordLoginFailureAsync(UserId? targetUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        context.RecordAudit(AuditEvent.Record(
            now, UserId.Anonymous, AuditActorKind.Anonymous, AuditActions.UserLoginFailed, null,
            "user", targetUserId?.ToString() ?? "unknown", new Dictionary<string, object?> { ["result"] = "denied", ["code"] = "invalid_credentials" }));
        await context.SaveChangesAsync(cancellationToken);
    }

    private static Task LockFactorChangesAsync(PlatformDbContext context, UserId userId, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({userId.Value.ToString()}, 0))", cancellationToken);

    private static async Task ReplaceRecoveryCodesAsync(PlatformDbContext context, UserId userId, IReadOnlyList<string> hashes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await context.RecoveryCodes.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        foreach (var hash in hashes)
            context.RecoveryCodes.Add(new RecoveryCode(Guid.NewGuid(), userId, hash, now));
        context.RecordAudit(AuditEvent.Record(now, userId, AuditActorKind.User, AuditActions.RecoveryCodesRegenerated, null,
            "user", userId.ToString(), new Dictionary<string, object?> { ["result"] = "regenerated", ["count"] = hashes.Count }));
    }

    public async Task<PasswordCredential?> FindCredentialByUserIdAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.PasswordCredentials.AsNoTracking().SingleOrDefaultAsync(
            credential => credential.UserId == userId, cancellationToken);
    }

    public async Task<bool> HasSecondFactorAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.TotpCredentials.AsNoTracking().AnyAsync(row => row.UserId == userId, cancellationToken)
            || await context.PasskeyCredentials.AsNoTracking().AnyAsync(row => row.UserId == userId, cancellationToken);
    }

    public async Task<TotpCredential?> FindTotpCredentialAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.TotpCredentials.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken);
    }

    public async Task<TotpEnrollmentOutcome> SaveTotpCredentialAsync(TotpCredential credential, IReadOnlyList<string> recoveryCodeHashes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockFactorChangesAsync(context, credential.UserId, cancellationToken);
        var existing = await context.TotpCredentials.SingleOrDefaultAsync(row => row.UserId == credential.UserId, cancellationToken);
        if (existing is not null)
        {
            return TotpEnrollmentOutcome.Conflict;
        }
        var issueCodes = !await context.PasskeyCredentials.AnyAsync(row => row.UserId == credential.UserId, cancellationToken);
        if (issueCodes)
            await ReplaceRecoveryCodesAsync(context, credential.UserId, recoveryCodeHashes, now, cancellationToken);
        context.TotpCredentials.Add(credential);
        context.RecordAudit(AuditEvent.Record(
            now, credential.UserId, AuditActorKind.User, AuditActions.TotpEnrolled, null,
            "user", credential.UserId.ToString(), new Dictionary<string, object?> { ["result"] = "enrolled" }));
        await SecurityNotifications.RecordAsync(context, credential.UserId, NotificationEventTypes.SecurityFactorAdded, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return issueCodes ? TotpEnrollmentOutcome.EnrolledWithRecoveryCodes : TotpEnrollmentOutcome.EnrolledWithoutRecoveryCodes;
    }

    public async Task<bool> RemoveTotpCredentialAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockFactorChangesAsync(context, userId, cancellationToken);
        var deleted = await context.TotpCredentials.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        if (deleted > 0)
        {
            context.RecordAudit(AuditEvent.Record(
                now, userId, AuditActorKind.User, AuditActions.TotpRemoved, null,
                "user", userId.ToString(), new Dictionary<string, object?> { ["result"] = "removed" }));
            await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityFactorRemoved, now, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return deleted > 0;
    }

    public async Task<bool> TryUseTotpStepAsync(UserId userId, long step, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var updated = await context.TotpCredentials
            .Where(row => row.UserId == userId && (row.LastUsedEpochStep == null || row.LastUsedEpochStep < step))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LastUsedEpochStep, step), cancellationToken);
        return updated > 0;
    }

    public async Task SaveRecoveryCodesAsync(UserId userId, IEnumerable<string> codeHashes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var hashList = codeHashes.ToList();
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockFactorChangesAsync(context, userId, cancellationToken);
        await context.RecoveryCodes.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        foreach (var hash in hashList)
        {
            context.RecoveryCodes.Add(new RecoveryCode(Guid.NewGuid(), userId, hash, now));
        }
        context.RecordAudit(AuditEvent.Record(
            now, userId, AuditActorKind.User, AuditActions.RecoveryCodesRegenerated, null,
            "user", userId.ToString(), new Dictionary<string, object?> { ["result"] = "regenerated", ["count"] = hashList.Count }));
        await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityRecoveryRegenerated, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> TryRedeemRecoveryCodeAsync(UserId userId, string codeHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var updated = await context.RecoveryCodes
            .Where(row => row.UserId == userId && row.CodeHash == codeHash && row.RedeemedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RedeemedAt, now), cancellationToken);
        if (updated > 0)
        {
            context.RecordAudit(AuditEvent.Record(
                now, userId, AuditActorKind.User, AuditActions.RecoveryCodeConsumed, null,
                "user", userId.ToString(), new Dictionary<string, object?> { ["result"] = "consumed" }));
            await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityRecoveryUsed, now, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return updated > 0;
    }

    public async Task<int> GetRemainingRecoveryCodesCountAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.RecoveryCodes.AsNoTracking().CountAsync(row => row.UserId == userId && row.RedeemedAt == null, cancellationToken);
    }

    public async Task<bool> HasPasskeysAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.PasskeyCredentials.AnyAsync(row => row.UserId == userId, cancellationToken);
    }

    public async Task<IReadOnlyList<PasskeyCredential>> ListPasskeysAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.PasskeyCredentials.AsNoTracking().Where(row => row.UserId == userId).OrderByDescending(row => row.CreatedAt).ToListAsync(cancellationToken);
    }

    public async Task<PasskeyCredential?> FindPasskeyByCredentialIdAsync(byte[] credentialId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.PasskeyCredentials.SingleOrDefaultAsync(row => row.CredentialId == credentialId, cancellationToken);
    }

    public async Task<PasskeyCredential?> FindPasskeyByIdAsync(Guid id, UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.PasskeyCredentials.SingleOrDefaultAsync(row => row.Id == id && row.UserId == userId, cancellationToken);
    }

    public async Task<bool> AddPasskeyAsync(PasskeyCredential passkey, IReadOnlyList<string> recoveryCodeHashes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockFactorChangesAsync(context, passkey.UserId, cancellationToken);
        var issueCodes = !await context.TotpCredentials.AnyAsync(row => row.UserId == passkey.UserId, cancellationToken)
            && !await context.PasskeyCredentials.AnyAsync(row => row.UserId == passkey.UserId, cancellationToken);
        if (issueCodes)
            await ReplaceRecoveryCodesAsync(context, passkey.UserId, recoveryCodeHashes, now, cancellationToken);
        context.PasskeyCredentials.Add(passkey);
        context.RecordAudit(AuditEvent.Record(
            now, passkey.UserId, AuditActorKind.User, AuditActions.PasskeyRegistered, null,
            "passkey", passkey.Id.ToString("D"), new Dictionary<string, object?> { ["name"] = passkey.Name }));
        await SecurityNotifications.RecordAsync(context, passkey.UserId, NotificationEventTypes.SecurityFactorAdded, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return issueCodes;
    }

    public async Task<bool> RemovePasskeyAsync(Guid id, UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockFactorChangesAsync(context, userId, cancellationToken);
        var cred = await context.PasskeyCredentials.SingleOrDefaultAsync(row => row.Id == id && row.UserId == userId, cancellationToken);
        if (cred is null) return false;
        context.PasskeyCredentials.Remove(cred);
        context.RecordAudit(AuditEvent.Record(
            now, userId, AuditActorKind.User, AuditActions.PasskeyRemoved, null,
            "passkey", id.ToString("D"), new Dictionary<string, object?> { ["name"] = cred.Name }));
        await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityFactorRemoved, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> UpdatePasskeyUsageAsync(Guid id, uint newCounter, DateTimeOffset usedAt, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var updated = await context.PasskeyCredentials
            .Where(row => row.Id == id && ((row.SignatureCounter == 0 && newCounter == 0) || row.SignatureCounter < newCounter))
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.SignatureCounter, newCounter)
                .SetProperty(row => row.LastUsedAt, usedAt.ToUniversalTime()), cancellationToken);
        return updated == 1;
    }

    public async Task SaveChallengeAsync(PasskeyChallenge challenge, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await context.PasskeyChallenges.Where(c => c.ExpiresAt <= challenge.CreatedAt).ExecuteDeleteAsync(cancellationToken);
        context.PasskeyChallenges.Add(challenge);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<PasskeyChallenge?> ConsumeChallengeAsync(Guid challengeId, string purpose, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var challenges = context.PasskeyChallenges.Where(c => c.Id == challengeId && c.Purpose == purpose && c.ExpiresAt > now);
        var challenge = await challenges.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (challenge is null) return null;
        return await challenges.ExecuteDeleteAsync(cancellationToken) == 1 ? challenge : null;
    }

    public async Task<bool> IsUserDisabledAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Users.AsNoTracking().Where(row => row.Id == userId)
            .Select(row => row.IsManuallyDisabled || row.IsSecurityDisabled || row.IsNoMembershipDisabled || row.DeletionRequestedAt != null)
            .SingleOrDefaultAsync(cancellationToken) ||
            await PostgreSqlUserAccessStore.HasOnlyDeletingTenantsAsync(context, userId, cancellationToken);
    }

    public async Task<string?> GetUserDisplayNameAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Users.AsNoTracking().Where(row => row.Id == userId).Select(row => row.DisplayName).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task IssueEmailTokenAsync(AccountEmailToken token, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.AccountEmailTokens.Where(row => row.UserId == token.UserId && row.Purpose == token.Purpose && row.ConsumedAt == null).ExecuteDeleteAsync(cancellationToken);
        context.AccountEmailTokens.Add(token);
        context.RecordAudit(AuditEvent.Record(token.CreatedAt, token.UserId, AuditActorKind.User,
            token.Purpose == AccountEmailPurpose.PasswordReset ? AuditActions.PasswordResetRequested : AuditActions.EmailVerificationRequested, null,
            "user", token.UserId.Value.ToString("D"), new Dictionary<string, object?> { ["userId"] = token.UserId.Value.ToString("D") }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<UserId?> FindUsableEmailTokenAsync(string tokenHash, AccountEmailPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await (from token in context.AccountEmailTokens.AsNoTracking()
                      join credential in context.PasswordCredentials.AsNoTracking() on token.UserId equals credential.UserId
                      where token.TokenHash == tokenHash && token.Purpose == purpose && token.ConsumedAt == null && token.ExpiresAt > now
                          && credential.NormalizedEmail == token.NormalizedEmail && (purpose != AccountEmailPurpose.PasswordReset || credential.EmailVerifiedAt != null)
                      select token.UserId).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> ConfirmEmailAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var token = await context.AccountEmailTokens.SingleOrDefaultAsync(row => row.TokenHash == tokenHash && row.Purpose == AccountEmailPurpose.Verification, cancellationToken);
        if (token is null || !await ConsumeAsync(context, token.Id, now, cancellationToken)) return false;
        var credential = await context.PasswordCredentials.SingleOrDefaultAsync(row => row.UserId == token.UserId, cancellationToken);
        if (credential is null || credential.NormalizedEmail != token.NormalizedEmail) return false;
        credential.MarkEmailVerified(now);
        context.RecordAudit(AuditEvent.Record(now, token.UserId, AuditActorKind.User, AuditActions.EmailVerified, null,
            "user", token.UserId.Value.ToString("D"), new Dictionary<string, object?> { ["userId"] = token.UserId.Value.ToString("D") }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> CompletePasswordResetAsync(string tokenHash, string newPasswordHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var token = await context.AccountEmailTokens.SingleOrDefaultAsync(row => row.TokenHash == tokenHash && row.Purpose == AccountEmailPurpose.PasswordReset, cancellationToken);
        if (token is null || !await ConsumeAsync(context, token.Id, now, cancellationToken)) return false;
        var credential = await context.PasswordCredentials.SingleOrDefaultAsync(row => row.UserId == token.UserId, cancellationToken);
        if (credential is null || credential.EmailVerifiedAt is null || credential.NormalizedEmail != token.NormalizedEmail) return false;
        credential.MarkPasswordChanged(newPasswordHash);
        await context.UserSessions.Where(row => row.UserId == token.UserId).ExecuteDeleteAsync(cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, token.UserId, AuditActorKind.User, AuditActions.PasswordResetCompleted, null,
            "user", token.UserId.Value.ToString("D"), new Dictionary<string, object?> { ["userId"] = token.UserId.Value.ToString("D") }));
        await SecurityNotifications.RecordAsync(context, token.UserId, NotificationEventTypes.SecurityPasswordReset, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<AccountDeletionStatus?> GetAccountDeletionAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var requestedAt = await context.Users.AsNoTracking()
            .Where(row => row.Id == userId)
            .Select(row => row.DeletionRequestedAt)
            .SingleOrDefaultAsync(cancellationToken);
        return requestedAt is { } at ? new AccountDeletionStatus(at, at.AddDays(AccountDeletionPolicy.GraceDays)) : null;
    }

    public async Task<AccountDeletionRequestOutcome> RequestAccountDeletionAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext('platform_admin_disable_guard'))", cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext('account_deletion_guard'))", cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {userId.Value} FOR UPDATE", cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == userId, cancellationToken);
        if (user is null) return AccountDeletionRequestOutcome.NotFound;
        if (user.IsDeletionRequested) return AccountDeletionRequestOutcome.AlreadyRequested;
        if (user.Role == UserRole.PlatformAdmin)
        {
            var otherAdmins = await context.Users.CountAsync(row => row.Id != userId && row.Role == UserRole.PlatformAdmin
                && !row.IsManuallyDisabled && !row.IsSecurityDisabled && !row.IsNoMembershipDisabled && row.DeletionRequestedAt == null, cancellationToken);
            if (otherAdmins == 0) return AccountDeletionRequestOutcome.LastPlatformAdmin;
        }
        else if (await PostgreSqlUserAccessStore.HasNoOtherTenantAdminAsync(context, userId, cancellationToken))
        {
            return AccountDeletionRequestOutcome.LastTenantAdmin;
        }
        user.RequestDeletion(now);
        await context.UserSessions.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.KnownSignIns.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.AccountEmailTokens.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.PasskeyChallenges.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        var shares = await context.BackupShares.Where(row => row.CreatedByUserId == userId && row.RevokedAtUtc == null && row.ExpiresAtUtc > now).ToListAsync(cancellationToken);
        foreach (var share in shares)
        {
            share.Revoke(userId, now);
            context.RecordAudit(AuditEvent.Record(now, userId, AuditActorKind.User, AuditActions.BackupShareRevoked, share.TenantId,
                "backup_share", share.Id.ToString("D"), new Dictionary<string, object?> { ["reason"] = "account_deletion", ["result"] = "revoked" }));
            await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_notify('backup_share_revoked', {share.Id.ToString("D")})", cancellationToken);
        }
        var shareIds = shares.Select(share => share.Id).ToList();
        if (shareIds.Count > 0)
        {
            var downloadSessions = await context.DownloadSessions
                .Where(row => row.ShareId != null && shareIds.Contains(row.ShareId.Value) && row.AgentId != null && row.ReleasedAt == null)
                .ToListAsync(cancellationToken);
            foreach (var downloadSession in downloadSessions)
            {
                if (downloadSession.CancelByRevocation(now)) DownloadStoreCore.RecordSessionAudit(context, downloadSession, now, "download.cancelled");
            }
        }
        context.RecordAudit(AuditEvent.Record(now, userId, AuditActorKind.User, AuditActions.AccountDeletionRequested, null,
            "user", userId.ToString(), new Dictionary<string, object?> { ["deleteAfter"] = now.AddDays(AccountDeletionPolicy.GraceDays) }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AccountDeletionRequestOutcome.Requested;
    }

    public async Task<bool> CancelAccountDeletionAsync(UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {userId.Value} FOR UPDATE", cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == userId, cancellationToken);
        if (user is null || !user.IsDeletionRequested) return false;
        user.CancelDeletion();
        context.RecordAudit(AuditEvent.Record(now, actor, actor == userId ? AuditActorKind.User : AuditActorKind.PlatformAdmin,
            AuditActions.AccountDeletionCancelled, null, "user", userId.ToString(), null));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<UserId>> ListDueAccountDeletionsAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Users.AsNoTracking()
            .Where(row => row.DeletionRequestedAt != null && row.DeletionRequestedAt <= cutoff)
            .OrderBy(row => row.DeletionRequestedAt)
            .Select(row => row.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> DeleteDueAccountAsync(UserId userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {userId.Value} FOR UPDATE", cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == userId, cancellationToken);
        if (user?.DeletionRequestedAt is not { } requestedAt || requestedAt > now.AddDays(-AccountDeletionPolicy.GraceDays)) return false;

        await context.UserSessions.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.KnownSignIns.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.AccountEmailTokens.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.PasskeyChallenges.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.RecoveryCodes.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.TotpCredentials.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.PasskeyCredentials.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.UserNotifications.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await context.DemoRequestEmailOptIns.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await PostgreSqlUserAccessStore.DeleteMembershipsAsync(context, userId, cancellationToken);
        await context.PasswordCredentials.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);

        await transaction.CreateSavepointAsync("account", cancellationToken);
        try
        {
            await context.Users.Where(row => row.Id == userId).ExecuteDeleteAsync(cancellationToken);
            await transaction.ReleaseSavepointAsync("account", cancellationToken);
        }
        catch (Exception exception) when (exception is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation }
            or DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation } })
        {
            await transaction.RollbackToSavepointAsync("account", cancellationToken);
            await context.Users.Where(row => row.Id == userId).ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.DisplayName, "Deleted account")
                .SetProperty(row => row.DeletionRequestedAt, (DateTimeOffset?)null)
                .SetProperty(row => row.IsManuallyDisabled, true)
                .SetProperty(row => row.ManualDisableReason, "account_deleted"), cancellationToken);
        }

        context.RecordAudit(AuditEvent.Record(now, userId, AuditActorKind.System, AuditActions.AccountDeleted, null,
            "user", userId.ToString(), new Dictionary<string, object?> { ["requestedAt"] = requestedAt }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static async Task<bool> ConsumeAsync(PlatformDbContext context, Guid tokenId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await context.AccountEmailTokens.Where(row => row.Id == tokenId && row.ConsumedAt == null && row.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ConsumedAt, now), cancellationToken) == 1;
}

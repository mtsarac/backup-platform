using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;

namespace BackupPlatform.Tenancy;

public sealed class InvalidPlatformRequestException(string field, string code) : Exception($"Invalid platform request field '{field}' ({code}).")
{
    public string Field { get; } = field;
    public string Code { get; } = code;
}

public sealed class PlatformAdministrationService(IPlatformAdministrationStore store, IWorkspacePlacement placement, PasswordHashService passwordHasher, TimeProvider timeProvider)
{
    public const int MaximumNameLength = 200;

    public async Task<PlatformChange<PlatformTenantItem>> CreateTenantAsync(string? name, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var validName = ValidName(name, "name");
        var area = await placement.PlaceAsync(cancellationToken);
        if (area.Outcome == WorkspacePlacementOutcome.AreaDisabled) return new(PlatformChangeOutcome.AreaDisabled);
        if (area.Outcome != WorkspacePlacementOutcome.Placed) return new(PlatformChangeOutcome.StorageAreaUnavailable);
        return await store.CreateTenantAsync(validName, area.AreaId, actor, timeProvider.GetUtcNow(), cancellationToken);
    }

    public Task<PlatformChange<PlatformTenantItem>> RenameTenantAsync(TenantId tenantId, string? name, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(actor);
        return store.RenameTenantAsync(tenantId, ValidName(name, "name"), actor, timeProvider.GetUtcNow(), cancellationToken);
    }

    public Task<PlatformChange<PlatformUserItem>> CreateUserAsync(
        string? username, string? email, string? displayName, string? password, string? role, Guid[]? tenantIds, UserId actor, CancellationToken cancellationToken)
    {
        var (name, login, address, accountRole) = ValidateAccount(displayName, username, email, role);
        ValidatePassword(password, "password");
        if (tenantIds is null || tenantIds.Any(id => id == Guid.Empty) || tenantIds.Distinct().Count() != tenantIds.Length)
        {
            throw new InvalidPlatformRequestException("tenantIds", "invalid_value");
        }
        if (tenantIds.Length > 1)
        {
            throw new InvalidPlatformRequestException("tenantIds", "single_tenant_only");
        }
        if (accountRole == UserRole.UserAdmin && tenantIds.Length == 0)
        {
            throw new InvalidPlatformRequestException("tenantIds", "membership_required");
        }
        if (accountRole == UserRole.PlatformAdmin && tenantIds.Length != 0)
        {
            throw new InvalidPlatformRequestException("tenantIds", "membership_not_allowed");
        }
        var userId = UserId.New();
        return store.CreateUserAsync(userId, name, login, address, passwordHasher.Hash(userId, password!), accountRole,
            tenantIds.Select(id => new TenantId(id)).ToArray(), actor, timeProvider.GetUtcNow(), cancellationToken);
    }

    public Task<PlatformChange<PlatformUserItem>> UpdateUserAsync(
        UserId userId, string? username, string? email, string? displayName, string? role, UserId actor, CancellationToken cancellationToken)
    {
        var (name, login, address, accountRole) = ValidateAccount(displayName, username, email, role);
        return store.UpdateUserAsync(userId, name, login, address, accountRole, actor, timeProvider.GetUtcNow(), cancellationToken);
    }

    public Task<PlatformChange<PlatformUserItem>> DisableUserAsync(UserId userId, string? reason, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(actor);
        return store.DisableUserAsync(userId, reason?.Trim(), actor, timeProvider.GetUtcNow(), cancellationToken);
    }

    public Task<PlatformChange<PlatformUserItem>> EnableUserAsync(UserId userId, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(actor);
        return store.EnableUserAsync(userId, actor, timeProvider.GetUtcNow(), cancellationToken);
    }

    public Task<PlatformChange<PlatformUserItem>> AssignTemporaryPasswordAsync(
        UserId targetUserId, string? temporaryPassword, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targetUserId);
        ArgumentNullException.ThrowIfNull(actor);
        ValidatePassword(temporaryPassword, "temporaryPassword");
        return store.AssignTemporaryPasswordAsync(targetUserId, passwordHasher.Hash(targetUserId, temporaryPassword!), actor, timeProvider.GetUtcNow(), cancellationToken);
    }

    private static void ValidatePassword(string? password, string field)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidPlatformRequestException(field, "required");
        }
        if (!PasswordPolicy.Validate(password, out var failureReason))
        {
            throw new InvalidPlatformRequestException(field, failureReason!);
        }
    }

    private static (string Name, string Username, string? Email, UserRole Role) ValidateAccount(string? displayName, string? username, string? email, string? role)
    {
        var name = ValidName(displayName, "displayName");
        try { LoginIdentifierNormalizer.Normalize(username!); }
        catch (ArgumentException) { throw new InvalidPlatformRequestException("username", "invalid_value"); }
        var trimmedEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        if (trimmedEmail is not null)
        {
            try { LoginIdentifierNormalizer.NormalizeEmail(trimmedEmail); }
            catch (ArgumentException) { throw new InvalidPlatformRequestException("email", "invalid_value"); }
        }
        if (!Enum.TryParse<UserRole>(role, out var parsedRole) || !Enum.IsDefined(parsedRole) || role != parsedRole.ToString())
        {
            throw new InvalidPlatformRequestException("role", "invalid_value");
        }
        return (name, username!.Trim(), trimmedEmail, parsedRole);
    }

    public Task<PlatformChange<PlatformMembershipItem>> AddMembershipAsync(
        TenantId tenantId, UserId userId, UserId actor, CancellationToken cancellationToken) =>
        store.AddMembershipAsync(tenantId, userId, actor, timeProvider.GetUtcNow(), cancellationToken);

    public Task<PlatformChange<PlatformMembershipItem>> RemoveMembershipAsync(
        TenantId tenantId, UserId userId, UserId actor, CancellationToken cancellationToken) =>
        store.RemoveMembershipAsync(tenantId, userId, actor, timeProvider.GetUtcNow(), cancellationToken);

    private static string ValidName(string? value, string field)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new InvalidPlatformRequestException(field, "required");
        }
        if (trimmed.Length > MaximumNameLength)
        {
            throw new InvalidPlatformRequestException(field, "too_long");
        }
        return trimmed;
    }

}

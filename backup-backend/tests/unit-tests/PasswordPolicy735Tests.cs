using BackupPlatform.Infrastructure.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Application.Platform;
using BackupPlatform.Application.Lists;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.UnitTests;

public sealed class PasswordPolicy735Tests
{
    [Theory]
    [InlineData("short12", false, "password_too_short")]
    [InlineData("eightchr", true, null)]
    [InlineData("onlylowercase", true, null)]
    [InlineData("NoClassesNeeded1", true, null)]
    [InlineData("password", false, "password_common_or_breached")]
    [InlineData("PASSWORD", false, "password_common_or_breached")]
    [InlineData("12345678", false, "password_common_or_breached")]
    [InlineData("qwerty12", false, "password_common_or_breached")]
    [InlineData("password1234", false, "password_common_or_breached")]
    [InlineData("trustno1", false, "password_common_or_breached")]
    [InlineData("qwerty123", false, "password_common_or_breached")]
    [InlineData("abc12345", false, "password_common_or_breached")]
    [InlineData("passw0rd", false, "password_common_or_breached")]
    [InlineData("1q2w3e4r", false, "password_common_or_breached")]
    [InlineData("zaq12wsx", false, "password_common_or_breached")]
    public void OwnPasswordRulesMinEightAndCommonBlocked(string password, bool expectedValid, string? expectedReason)
    {
        var valid = PasswordPolicy.Validate(password, out var reason);
        Assert.Equal(expectedValid, valid);
        Assert.Equal(expectedReason, reason);
    }

    [Fact]
    public void BlankPasswordIsRequired()
    {
        Assert.False(PasswordPolicy.Validate("   ", out var reason));
        Assert.Equal("password_required", reason);
    }

    private sealed class FakeStore : IPlatformAdministrationStore
    {
        public string? CreatedEmail;
        public string? UpdatedEmail;
        public bool TemporaryAssigned;

        public Task<PlatformCounts> GetCountsAsync(DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<long> CountFailedRunsAsync(DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PagedResult<PlatformTenantItem>> ListTenantsAsync(ListQuery query, PlatformTenantFilter filter, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformTenantDetail?> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<PlatformTenantItem>> CreateTenantAsync(string name, Guid storageAreaId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<PlatformTenantItem>> RenameTenantAsync(TenantId tenantId, string name, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChangeOutcome> RequestTenantDeletionAsync(TenantId tenantId, string? confirmation, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<bool> IsTenantDeletingAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<bool> IsVerifiedTenantDeletingAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<TenantDeletionStatus?> GetTenantDeletionAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<PagedResult<TenantDeletionReplica>>> ListTenantDeletionReplicasAsync(TenantId tenantId, ListQuery query, string? state, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<TenantDeletionRetry>> RetryStoppedTenantDeletionAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChangeOutcome> RetryTenantDeletionReplicaAsync(TenantId tenantId, Guid replicaId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChangeOutcome> ForceFinishTenantDeletionAsync(TenantId tenantId, string? confirmation, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PagedResult<PlatformUserItem>> ListUsersAsync(ListQuery query, UserRole? role, bool? disabled, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PagedResult<PlatformUserItem>> ListMembershipCandidatesAsync(ListQuery query, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<PlatformUserItem>> CreateUserAsync(UserId userId, string displayName, string username, string? email, string passwordHash, UserRole role, IReadOnlyList<TenantId> tenantIds, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
        {
            CreatedEmail = email;
            return Task.FromResult(new PlatformChange<PlatformUserItem>(PlatformChangeOutcome.Changed, new PlatformUserItem(userId, displayName, username, email, role, tenantIds.Count, false, false, false, null)));
        }
        public Task<PlatformChange<PlatformUserItem>> UpdateUserAsync(UserId userId, string displayName, string username, string? email, UserRole role, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
        {
            UpdatedEmail = email;
            return Task.FromResult(new PlatformChange<PlatformUserItem>(PlatformChangeOutcome.Changed, new PlatformUserItem(userId, displayName, username, email, role, 0, false, false, false, null)));
        }
        public Task<PlatformChange<PlatformUserItem>> DisableUserAsync(UserId userId, string? reason, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<PlatformUserItem>> EnableUserAsync(UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<PlatformUserItem>> AssignTemporaryPasswordAsync(UserId targetUserId, string passwordHash, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
        {
            TemporaryAssigned = true;
            return Task.FromResult(new PlatformChange<PlatformUserItem>(PlatformChangeOutcome.Changed, new PlatformUserItem(targetUserId, "Target", "target", null, UserRole.UserAdmin, 1, false, false, false, null)));
        }
        public Task<PagedResult<PlatformMembershipItem>?> ListMembershipsAsync(TenantId tenantId, ListQuery query, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<PlatformMembershipItem>> AddMembershipAsync(TenantId tenantId, UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PlatformChange<PlatformMembershipItem>> RemoveMembershipAsync(TenantId tenantId, UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<PagedResult<PlatformAuditItem>> ListAuditAsync(TenantId? tenantId, ListQuery query, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    private sealed class NoPlacement : IWorkspacePlacement
    {
        public Task<WorkspacePlacementResult> PlaceAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new WorkspacePlacementResult(WorkspacePlacementOutcome.NoArea));
    }

    private static (PlatformAdministrationService Service, FakeStore Store) Sut()
    {
        var store = new FakeStore();
        var service = new PlatformAdministrationService(store, new NoPlacement(), new PasswordHashService(), new FakeTimeProvider());
        return (service, store);
    }

    private static readonly UserId Actor = UserId.New();

    [Fact]
    public async Task CreateUserAcceptsEmptyEmail()
    {
        var (service, store) = Sut();
        await service.CreateUserAsync("deniz", "  ", "Deniz Kaya", "whatever-1", "PlatformAdmin", [], Actor, default);
        Assert.Null(store.CreatedEmail);
    }

    [Theory]
    [InlineData("short", "password_too_short")]
    [InlineData("password1234", "password_common_or_breached")]
    public async Task CreateUserRefusesAPasswordOutsideThePolicy(string password, string code)
    {
        var (service, store) = Sut();
        var error = await Assert.ThrowsAsync<InvalidPlatformRequestException>(() =>
            service.CreateUserAsync("deniz", null, "Deniz Kaya", password, "PlatformAdmin", [], Actor, default));
        Assert.Equal("password", error.Field);
        Assert.Equal(code, error.Code);
        Assert.Null(store.CreatedEmail);
    }

    [Fact]
    public async Task CreateUserStillRejectsMalformedEmail()
    {
        var (service, _) = Sut();
        var error = await Assert.ThrowsAsync<InvalidPlatformRequestException>(() =>
            service.CreateUserAsync("deniz", "not-an-email", "Deniz Kaya", "whatever-1", "PlatformAdmin", [], Actor, default));
        Assert.Equal("email", error.Field);
    }

    [Fact]
    public async Task CreateUserRejectsBlankInitialPassword()
    {
        var (service, _) = Sut();
        var error = await Assert.ThrowsAsync<InvalidPlatformRequestException>(() =>
            service.CreateUserAsync("deniz", null, "Deniz Kaya", "   ", "PlatformAdmin", [], Actor, default));
        Assert.Equal("password", error.Field);
    }

    [Fact]
    public async Task UpdateUserAcceptsEmptyEmail()
    {
        var (service, store) = Sut();
        await service.UpdateUserAsync(UserId.New(), "deniz", "", "Deniz Kaya", "PlatformAdmin", Actor, default);
        Assert.Null(store.UpdatedEmail);
    }

    [Theory]
    [InlineData("short", "password_too_short")]
    [InlineData("password1234", "password_common_or_breached")]
    public async Task TemporaryPasswordRefusesAPasswordOutsideThePolicy(string password, string code)
    {
        var (service, store) = Sut();
        var error = await Assert.ThrowsAsync<InvalidPlatformRequestException>(() =>
            service.AssignTemporaryPasswordAsync(UserId.New(), password, Actor, default));
        Assert.Equal("temporaryPassword", error.Field);
        Assert.Equal(code, error.Code);
        Assert.False(store.TemporaryAssigned);
    }

    [Theory]
    [InlineData("password1234")]
    [InlineData("123456789012")]
    public async Task BootstrapRefusesACommonPasswordOfTheRequiredLength(string password)
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql("Host=127.0.0.1;Port=1").Options;
        var error = await Assert.ThrowsAsync<ArgumentException>(() => UserBootstrapper.CreateInitialUserAsync(
            options, "admin", "Admin", "admin@example.com", password, CancellationToken.None));
        Assert.Contains("common", error.Message);
    }

    [Fact]
    public async Task BootstrapStillRefusesAPasswordShorterThanTwelveCharacters()
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql("Host=127.0.0.1;Port=1").Options;
        var error = await Assert.ThrowsAsync<ArgumentException>(() => UserBootstrapper.CreateInitialUserAsync(
            options, "admin", "Admin", "admin@example.com", "Zq7-mbvLp2x", CancellationToken.None));
        Assert.Contains("12", error.Message);
    }
}

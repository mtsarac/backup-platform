using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed record TransferScheduleWindowDto(DayOfWeek DayOfWeek, TimeOnly StartTime, TimeOnly EndTime, long BytesPerSecond);

public sealed record BandwidthProfileView(Guid Id, string Name, string TimeZoneId, IReadOnlyList<TransferScheduleWindowDto> Windows);

public sealed record UploadBandwidthSettings(long? Tenant, IReadOnlyDictionary<Guid, long> Agents, IReadOnlyDictionary<Guid, long> Jobs,
    Guid? TenantProfileId = null, IReadOnlyDictionary<Guid, Guid>? AgentProfiles = null, IReadOnlyDictionary<Guid, Guid>? JobProfiles = null);

public sealed record AttemptUploadLimits(long? Job, long? Agent, long? Tenant, long? TenantShare = null, TimeSpan? NextTransition = null)
{
    public bool PauseRequested => Job == 0 || Agent == 0 || Tenant == 0;
}

public enum UploadSliceAction
{
    Renew,

    Release,

    Observe
}

public interface IUploadBandwidthStore
{
    Task<UploadBandwidthSettings> GetAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<bool> SetAsync(TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, long? bytesPerSecond, UserId actor, DateTimeOffset now, CancellationToken cancellationToken, uint? expectedVersion = null);
    Task<IReadOnlyList<BandwidthProfileView>> ListProfilesAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<BandwidthProfileView?> GetProfileAsync(TenantId tenantId, Guid profileId, CancellationToken cancellationToken);
    Task<BandwidthProfileView> SaveProfileAsync(TenantId tenantId, Guid? profileId, string name, string timeZoneId, IEnumerable<TransferScheduleWindowDto> windows, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> DeleteProfileAsync(TenantId tenantId, Guid profileId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> AssignProfileAsync(TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, Guid? profileId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken, uint? expectedVersion = null);
}

public interface IUploadBandwidthPlatformStore
{
    Task<AttemptUploadLimits?> GrantAsync(BackupLeaseCommand lease, UploadSliceAction action, TimeSpan grantTtl, CancellationToken cancellationToken);
}

public sealed class UploadBandwidthService(IUploadBandwidthStore store, IUploadBandwidthPlatformStore platformStore, BackupExecutionOptions executionLimits, TimeProvider time)
{
    public static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(3);

    public static readonly TimeSpan IdleRenewalInterval = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan GrantTtl = TimeSpan.FromSeconds(10);

    public Task<UploadBandwidthSettings> GetAsync(TenantId tenantId, CancellationToken cancellationToken) => store.GetAsync(tenantId, cancellationToken);

    public Task<IReadOnlyList<BandwidthProfileView>> ListProfilesAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        store.ListProfilesAsync(tenantId, cancellationToken);

    public Task<BandwidthProfileView?> GetProfileAsync(TenantId tenantId, Guid profileId, CancellationToken cancellationToken) =>
        store.GetProfileAsync(tenantId, profileId, cancellationToken);

    public Task<BandwidthProfileView> SaveProfileAsync(TenantId tenantId, Guid? profileId, string name, string timeZoneId, IEnumerable<TransferScheduleWindowDto> windows, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(windows);
        return store.SaveProfileAsync(tenantId, profileId, name, timeZoneId, windows, actor, time.GetUtcNow(), cancellationToken);
    }

    public Task<bool> DeleteProfileAsync(TenantId tenantId, Guid profileId, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return store.DeleteProfileAsync(tenantId, profileId, actor, time.GetUtcNow(), cancellationToken);
    }

    public Task<bool> AssignProfileAsync(TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, Guid? profileId, UserId actor, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (scopeId == Guid.Empty) return Task.FromResult(false);
        return store.AssignProfileAsync(tenantId, scope, scopeId, profileId, actor, time.GetUtcNow(), cancellationToken, expectedVersion);
    }

    public Task<bool> SetAsync(TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, long? bytesPerSecond, UserId actor, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (bytesPerSecond is { } value) UploadBandwidth.Validate(value);
        if (scopeId == Guid.Empty) return Task.FromResult(false);
        return store.SetAsync(tenantId, scope, scopeId, bytesPerSecond, actor, time.GetUtcNow(), cancellationToken, expectedVersion);
    }

    public async Task<UploadPolicyResponse?> PolicyAsync(BackupLeaseCommand lease, UploadSliceAction action, CancellationToken cancellationToken)
    {
        var limits = await platformStore.GrantAsync(lease, action, GrantTtl, cancellationToken);
        if (limits is null) return null;
        var limited = limits is { Job: not null } or { Agent: not null } or { Tenant: not null };
        var refreshSeconds = (int)(limits.Tenant is null ? IdleRenewalInterval : RenewalInterval).TotalSeconds;
        if (limits.NextTransition is { TotalSeconds: > 0 } transition && (int)transition.TotalSeconds < refreshSeconds)
            refreshSeconds = Math.Max(1, (int)transition.TotalSeconds);
        return new UploadPolicyResponse
        {
            JobBytesPerSecond = limits.Job,
            AgentBytesPerSecond = limits.Agent,
            TenantShareBytesPerSecond = limits.Tenant is null ? null : limits.TenantShare ?? 0,
            PauseRequested = limits.PauseRequested,
            MinimumBytesPerSecond = limited ? Floor(lease.TenantId, limits) : null,
            RefreshAfterSeconds = refreshSeconds,
            ValidForSeconds = (int)GrantTtl.TotalSeconds
        };
    }

    private long? Floor(TenantId tenantId, AttemptUploadLimits limits)
    {
        long? floor = null;
        foreach (var candidate in new long?[]
        {
            limits.Job, limits.Agent,
            limits.Tenant is { } tenant ? Math.Max(UploadBandwidth.MinimumShareBytesPerSecond, tenant / executionLimits.TenantLimit(tenantId)) : null
        })
            if (candidate is { } value && (floor is null || value < floor)) floor = value;
        return floor;
    }
}

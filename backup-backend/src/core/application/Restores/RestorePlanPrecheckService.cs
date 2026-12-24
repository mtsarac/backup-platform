using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.Application.Restores;

public sealed record RestorePlanPrecheckRequest(DateTimeOffset? At = null, bool Latest = false, Guid? PrecheckId = null, Guid? AnchorPrecheckId = null)
{
    public void Validate()
    {
        if (At is not null && Latest) throw new ArgumentException("A target time and the latest choice are exclusive.", nameof(At));
        RestoreTargetTime.RequireWholeSeconds(At);
        if (PrecheckId == Guid.Empty) throw new InvalidRestoreRequestException("precheckId");
        if (AnchorPrecheckId == Guid.Empty) throw new InvalidRestoreRequestException("anchorPrecheckId");
    }
}

public sealed record RestorePlanPartView(int Ordinal, Guid ArtifactId, string BackupType, decimal FirstLsn, decimal LastLsn, DateTimeOffset At);

public sealed record RestorePlanPrecheckView(Guid? PrecheckId, [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RestorePlanCheckOutcome>))] RestorePlanCheckOutcome Outcome, string? Reason, Guid? ChainId, Guid? AnchorArtifactId,
    string? DatabaseName, DateTimeOffset? RequestedAt, DateTimeOffset? EffectiveAt, IReadOnlyList<RestorePlanPartView> Parts,
    RestorePointRange? NearestBefore, RestorePointRange? NearestAfter, bool RequiresConfirmation);

public sealed record AnchorPrecheckVersions(string? SourceVersion, string? TargetVersion);

public interface IRestorePlanPrecheckStore
{
    Task<bool> ExistsAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken);
    Task<IReadOnlyList<RestoreChainMember>> ListMembersAsync(TenantId tenantId, Guid jobId, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now,
        CancellationToken cancellationToken);
    Task<RestorePlanPrecheck?> GetAsync(TenantId tenantId, Guid precheckId, CancellationToken cancellationToken);
    Task SaveAsync(RestorePlanPrecheck precheck, CancellationToken cancellationToken);
    Task SupersedeAsync(TenantId tenantId, Guid precheckId, Guid supersededByPrecheckId, CancellationToken cancellationToken);
    Task<bool> HaveSourceOffsetsAsync(TenantId tenantId, IReadOnlyList<Guid> artifactIds, CancellationToken cancellationToken);
    Task<AnchorPrecheckVersions?> GetAnchorPrecheckVersionsAsync(TenantId tenantId, Guid precheckId, Guid anchorArtifactId, CancellationToken cancellationToken);
}

public sealed class RestorePlanPrecheckService(IRestorePlanPrecheckStore store, TimeProvider time)
{
    public async Task<RestorePlanPrecheckView> PrecheckAsync(TenantId tenantId, Guid jobId, RestorePlanPrecheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        if (!await store.ExistsAsync(tenantId, jobId, cancellationToken)) throw new JobNotFoundException();
        var now = time.GetUtcNow();
        var from = (request.At ?? now).AddDays(-RestorePointQuery.MaximumDays);
        var members = await store.ListMembersAsync(tenantId, jobId, from, now, now, cancellationToken);
        var resolution = RestorePointResolver.Resolve(members, request.At, now, request.Latest);
        var (sourceVersion, targetVersion) = await VersionsAsync(tenantId, request, resolution, cancellationToken);
        if (request.PrecheckId is { } precheckId)
        {
            var stored = await store.GetAsync(tenantId, precheckId, cancellationToken) ?? throw new InvalidRestoreRequestException("precheckId");
            var revalidated = await RequireSourceOffsetsAsync(tenantId,
                RestorePlanValidator.Revalidate(stored.Plan, resolution, members, sourceVersion, targetVersion), cancellationToken);
            if (!revalidated.RequiresConfirmation) return View(revalidated.IsValid ? stored.Id : null, revalidated, resolution, requiresConfirmation: false);
            RestorePlanPrecheck? fresh = null;
            if (revalidated.Plan is not null) fresh = await SaveAsync(tenantId, jobId, revalidated.Plan, now, cancellationToken);
            if (fresh is not null) await store.SupersedeAsync(tenantId, stored.Id, fresh.Id, cancellationToken);
            return View(fresh?.Id, revalidated, resolution, requiresConfirmation: true);
        }
        var check = await RequireSourceOffsetsAsync(tenantId,
            RestorePlanValidator.Check(resolution, members, sourceVersion, targetVersion), cancellationToken);
        if (check.Plan is null) return View(null, check, resolution, requiresConfirmation: false);
        var saved = await SaveAsync(tenantId, jobId, check.Plan, now, cancellationToken);
        return View(saved.Id, check, resolution, requiresConfirmation: false);
    }

    private async Task<(string? Source, string? Target)> VersionsAsync(TenantId tenantId, RestorePlanPrecheckRequest request,
        RestorePointResolution resolution, CancellationToken cancellationToken)
    {
        if (request.AnchorPrecheckId is not { } precheckId) return (null, null);
        var anchorArtifactId = resolution.Paths.FirstOrDefault(path => path.ChainId == resolution.Target?.ChainId)?.AnchorArtifactId;
        if (anchorArtifactId is not { } anchor) return (null, null);
        var versions = await store.GetAnchorPrecheckVersionsAsync(tenantId, precheckId, anchor, cancellationToken)
            ?? throw new InvalidRestoreRequestException("anchorPrecheckId");
        return (versions.SourceVersion, versions.TargetVersion);
    }

    private async Task<RestorePlanCheck> RequireSourceOffsetsAsync(TenantId tenantId, RestorePlanCheck check, CancellationToken cancellationToken) =>
        check.Plan?.PartsNeedingSourceOffset() is { Count: > 0 } needed && !await store.HaveSourceOffsetsAsync(tenantId, needed, cancellationToken)
            ? new(RestorePlanCheckOutcome.Invalid, null, RestorePlanReasons.SourceTimeZoneUnknown)
            : check;

    private async Task<RestorePlanPrecheck> SaveAsync(TenantId tenantId, Guid jobId, RestorePlan plan, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var precheck = new RestorePlanPrecheck(Guid.NewGuid(), tenantId, jobId, plan, now);
        await store.SaveAsync(precheck, cancellationToken);
        return precheck;
    }

    private static RestorePlanPrecheckView View(Guid? precheckId, RestorePlanCheck check, RestorePointResolution resolution, bool requiresConfirmation)
    {
        var parts = check.Plan is null ? Array.Empty<RestorePlanPartView>()
            : [.. check.Plan.Parts.Select(part => new RestorePlanPartView(part.Ordinal, part.ArtifactId, part.BackupType, part.FirstLsn, part.LastLsn, part.At))];
        return new(precheckId, check.Outcome, check.Reason, check.Plan?.ChainId, check.Plan?.AnchorArtifactId, check.Plan?.DatabaseName,
            check.Plan?.RequestedAt ?? resolution.Target?.RequestedAt, check.Plan?.EffectiveAt ?? resolution.Target?.EffectiveAt,
            parts, check.NearestBefore ?? resolution.Target?.NearestBefore, check.NearestAfter ?? resolution.Target?.NearestAfter, requiresConfirmation);
    }
}

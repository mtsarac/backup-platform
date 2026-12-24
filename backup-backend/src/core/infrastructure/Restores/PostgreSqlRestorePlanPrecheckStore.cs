using BackupPlatform.Application.Restores;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Restores;

public sealed class PostgreSqlRestorePlanPrecheckStore(DbContextOptions<PlatformDbContext> options, ITenantContext tenant) : IRestorePlanPrecheckStore
{
    public async Task<bool> ExistsAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return await context.BackupJobs.AsNoTracking().AnyAsync(job => job.TenantId == tenantId && job.Id == jobId, cancellationToken);
    }

    public async Task<IReadOnlyList<RestoreChainMember>> ListMembersAsync(TenantId tenantId, Guid jobId, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return await RestorePointMemberQuery.LoadAsync(context, tenantId, jobId, from, to, now, cancellationToken);
    }

    public async Task<bool> HaveSourceOffsetsAsync(TenantId tenantId, IReadOnlyList<Guid> artifactIds, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return !await context.BackupArtifacts.AsNoTracking()
            .AnyAsync(artifact => artifact.TenantId == tenantId && artifactIds.Contains(artifact.Id) && artifact.SourceUtcOffsetMinutes == null, cancellationToken);
    }

    public async Task<RestorePlanPrecheck?> GetAsync(TenantId tenantId, Guid precheckId, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return await context.RestorePlanPrechecks.AsNoTracking().SingleOrDefaultAsync(precheck => precheck.TenantId == tenantId && precheck.Id == precheckId, cancellationToken);
    }

    public async Task SaveAsync(RestorePlanPrecheck precheck, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(precheck);
        await using var context = new PlatformDbContext(options, tenant);
        context.RestorePlanPrechecks.Add(precheck);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task SupersedeAsync(TenantId tenantId, Guid precheckId, Guid supersededByPrecheckId, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        await context.RestorePlanPrechecks.Where(precheck => precheck.TenantId == tenantId && precheck.Id == precheckId && precheck.SupersededByPrecheckId == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(precheck => precheck.SupersededByPrecheckId, supersededByPrecheckId), cancellationToken);
    }

    public async Task<AnchorPrecheckVersions?> GetAnchorPrecheckVersionsAsync(TenantId tenantId, Guid precheckId, Guid anchorArtifactId, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        var result = await context.RestoreOperations.AsNoTracking()
            .Where(operation => operation.TenantId == tenantId && operation.Id == precheckId && operation.ArtifactId == anchorArtifactId &&
                operation.Purpose == RestorePurpose.Precheck && operation.Status == RestoreStatus.Succeeded && operation.TargetState == RestoreTargetState.NotModified)
            .Select(operation => operation.ResultJson).SingleOrDefaultAsync(cancellationToken);
        if (RestoreInputValidation.ReadResult(result) is not { } report) return null;
        return new AnchorPrecheckVersions(report.SourceBackup?.SourceServerVersion, report.TargetServer?.Version);
    }
}

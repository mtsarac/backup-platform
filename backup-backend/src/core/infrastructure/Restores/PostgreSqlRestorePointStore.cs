using BackupPlatform.Application.Restores;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Restores;

internal static class RestorePointMemberQuery
{
    internal static async Task<IReadOnlyList<RestoreChainMember>> LoadAsync(PlatformDbContext context, TenantId tenantId, Guid jobId,
        DateTimeOffset rangeFrom, DateTimeOffset to, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var chainIds = await context.BackupChains.AsNoTracking()
            .Where(chain => chain.TenantId == tenantId && chain.JobId == jobId && chain.CreatedAt <= to && (chain.ClosedAt == null || chain.ClosedAt >= rangeFrom))
            .Select(chain => chain.Id).ToListAsync(cancellationToken);
        if (chainIds.Count == 0) return [];

        var lookback = new List<Guid>();
        foreach (var chainId in chainIds)
        {
            var id = await context.BackupArtifacts.AsNoTracking()
                .Where(artifact => artifact.TenantId == tenantId && artifact.ChainId == chainId && artifact.BackupType == BackupTypes.TransactionLog
                    && artifact.BackupFinishedAt < rangeFrom)
                .OrderByDescending(artifact => artifact.BackupFinishedAt).ThenByDescending(artifact => artifact.Id)
                .Select(artifact => artifact.Id).FirstOrDefaultAsync(cancellationToken);
            if (id != Guid.Empty) lookback.Add(id);
        }

        var rows = await (from artifact in context.BackupArtifacts.AsNoTracking()
                          join chain in context.BackupChains.AsNoTracking() on artifact.ChainId!.Value equals chain.Id
                          where artifact.TenantId == tenantId && chain.TenantId == tenantId && chain.JobId == jobId
                              && chain.CreatedAt <= to && (chain.ClosedAt == null || chain.ClosedAt >= rangeFrom)
                              && artifact.BackupFinishedAt != null && artifact.BackupFinishedAt <= to
                              && (artifact.BackupType != BackupTypes.TransactionLog || artifact.BackupFinishedAt >= rangeFrom || lookback.Contains(artifact.Id))
                          select new
                          {
                              ArtifactId = artifact.Id,
                              ChainId = chain.Id,
                              chain.AnchorArtifactId,
                              chain.DatabaseName,
                              chain.DatabaseFamilyId,
                              artifact.BackupType,
                              artifact.FirstLsn,
                              artifact.LastLsn,
                              artifact.AnchorBaseLsn,
                              artifact.DifferentialBaseLsn,
                              artifact.RecoveryForkId,
                              artifact.ForkPointLsn,
                              artifact.BackupFinishedAt,
                              artifact.LastValidRestoreTime,
                              artifact.HasBulkLoggedData,
                              artifact.RecoveryModel,
                              artifact.IsCopyOnly,
                              chain.AdmissionState,
                              chain.BrokenReason,
                              IsRestorable = artifact.Replicas.Any(replica => replica.VerificationState == "Verified" &&
                                  (replica.Status == BackupReplicaStatus.Available ||
                                   (replica.Status == BackupReplicaStatus.DeletePending && replica.DeleteAfter > now))),
                              IsCommittedForRemoval = !artifact.Replicas.Any(replica => replica.VerificationState == "Verified" && replica.Status == BackupReplicaStatus.Available)
                          }).ToListAsync(cancellationToken);

        return [.. rows.Select(row => new RestoreChainMember
        {
            ArtifactId = row.ArtifactId,
            ChainId = row.ChainId,
            AnchorArtifactId = row.AnchorArtifactId,
            DatabaseName = row.DatabaseName,
            DatabaseFamilyId = row.DatabaseFamilyId,
            BackupType = row.BackupType,
            FirstLsn = row.FirstLsn ?? 0,
            LastLsn = row.LastLsn ?? 0,
            AnchorBaseLsn = row.AnchorBaseLsn,
            DifferentialBaseLsn = row.DifferentialBaseLsn,
            RecoveryForkId = row.RecoveryForkId ?? Guid.Empty,
            ForkPointLsn = row.ForkPointLsn,
            BackupFinishedAt = row.BackupFinishedAt!.Value,
            LastValidRestoreTime = row.LastValidRestoreTime,
            HasBulkLoggedData = row.HasBulkLoggedData ?? false,
            RecoveryModel = row.RecoveryModel,
            IsCopyOnly = row.IsCopyOnly ?? false,
            IsRestorable = row.IsRestorable,
            IsCommittedForRemoval = row.IsCommittedForRemoval,
            AdmissionState = row.AdmissionState,
            BrokenReason = row.BrokenReason
        })];
    }
}

public sealed class PostgreSqlRestorePointStore(DbContextOptions<PlatformDbContext> options, ITenantContext tenant) : IRestorePointStore
{
    public async Task<bool> ExistsAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return await context.BackupJobs.AsNoTracking().AnyAsync(job => job.TenantId == tenantId && job.Id == jobId, cancellationToken);
    }

    public async Task<IReadOnlyList<RestoreChainMember>> ListMembersAsync(TenantId tenantId, Guid jobId, DateTimeOffset from, DateTimeOffset to,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return await RestorePointMemberQuery.LoadAsync(context, tenantId, jobId, from, to, now, cancellationToken);
    }
}

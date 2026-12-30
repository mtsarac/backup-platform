using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal static class ChainContinuity
{
    internal static async Task<bool> HasRestorableAnchorAsync(PlatformDbContext context, BackupChain chain, DateTimeOffset now, CancellationToken cancellationToken, Guid? missingReplicaId = null)
    {
        var members = await LoadMembersAsync(context, chain, now, cancellationToken, missingReplicaId);
        return members.Any(item => item.ArtifactId == chain.AnchorArtifactId && item.IsRestorable);
    }

    internal static async Task<bool> HasUnbrokenPathAsync(PlatformDbContext context, BackupChain chain, DateTimeOffset now, CancellationToken cancellationToken, Guid? missingReplicaId = null)
    {
        var members = await LoadMembersAsync(context, chain, now, cancellationToken, missingReplicaId);
        if (!members.Any(item => item.ArtifactId == chain.AnchorArtifactId && item.IsRestorable)) return false;
        var path = RestorePointResolver.Resolve(members, null, now).Paths
            .FirstOrDefault(item => item.ChainId == chain.Id && item.AnchorArtifactId == chain.AnchorArtifactId);
        var logFrontier = members.Where(item => item.BackupType == BackupTypes.TransactionLog)
            .Select(item => item.LastLsn).DefaultIfEmpty(0).Max();
        return path is not null && path.Members.Max(item => item.LastLsn) >= logFrontier;
    }

    private static async Task<IReadOnlyList<RestoreChainMember>> LoadMembersAsync(PlatformDbContext context, BackupChain chain, DateTimeOffset now,
        CancellationToken cancellationToken, Guid? missingReplicaId)
    {
        var rows = await (from artifact in context.BackupArtifacts.AsNoTracking()
                          where artifact.TenantId == chain.TenantId && artifact.ChainId == chain.Id
                          join replica in context.BackupReplicas.AsNoTracking().Where(item => item.TenantId == chain.TenantId
                              && item.Status != BackupReplicaStatus.Deleted && item.Id != missingReplicaId)
                              on artifact.Id equals replica.ArtifactId into copies
                          from copy in copies.DefaultIfEmpty()
                          select new { artifact, copy }).ToListAsync(cancellationToken);
        return [.. rows.GroupBy(row => row.artifact.Id).Select(group =>
        {
            var artifact = group.First().artifact;
            return new RestoreChainMember
            {
                ArtifactId = artifact.Id,
                ChainId = chain.Id,
                AnchorArtifactId = chain.AnchorArtifactId,
                DatabaseName = chain.DatabaseName,
                DatabaseFamilyId = chain.DatabaseFamilyId,
                BackupType = artifact.BackupType,
                FirstLsn = artifact.FirstLsn ?? 0,
                LastLsn = artifact.LastLsn ?? 0,
                AnchorBaseLsn = artifact.AnchorBaseLsn,
                DifferentialBaseLsn = artifact.DifferentialBaseLsn,
                RecoveryForkId = artifact.RecoveryForkId ?? Guid.Empty,
                ForkPointLsn = artifact.ForkPointLsn,
                BackupFinishedAt = artifact.BackupFinishedAt ?? artifact.CreatedAt,
                LastValidRestoreTime = artifact.LastValidRestoreTime,
                HasBulkLoggedData = artifact.HasBulkLoggedData ?? false,
                IsCopyOnly = artifact.IsCopyOnly ?? false,
                IsRestorable = group.Any(item => item.copy is not null && SoundCopy.IsSound(RestoreSource.From(item.artifact, item.copy), now)),
                AdmissionState = chain.AdmissionState,
                BrokenReason = chain.BrokenReason
            };
        })];
    }
}

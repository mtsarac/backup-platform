using BackupPlatform.Domain.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlReplicaMissingReporter(DbContextOptions<PlatformDbContext> options) : IReplicaMissingReporter
{
    public async Task ReportMissingAsync(TenantId tenantId, Guid replicaId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await MarkMissingAsync(context, tenantId, replicaId, cancellationToken)) return;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static async Task<bool> MarkMissingAsync(PlatformDbContext context, TenantId tenantId, Guid replicaId, CancellationToken cancellationToken)
    {
        var artifactId = await context.BackupReplicas.AsNoTracking().Where(r => r.TenantId == tenantId && r.Id == replicaId)
            .Select(r => (Guid?)r.ArtifactId).SingleOrDefaultAsync(cancellationToken);
        if (artifactId is not { } artifact) return false;
        await RetentionArtifacts.LockRetentionAsync(context, tenantId, cancellationToken);
        await context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM backup_artifacts WHERE "TenantId" = {tenantId.Value} AND "Id" = {artifact} FOR NO KEY UPDATE
            """).ToListAsync(cancellationToken);
        var replica = await context.BackupReplicas.SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == replicaId, cancellationToken);
        if (replica is null || !replica.MarkMissing()) return false;
        var now = TimeProvider.System.GetUtcNow();
        var chainId = await context.BackupArtifacts.AsNoTracking()
            .Where(artifact => artifact.TenantId == tenantId && artifact.Id == artifactId)
            .Select(artifact => (Guid?)artifact.ChainId).SingleOrDefaultAsync(cancellationToken);
        if (chainId is { } id)
        {
            var chain = await context.BackupChains.SingleOrDefaultAsync(item => item.TenantId == tenantId && item.Id == id
                && item.AdmissionState == BackupChainAdmissionState.Active, cancellationToken);
            var others = await context.BackupReplicas.AsNoTracking().Where(item => item.TenantId == tenantId
                && item.ArtifactId == artifactId && item.Id != replicaId).ToListAsync(cancellationToken);
            if (chain is not null && !replica.IsRestorable(now) && !others.Any(item => item.IsRestorable(now)))
                chain.ObserveRequiredMemberUnavailable(now);
        }
        return true;
    }
}

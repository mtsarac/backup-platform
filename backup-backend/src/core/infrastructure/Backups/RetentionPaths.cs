using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal static class RetentionPaths
{
    internal static async Task<Guid?> JobIdAsync(PlatformDbContext context, TenantId tenantId, Guid attemptId, CancellationToken cancellationToken) =>
        await (from attempt in context.BackupRunAttempts.AsNoTracking()
               join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
               where attempt.TenantId == tenantId && attempt.Id == attemptId
               select (Guid?)run.JobId).SingleOrDefaultAsync(cancellationToken);

    internal static Task<IReadOnlyList<RestoreChainMember>> MembersAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        RestorePointMemberQuery.LoadAsync(context, tenantId, jobId, DateTimeOffset.MinValue, now, now, cancellationToken);

    internal static DateTimeOffset KeepFrom(DateTimeOffset now, DateTimeOffset? acceptedAt, DateTimeOffset? expiresAt) =>
        acceptedAt is { } accepted && expiresAt is { } expires && expires > accepted
            ? now - (expires - accepted)
            : DateTimeOffset.MinValue;

    internal static async Task<IReadOnlySet<Guid>> PinnedReplicaIdsAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken) =>
        (await context.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT pin."ReplicaId" AS "Value"
            FROM restore_replica_pins pin
            JOIN backup_replicas replica ON replica."Id" = pin."ReplicaId" AND replica."TenantId" = pin."TenantId"
            WHERE pin."ReleasedAt" IS NULL AND pin."TenantId" = {tenantId.Value}
            """).ToListAsync(cancellationToken)).ToHashSet();

    internal static async Task<IReadOnlySet<Guid>> PinnedArtifactIdsAsync(PlatformDbContext context, TenantId tenantId, IReadOnlySet<Guid> pinnedReplicaIds,
        CancellationToken cancellationToken) =>
        pinnedReplicaIds.Count == 0
            ? new HashSet<Guid>()
            : (await context.BackupReplicas.AsNoTracking()
                .Where(replica => replica.TenantId == tenantId && pinnedReplicaIds.Contains(replica.Id))
                .Select(replica => replica.ArtifactId).Distinct().ToListAsync(cancellationToken)).ToHashSet();

    internal static async Task<bool> IsNeededAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, Guid artifactId, DateTimeOffset now,
        DateTimeOffset keepFrom, IReadOnlySet<Guid>? pinnedReplicaIds, CancellationToken cancellationToken)
    {
        var members = await MembersAsync(context, tenantId, jobId, now, cancellationToken);
        if (members.Count == 0) return false;
        var pinnedArtifacts = pinnedReplicaIds is null
            ? new HashSet<Guid>()
            : await PinnedArtifactIdsAsync(context, tenantId, pinnedReplicaIds, cancellationToken);
        return RetentionPathGuard.Decide(members, keepFrom, now, pinnedArtifacts).NeededArtifactIds.Contains(artifactId);
    }
}

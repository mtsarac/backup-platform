using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Restores;

internal static class RestorePointMemberQuery
{
    internal static async Task<bool> OnlyByDownloadWithoutChainAsync(PlatformDbContext context, TenantId tenantId, Guid jobId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await ReadJobAsync(context, tenantId, jobId, cancellationToken) is not { } job) return false;
        var rows = from run in context.BackupRuns.AsNoTracking()
                   join attempt in context.BackupRunAttempts.AsNoTracking() on run.Id equals attempt.RunId
                   join artifact in context.BackupArtifacts.AsNoTracking() on attempt.Id equals artifact.AttemptId
                   join replica in context.BackupReplicas.AsNoTracking() on artifact.Id equals replica.ArtifactId
                   where run.TenantId == tenantId && run.JobId == jobId && attempt.TenantId == tenantId && artifact.TenantId == tenantId
                       && artifact.ChainId == null && replica.TenantId == tenantId && replica.Status == BackupReplicaStatus.Available
                   select new RestoreSource(artifact.BackupType, artifact.SourceMetadataJson, replica.Status, replica.DeleteAfter,
                       replica.VerificationState, replica.VerifiedAt, replica.ChecksumAlgorithm, replica.Checksum.Length, replica.ExecutionLocation,
                       replica.OwningAgentId, replica.StorageProvider, replica.StorageTarget, replica.StorageConnectionId,
                       replica.Checksum, replica.SizeBytes, artifact.ArtifactChecksum, artifact.SizeBytes, artifact.ChecksumAlgorithm);
        var downloadable = false;
        await foreach (var source in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (BackupRetrievability.CanBeRestored(source, job.AgentId, job.Revoked, job.Direct, now)) return false;
            downloadable |= BackupRetrievability.CanBeDownloaded(source, job.AgentId, job.Revoked, now);
        }
        return downloadable;
    }

    private sealed record JobAccess(AgentId AgentId, bool Revoked, bool Direct);

    private static Task<JobAccess?> ReadJobAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, CancellationToken cancellationToken) =>
        context.BackupJobs.AsNoTracking()
            .Where(job => job.TenantId == tenantId && job.Id == jobId)
            .Select(job => new JobAccess(job.AgentId,
                context.Agents.Any(agent => agent.TenantId == tenantId && agent.Id == job.AgentId && agent.Status == AgentStatus.Revoked),
                context.AgentCapabilities.Any(capability => capability.TenantId == tenantId && capability.AgentId == job.AgentId
                    && capability.Identifier == TaskStorageProtocol.DirectCapability && capability.Support == CapabilitySupport.Supported)))
            .SingleOrDefaultAsync(cancellationToken);

    internal static async Task<IReadOnlyList<RestoreChainMember>> LoadAsync(PlatformDbContext context, TenantId tenantId, Guid jobId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var job = await ReadJobAsync(context, tenantId, jobId, cancellationToken);
        if (job is null) return [];

        var rows = await (from chain in context.BackupChains.AsNoTracking()
                          join artifact in context.BackupArtifacts.AsNoTracking() on (Guid?)chain.Id equals artifact.ChainId
                          join replica in context.BackupReplicas.AsNoTracking() on artifact.Id equals replica.ArtifactId
                          where chain.TenantId == tenantId && chain.JobId == jobId && artifact.TenantId == tenantId && artifact.BackupFinishedAt != null
                              && replica.TenantId == tenantId && replica.Status != BackupReplicaStatus.Deleted
                          select new
                          {
                              ArtifactId = artifact.Id,
                              ChainId = chain.Id,
                              chain.AnchorArtifactId,
                              chain.DatabaseName,
                              chain.DatabaseFamilyId,
                              chain.AdmissionState,
                              chain.BrokenReason,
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
                              artifact.SourceMetadataJson,
                              replica.Status,
                              replica.DeleteAfter,
                              replica.VerificationState,
                              replica.VerifiedAt,
                              replica.ChecksumAlgorithm,
                              ChecksumLength = replica.Checksum.Length,
                              replica.ExecutionLocation,
                              replica.OwningAgentId,
                              replica.StorageProvider,
                              replica.StorageTarget,
                              replica.Checksum,
                              replica.SizeBytes,
                              artifact.ArtifactChecksum,
                              ArtifactSizeBytes = artifact.SizeBytes,
                              ArtifactChecksumAlgorithm = artifact.ChecksumAlgorithm,
                              replica.StorageConnectionId
                          }).ToListAsync(cancellationToken);

        var verdicts = new Dictionary<RestoreSource, bool>();
        bool Restorable(in RestoreSource source)
        {
            var alike = source;
            if (!verdicts.TryGetValue(alike, out var verdict))
                verdicts[alike] = verdict = BackupRetrievability.CanBeRestored(source, job.AgentId, job.Revoked, job.Direct, now);
            return verdict;
        }

        return [.. rows.GroupBy(row => row.ArtifactId).Select(copies =>
        {
            var row = copies.First();
            var sources = copies.Select(copy => new RestoreSource(copy.BackupType, copy.SourceMetadataJson,
                copy.Status, copy.DeleteAfter, copy.VerificationState, copy.VerifiedAt, copy.ChecksumAlgorithm,
                copy.ChecksumLength, copy.ExecutionLocation, copy.OwningAgentId, copy.StorageProvider, copy.StorageTarget, copy.StorageConnectionId,
                copy.Checksum, copy.SizeBytes, copy.ArtifactChecksum, copy.ArtifactSizeBytes, copy.ArtifactChecksumAlgorithm));
            var restorable = sources.Any(source => Restorable(source));
            return new RestoreChainMember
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
                IsRestorable = restorable,
                IsDownloadable = !restorable && sources.Any(source => BackupRetrievability.CanBeDownloaded(source, job.AgentId, job.Revoked, now)),
                AdmissionState = row.AdmissionState,
                BrokenReason = row.BrokenReason
            };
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

    public async Task<IReadOnlyList<RestoreChainMember>> ListMembersAsync(TenantId tenantId, Guid jobId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return await RestorePointMemberQuery.LoadAsync(context, tenantId, jobId, now, cancellationToken);
    }
}

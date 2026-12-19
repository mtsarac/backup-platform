using System.Text.Json;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Storage;

internal enum S3UploadGrantStatus
{
    Open,
    Completed,
    Aborted
}

internal sealed record S3UploadGrantState(
    Guid OwnerId,
    Guid DestinationId,
    Guid AgentId,
    Guid? RunId,
    Guid? JobId,
    string Key,
    string UploadId,
    long ExpectedLength,
    string ExpectedChecksum,
    long PartSizeBytes,
    DateTimeOffset CreatedAt,
    S3UploadGrantStatus Status = S3UploadGrantStatus.Open,
    string? CompletedETag = null,
    DateTimeOffset? CompletedAt = null)
{
    public int PartCount => (int)((ExpectedLength + PartSizeBytes - 1) / PartSizeBytes);
}

internal sealed class S3UploadGrantStore(DbContextOptions<PlatformDbContext> options)
{
    internal const string BackupGrantProvider = "s3-multipart-grant";
    internal const string ReplicaRepairTargetGrantProvider = "s3-replica-repair-target-grant";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<S3UploadGrantState?> GetAsync(TenantId tenantId, Guid rowAttemptId, Guid destinationId, CancellationToken cancellationToken,
        string grantProvider = BackupGrantProvider)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var row = await context.Set<TransferCheckpoint>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.TenantId == tenantId && x.AttemptId == rowAttemptId && x.StorageProvider == grantProvider && x.DestinationId == destinationId,
            cancellationToken);
        return row?.ProviderState is { } state ? JsonSerializer.Deserialize<S3UploadGrantState>(state, Json) : null;
    }

    public async Task<IReadOnlyList<S3UploadGrantState>> ListAsync(TenantId tenantId, Guid rowAttemptId,
        CancellationToken cancellationToken, string grantProvider = BackupGrantProvider)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var rows = await context.Set<TransferCheckpoint>().AsNoTracking().Where(x =>
            x.TenantId == tenantId && x.AttemptId == rowAttemptId && x.StorageProvider == grantProvider).ToListAsync(cancellationToken);
        return rows.Select(row => JsonSerializer.Deserialize<S3UploadGrantState>(row.ProviderState!, Json))
            .OfType<S3UploadGrantState>().ToArray();
    }

    public async Task<(Guid RunId, Guid JobId)?> OwnershipAsync(TenantId tenantId, Guid rowAttemptId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var attempt = await context.BackupRunAttempts.AsNoTracking()
            .Where(row => row.TenantId == tenantId && row.Id == rowAttemptId)
            .Select(row => new { row.RunId }).SingleOrDefaultAsync(cancellationToken);
        if (attempt is null) return null;
        var jobId = await context.BackupRuns.AsNoTracking()
            .Where(run => run.TenantId == tenantId && run.Id == attempt.RunId)
            .Select(run => (Guid?)run.JobId).SingleOrDefaultAsync(cancellationToken);
        return jobId is null ? null : (attempt.RunId, jobId.Value);
    }

    public async Task<bool> IsCommittedAsync(TenantId tenantId, Guid destinationId, string key, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.BackupReplicas.AsNoTracking().AnyAsync(replica =>
            replica.TenantId == tenantId && replica.Key == key && replica.StorageConnectionId == destinationId
            && replica.VerificationState == "Verified" && replica.Status != BackupReplicaStatus.Deleted,
            cancellationToken);
    }

    public async Task SaveAsync(TenantId tenantId, Guid rowAttemptId, S3UploadGrantState state, CancellationToken cancellationToken,
        string grantProvider = BackupGrantProvider)
    {
        var serialized = JsonSerializer.Serialize(state, Json);
        var recordedAt = DateTimeOffset.UtcNow;
        for (var attempt = 0; ; attempt++)
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            var rows = context.Set<TransferCheckpoint>();
            var updated = await rows
                .Where(x => x.TenantId == tenantId && x.AttemptId == rowAttemptId && x.StorageProvider == grantProvider && x.DestinationId == state.DestinationId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.ProviderState, serialized).SetProperty(x => x.RecordedAt, recordedAt), cancellationToken);
            if (updated > 0) return;
            rows.Add(new TransferCheckpoint(tenantId, rowAttemptId, grantProvider, state.DestinationId, 0, serialized, recordedAt));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
            }
        }
    }
}

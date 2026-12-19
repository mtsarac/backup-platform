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
    Guid AttemptId,
    Guid DestinationId,
    Guid AgentId,
    Guid RunId,
    Guid JobId,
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
    private const string GrantProvider = "s3-multipart-grant";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<S3UploadGrantState?> GetAsync(TenantId tenantId, Guid attemptId, Guid destinationId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var row = await context.Set<TransferCheckpoint>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.TenantId == tenantId && x.AttemptId == attemptId && x.StorageProvider == GrantProvider && x.DestinationId == destinationId,
            cancellationToken);
        return row?.ProviderState is { } state ? JsonSerializer.Deserialize<S3UploadGrantState>(state, Json) : null;
    }

    public async Task SaveAsync(TenantId tenantId, S3UploadGrantState state, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var rows = context.Set<TransferCheckpoint>();
        var previous = await rows.SingleOrDefaultAsync(x =>
            x.TenantId == tenantId && x.AttemptId == state.AttemptId && x.StorageProvider == GrantProvider && x.DestinationId == state.DestinationId,
            cancellationToken);
        if (previous is not null) rows.Remove(previous);
        rows.Add(new TransferCheckpoint(tenantId, state.AttemptId, GrantProvider, state.DestinationId, 0,
            JsonSerializer.Serialize(state, Json), DateTimeOffset.UtcNow));
        await context.SaveChangesAsync(cancellationToken);
    }
}

using BackupPlatform.Api.Endpoints;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Storage;

internal sealed record TransferCleanupReport(int AbortedUploads, int DeletedObjects, int Skipped, int Refused, int Failed);

internal sealed class TerminalTransferCleanup(
    DbContextOptions<PlatformDbContext> options,
    S3UploadGrantStore grants,
    IStorageConnectionPlatformStore connections,
    S3MultipartGrantClient s3,
    ISecretProvider secrets,
    TimeProvider time)
{
    public async Task<TransferCleanupReport> CleanupAsync(TenantId tenantId, Guid attemptId, Guid? destinationId,
        CancellationToken cancellationToken)
    {
        var ownership = await OwnershipAsync(tenantId, attemptId, cancellationToken);
        if (ownership is not { } run) return new(0, 0, 0, 0, 0);

        var aborted = 0;
        var deleted = 0;
        var skipped = 0;
        var refused = 0;
        var failed = 0;
        foreach (var state in await grants.ListAsync(tenantId, attemptId, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (destinationId is { } only && state.DestinationId != only) continue;
            if (state.Status is S3UploadGrantStatus.Completed or S3UploadGrantStatus.Aborted)
            {
                skipped++;
                continue;
            }
            if (!Owns(tenantId, attemptId, run.RunId, run.JobId, state))
            {
                refused++;
                await AuditAsync(tenantId, attemptId, state.DestinationId, run.RunId, "refused", "key_outside_run", cancellationToken);
                continue;
            }

            var connection = (await connections.FindAsync(state.DestinationId, tenantId, cancellationToken))?.Connection;
            if (connection is null)
            {
                failed++;
                await AuditAsync(tenantId, attemptId, state.DestinationId, run.RunId, "failed", "connection_unavailable", cancellationToken);
                continue;
            }
            var credential = await S3MultipartGrantEndpoints.CredentialAsync(connection, secrets, cancellationToken);
            if (credential is null)
            {
                failed++;
                await AuditAsync(tenantId, attemptId, state.DestinationId, run.RunId, "failed", "credential_unavailable", cancellationToken);
                continue;
            }

            var expiresAt = time.GetUtcNow() + ScopedAccessGrant.MaximumLifetime;
            try
            {
                await s3.AbortAsync(connection, credential, new StorageObjectKey(state.Key), state.UploadId, expiresAt, cancellationToken);
                aborted++;
                if (await IsCommittedAsync(tenantId, state, cancellationToken))
                {
                    skipped++;
                    await grants.SaveAsync(tenantId, attemptId, state with { Status = S3UploadGrantStatus.Aborted }, cancellationToken);
                    await AuditAsync(tenantId, attemptId, state.DestinationId, run.RunId, "skipped", "committed", cancellationToken);
                    continue;
                }
                await s3.DeleteAsync(connection, credential, new StorageObjectKey(state.Key), expiresAt, cancellationToken);
                deleted++;
                await grants.SaveAsync(tenantId, attemptId, state with { Status = S3UploadGrantStatus.Aborted }, cancellationToken);
                await AuditAsync(tenantId, attemptId, state.DestinationId, run.RunId, "cleaned", null, cancellationToken);
            }
            catch (StorageException)
            {
                failed++;
                await AuditAsync(tenantId, attemptId, state.DestinationId, run.RunId, "failed", "storage_unavailable", cancellationToken);
            }
        }

        return new(aborted, deleted, skipped, refused, failed);
    }

    private static bool Owns(TenantId tenantId, Guid attemptId, Guid runId, Guid jobId, S3UploadGrantState state) =>
        state.OwnerId == attemptId && state.RunId == runId
        && ManagedBackupLayout.TryParseStorageKey(state.Key, out var layout) && layout is not null && !layout.IsPartial
        && layout.TenantId == tenantId.Value && layout.AttemptId == attemptId && layout.RunId == runId && layout.JobId == jobId;

    private async Task<bool> IsCommittedAsync(TenantId tenantId, S3UploadGrantState state, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.BackupReplicas.AsNoTracking().AnyAsync(replica =>
            replica.TenantId == tenantId && replica.Key == state.Key && replica.StorageConnectionId == state.DestinationId
            && replica.VerificationState == "Verified" && replica.Status != BackupReplicaStatus.Deleted,
            cancellationToken);
    }

    private async Task<(Guid RunId, Guid JobId)?> OwnershipAsync(TenantId tenantId, Guid attemptId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var attempt = await context.BackupRunAttempts.AsNoTracking()
            .Where(row => row.TenantId == tenantId && row.Id == attemptId)
            .Select(row => new { row.RunId }).SingleOrDefaultAsync(cancellationToken);
        if (attempt is null) return null;
        var jobId = await context.BackupRuns.AsNoTracking()
            .Where(run => run.TenantId == tenantId && run.Id == attempt.RunId)
            .Select(run => (Guid?)run.JobId).SingleOrDefaultAsync(cancellationToken);
        return jobId is null ? null : (attempt.RunId, jobId.Value);
    }

    private async Task AuditAsync(TenantId tenantId, Guid attemptId, Guid destinationId, Guid runId, string outcome,
        string? reason, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        context.RecordAudit(AuditEvent.Record(time.GetUtcNow(), UserId.System, AuditActorKind.System,
            AuditActions.AgentAbortCleanup, tenantId, "agent_abort_cleanup", attemptId.ToString("D"),
            new Dictionary<string, object?>
            {
                ["operation"] = AccessGrantOperation.AbortCleanup.ToString(),
                ["destinationConnectionId"] = destinationId.ToString("D"),
                ["runId"] = runId.ToString("D"),
                ["outcome"] = outcome,
                ["reason"] = reason
            }));
        await context.SaveChangesAsync(cancellationToken);
    }
}

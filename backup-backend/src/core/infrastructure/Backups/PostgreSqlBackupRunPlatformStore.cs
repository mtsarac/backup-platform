using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.Notifications;
using BackupPlatform.Application.Observability;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Storage;
using BackupPlatform.ManagedService.Quota;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ApplicationCompletion = BackupPlatform.Application.Backups.BackupCompletion;
using DomainCompletion = BackupPlatform.Domain.Backups.BackupCompletion;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlBackupRunPlatformStore(DbContextOptions<PlatformDbContext> options, TimeSpan reservationTimeToLive, BackupExecutionOptions? limits = null, Func<double>? jitter = null, NotificationOptions? notifications = null, ILogger<PostgreSqlBackupRunPlatformStore>? log = null, FeatureFlags? flags = null, PlatformMetrics? metrics = null) : IBackupRunPlatformStore
{
    private readonly BackupExecutionOptions _limits = limits ?? new BackupExecutionOptions();
    private readonly ILogger logger = log ?? NullLogger<PostgreSqlBackupRunPlatformStore>.Instance;

    private double Jitter() => jitter is null ? Random.Shared.NextDouble() : Math.Clamp(jitter(), 0, 0.999999);

    public async Task<IReadOnlyList<TransferCheckpoint>> GetCheckpointsAsync(TenantId tenantId, Guid attemptId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Set<TransferCheckpoint>().AsNoTracking().Where(x => x.TenantId == tenantId && x.AttemptId == attemptId).ToListAsync(cancellationToken);
    }
    public async Task<BackupJob?> GetJobAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.BackupJobs.AsNoTracking().SingleOrDefaultAsync(job => job.TenantId == tenantId && job.Id == jobId, cancellationToken);
    }
    public async Task<TenantId?> FindRunTenantAsync(Guid runId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.BackupRuns.AsNoTracking().Where(x => x.Id == runId).Select(x => x.TenantId).SingleOrDefaultAsync(cancellationToken);
    }
    public async Task<BackupClaim?> ClaimNextAsync(TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        return await BackupClaimProcess.RunAsync(context, transaction, _limits, tenantId, agentId, now, leaseDuration, Jitter, cancellationToken);
    }
    public async Task<BackupClaim?> GetAttemptAsync(TenantId tenantId, AgentId agentId, Guid attemptId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var run = await BackupRunQueries.Runs(context).AsNoTracking().SingleOrDefaultAsync(run => run.TenantId == tenantId && run.AgentId == agentId &&
            run.Attempts.Any(attempt => attempt.Id == attemptId && attempt.TenantId == tenantId && attempt.AgentId == agentId), cancellationToken);
        return run is null ? null : new BackupClaim(run, run.Attempts.Single(attempt => attempt.Id == attemptId))
        {
            MaxArtifactBytes = await TenantUsageEngine.ReadRunMaxArtifactBytesAsync(context, run, run.CurrentAttempt.LeasedAt ?? run.CreatedAt, cancellationToken),
            QuotaDecisionRequired = await TenantUsageEngine.IsSizeDecisionPendingAsync(context, run, run.CurrentAttempt.LeasedAt ?? run.CreatedAt, cancellationToken)
        };
    }
    public async Task<BackupQuotaReservationResult> AdjustQuotaReservationAsync(BackupLeaseCommand command, long sizeBytes, CancellationToken cancellationToken)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var conflict = new BackupQuotaReservationResult(BackupMutationResult.Conflict, false);
        if (sizeBytes < 0) return conflict;
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, command.TenantId, command.AgentId, cancellationToken))
            return new(BackupMutationResult.NotFound, false);
        var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == command.TenantId && run.AgentId == command.AgentId &&
            run.Attempts.Any(attempt => attempt.Id == command.AttemptId && attempt.TenantId == command.TenantId && attempt.AgentId == command.AgentId), cancellationToken);
        if (run is null) return new(BackupMutationResult.NotFound, false);
        if (run.CurrentAttempt.Id != command.AttemptId) return conflict;
        if (!await TenantUsageEngine.LockTenantAsync(context, command.TenantId, cancellationToken)) return conflict;
        if (!run.CurrentAttempt.HasLease(command.LeaseToken, command.Now + elapsed.Elapsed)) return conflict;

        var (granted, adjusted) = await PostgreSqlBackupAdmissionPolicy.AdjustQuotaReservationAsync(context, command.TenantId, run, command.AttemptId, sizeBytes, command.Now, cancellationToken);
        if (!adjusted) return new(BackupMutationResult.Accepted, granted);
        if (!run.CurrentAttempt.HasLease(command.LeaseToken, command.Now + elapsed.Elapsed)) return conflict;
        await transaction.CommitAsync(cancellationToken);
        return new(BackupMutationResult.Accepted, true);
    }

    public async Task<BackupQuotaReservationResult> DecideMeasuredSizeAsync(BackupLeaseCommand command, long sizeBytes, CancellationToken cancellationToken)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var conflict = new BackupQuotaReservationResult(BackupMutationResult.Conflict, false);
        if (sizeBytes <= 0) return conflict;
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, command.TenantId, command.AgentId, cancellationToken))
            return new(BackupMutationResult.NotFound, false);
        var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == command.TenantId && run.AgentId == command.AgentId &&
            run.Attempts.Any(attempt => attempt.Id == command.AttemptId && attempt.TenantId == command.TenantId && attempt.AgentId == command.AgentId), cancellationToken);
        if (run is null) return new(BackupMutationResult.NotFound, false);
        if (run.CurrentAttempt.Id != command.AttemptId || run.CurrentAttempt.LeaseToken != command.LeaseToken) return conflict;
        if (run.CurrentAttempt.Status == BackupStatus.Failed && run.CurrentAttempt.TerminalReason == BackupFailureCodes.QuotaExceeded)
            return new(BackupMutationResult.Accepted, false);
        if (!run.CurrentAttempt.HasLease(command.LeaseToken, command.Now + elapsed.Elapsed)) return conflict;
        if (!await TenantUsageEngine.LockTenantAsync(context, command.TenantId, cancellationToken)) return conflict;
        if (!run.CurrentAttempt.HasLease(command.LeaseToken, command.Now + elapsed.Elapsed)) return conflict;
        var outcome = await PostgreSqlBackupAdmissionPolicy.DecideMeasuredSizeAsync(context, command.TenantId, run, sizeBytes, command.Now, reservationTimeToLive, cancellationToken);
        if (outcome == MeasuredOutcome.Conflict || !run.CurrentAttempt.HasLease(command.LeaseToken, command.Now + elapsed.Elapsed)) return conflict;
        if (outcome == MeasuredOutcome.Denied)
        {
            run.Complete(command.LeaseToken, command.Now, new DomainCompletion(BackupStatus.Failed, BackupFailureCodes.QuotaExceeded, null), Jitter());
            BackupAudit.RecordCompletion(context, run, false, false, command.Now);
            await context.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(BackupMutationResult.Accepted, outcome != MeasuredOutcome.Denied);
    }

    public Task<BackupMutationResult> StartAttemptAsync(BackupLeaseCommand command, CancellationToken cancellationToken) =>
        MutateAsync(command, run => run.Start(command.LeaseToken, command.Now, command.SoftwareVersion!, command.ProtocolVersion!, command.Platform!), cancellationToken);
    public Task<BackupMutationResult> ReportProgressAsync(BackupLeaseCommand command, BackupProgress progress, CancellationToken cancellationToken) =>
        MutateAsync(command, run => run.Progress(command.LeaseToken, command.Now, progress.Stage, progress.Percent), cancellationToken,
            progress.Checkpoint is not { } checkpoint ? null : async (context, run) =>
            {
                if (!run.CurrentAttempt.HasLease(command.LeaseToken, command.Now)) throw new InvalidOperationException("Stale checkpoint.");
                if (!run.Configuration.Destinations.Any(d => d.StorageProvider == checkpoint.StorageProvider && d.StorageConnectionId == checkpoint.DestinationId))
                    throw new ArgumentException("Checkpoint destination is outside the snapshot.");
                var rows = context.Set<TransferCheckpoint>();
                var previous = await rows.SingleOrDefaultAsync(x => x.TenantId == command.TenantId && x.AttemptId == command.AttemptId &&
                    x.StorageProvider == checkpoint.StorageProvider && x.DestinationId == checkpoint.DestinationId, cancellationToken);
                if (previous is not null) rows.Remove(previous);
                if (previous is not null) await context.SaveChangesAsync(cancellationToken);
                rows.Add(new TransferCheckpoint(command.TenantId, command.AttemptId, checkpoint.StorageProvider, checkpoint.DestinationId,
                    checkpoint.VerifiedByteOffset, checkpoint.ProviderState, command.Now));
            });
    public Task<BackupMutationResult> RecordTransferAsync(BackupLeaseCommand command, BackupTransferIntent transfer, CancellationToken cancellationToken) =>
        MutateAsync(command, run =>
        {
            var destination = run.Configuration.Destinations.SingleOrDefault(d => d.StorageConnectionId == transfer.StorageConnectionId);
            if (destination is not { StorageProvider: StorageProviderTypes.Sftp or StorageProviderTypes.GoogleDrive or StorageProviderTypes.S3 or StorageProviderTypes.Smb, StorageExecutionLocation: BackupStorageExecutionLocation.Backend } ||
                !ManagedBackupLayout.TryParseStorageKey(transfer.Key, out var layout) || layout is null || layout.IsPartial ||
                layout.TenantId != command.TenantId.Value || layout.JobId != run.JobId || layout.RunId != run.Id || layout.AttemptId != command.AttemptId)
                throw new ArgumentException("The upload intent does not belong to this attempt.");
            var artifact = new BackupArtifact(Guid.NewGuid(), command.TenantId, command.AttemptId, transfer.SizeBytes, transfer.Checksum,
                transfer.Checksum, "sha256", command.Now, "{\"kind\":\"remote-upload-intent\"}", "{}");
            artifact.AddReplica(new BackupReplica(Guid.NewGuid(), command.TenantId, artifact.Id, destination.StorageProvider, transfer.StorageConnectionId.ToString("D"),
                transfer.Key, transfer.SizeBytes, transfer.Checksum, "sha256", "Unverified", "None", command.Now, null,
                BackupStorageExecutionLocation.Backend, storageConnectionId: transfer.StorageConnectionId));
            run.CurrentAttempt.RecordTransfer(command.LeaseToken, command.Now, artifact);
        }, cancellationToken);
    public async Task<BackupMutationResult> CompleteAttemptAsync(BackupLeaseCommand command, ApplicationCompletion completion, CancellationToken cancellationToken)
    {
        if (completion is { Outcome: "Failed", ReasonCode: BackupFailureCodes.QuotaExceeded or BackupFailureCodes.ResultRefused or BackupFailureCodes.ServerOutdated })
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            if (await context.BackupRunAttempts.AsNoTracking().AnyAsync(attempt => attempt.TenantId == command.TenantId && attempt.AgentId == command.AgentId
                && attempt.Id == command.AttemptId && attempt.LeaseToken == command.LeaseToken && attempt.Status == BackupStatus.Failed
                && attempt.TerminalReason == completion.ReasonCode, cancellationToken))
                return BackupMutationResult.Accepted;
        }
        return await CompleteAttemptCoreAsync(command, completion, cancellationToken);
    }
    private Task<BackupMutationResult> CompleteAttemptCoreAsync(BackupLeaseCommand command, ApplicationCompletion completion, CancellationToken cancellationToken)
    {
        if (completion.Outcome == "Paused")
        {
            if (!Enum.TryParse<TransferPauseReason>(completion.ReasonCode, out var reason) || !Enum.IsDefined(reason))
                return Task.FromResult(BackupMutationResult.Conflict);
            return MutateAsync(command, run => run.Pause(command.LeaseToken, command.Now, reason), cancellationToken);
        }
        CentralUploadEvidence? centralEvidence = null;
        string? chainFailureCode = null;
        var connections = new Dictionary<string, Guid>(StringComparer.Ordinal);
        IReadOnlyList<BackupArtifactResult> retained = [];
        return MutateAsync(command, run => run.Complete(command.LeaseToken, command.Now, MapCompletion(command, ApplyCentralEvidence(chainFailureCode is { } failedCode ? ChainFailed(completion, failedCode) : completion, centralEvidence), run, connections, retained), Jitter()), cancellationToken,
            async (context, run) =>
            {
                if (completion.Outcome == "Succeeded" && completion.Artifact?.ChainMetadata is { } chain && chain.BackupType != BackupTypes.Full && !chain.IsCopyOnly)
                {
                    var active = await ActiveChainAsync(context, run, chain.DatabaseName, cancellationToken);
                    chainFailureCode = active is null
                        ? await context.BackupChains.AsNoTracking().AnyAsync(item => item.TenantId == run.TenantId && item.JobId == run.JobId
                            && item.DatabaseName.ToLower() == chain.DatabaseName.ToLower() && item.AdmissionState == BackupChainAdmissionState.Broken, cancellationToken)
                            ? BackupFailureCodes.ChainBroken : BackupFailureCodes.ChainAnchorMissing
                        : chain.BackupType == BackupTypes.Differential && await AnchorHasNoRestorableCopyAsync(context, active, command.Now, cancellationToken)
                            ? BreakAnchorUnavailable(active, command.Now)
                            : chain.BackupType == BackupTypes.Differential && !await DifferentialAnchorMatchesAsync(context, active, chain, cancellationToken)
                                ? BackupFailureCodes.ChainAnchorMissing : null;
                }
                var centralProtocol = await context.AgentCapabilities.AsNoTracking().AnyAsync(capability =>
                    capability.TenantId == command.TenantId && capability.AgentId == command.AgentId
                    && capability.Identifier == BackupTaskProtocol.CentralUploadCapability
                    && capability.Support == BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, cancellationToken);
                var hasCentralSession = await context.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value" FROM central_upload_sessions
                    WHERE "TenantId" = {command.TenantId.Value} AND "AttemptId" = {command.AttemptId}
                    LIMIT 1
                    """).AnyAsync(cancellationToken);
                var sessions = await context.Database.SqlQuery<CentralUploadEvidence>($"""
                    SELECT "FinalKey", "SizeBytes", "Checksum", "UpdatedAt"
                    FROM central_upload_sessions
                    WHERE "TenantId" = {command.TenantId.Value} AND "AttemptId" = {command.AttemptId}
                      AND "State" = 'Published'
                    """).ToListAsync(cancellationToken);
                if ((centralProtocol || hasCentralSession || !(flags?.IsEnabled(Features.MountedCentral) ?? true))
                    && run.Configuration.Destinations.Any(destination => destination.StorageProvider == StorageProviderTypes.Central)
                    && (completion.Outcome == "Succeeded" || completion.Artifact?.Replicas.Any(replica =>
                        replica.StorageProvider == StorageProviderTypes.Central && replica.VerificationState == "Verified") == true))
                {
                    centralEvidence = sessions.SingleOrDefault() ?? throw new InvalidOperationException("Central upload has not been published.");
                    if (completion.Artifact is null || !completion.Artifact.Replicas.Any(replica => replica.StorageProvider == StorageProviderTypes.Central))
                        throw new InvalidOperationException("Central upload completion requires a central replica.");
                }
                var pending = run.CurrentAttempt.Artifacts.ToArray();
                retained = pending.Select(artifact => new BackupArtifactResult(artifact.SizeBytes, artifact.SourceChecksum, artifact.ArtifactChecksum,
                    artifact.ChecksumAlgorithm, artifact.CreatedAt, artifact.SourceMetadataJson, artifact.AppliedOptionsJson,
                    artifact.Replicas.Select(replica => new BackupReplicaResult(replica.StorageProvider, replica.StorageTarget, replica.Key, replica.SizeBytes,
                        replica.Checksum, replica.ChecksumAlgorithm, replica.VerificationState, replica.VerificationMethod, replica.CreatedAt, replica.VerifiedAt,
                        replica.StorageConnectionId)).ToArray(), artifact.Format, artifact.EncryptionKeyId, artifact.EncryptionKeyVersion, artifact.EncryptionWrappedDekBase64, artifact.EncryptionRecipientsJson, ToContractChain(artifact.ChainMetadata))).ToArray();
                if (!run.CurrentAttempt.IsTerminal && pending.Length > 0 && run.CurrentAttempt.HasLease(command.LeaseToken, command.Now))
                {
                    context.BackupReplicas.RemoveRange(pending.SelectMany(artifact => artifact.Replicas));
                    context.BackupArtifacts.RemoveRange(pending);
                    await context.SaveChangesAsync(cancellationToken);
                }
                foreach (var destination in run.Configuration.Destinations.Where(d => d.StorageConnectionId is null))
                {
                    connections[destination.StorageProvider] = await StorageTargetGate.ForPublishAsync(context, command.TenantId, destination.StorageProvider, command.Now, cancellationToken);
                }
            });
    }
    public async Task<BackupLeaseResult?> RenewLeaseAsync(BackupLeaseCommand command, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        BackupLeaseResult? result = null;
        var mutation = await MutateAsync(command, run =>
        {
            run.Renew(command.LeaseToken, command.Now, leaseDuration);
            result = new BackupLeaseResult(run.CurrentAttempt.LeaseExpiresAt!.Value, run.CancellationRequestedAt.HasValue, run.CurrentAttempt.PauseRequested);
        }, cancellationToken);
        return mutation == BackupMutationResult.Accepted ? result : null;
    }
    public Task ReconcileCapacityAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        BackupCapacityLedger.ReconcileAsync(options, now, cancellationToken);
    public async Task<int> ExpireStaleAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scan = PlatformOperationsDbContext.Create(options);
        var stale = await scan.BackupRunAttempts.AsNoTracking().Where(attempt =>
            (attempt.Status == BackupStatus.Leased || attempt.Status == BackupStatus.Running) && attempt.LeaseExpiresAt <= now)
            .Select(attempt => new { attempt.TenantId, attempt.AgentId, attempt.Id }).ToListAsync(cancellationToken);
        var expired = 0;
        foreach (var attempt in stale)
        {
            var changed = false;
            var retained = await scan.Set<TransferCheckpoint>().AnyAsync(x => x.TenantId == attempt.TenantId && x.AttemptId == attempt.Id, cancellationToken);
            var result = await MutateAsync(new BackupLeaseCommand(attempt.TenantId, attempt.AgentId, attempt.Id, Guid.Empty, now),
                run => changed = run.Expire(now, Jitter(), retained), cancellationToken,
                async (context, run) =>
                {
                    var activeUpload = await context.Database.SqlQuery<int>($"""
                        SELECT 1 AS "Value" FROM central_upload_sessions
                        WHERE "TenantId" = {attempt.TenantId.Value} AND "AttemptId" = {attempt.Id}
                          AND "State" IN ('Open', 'Publishing') AND "LeaseUntil" > {now}
                        LIMIT 1
                        """).AnyAsync(cancellationToken);
                    if (activeUpload) throw new InvalidOperationException("An active central upload holds the attempt.");
                    if (!run.CancellationRequestedAt.HasValue || run.CurrentAttempt.Status is not (BackupStatus.Leased or BackupStatus.Running) || run.CurrentAttempt.LeaseExpiresAt > now) return;
                    context.Set<TransferCheckpoint>().RemoveRange(await context.Set<TransferCheckpoint>()
                        .Where(x => x.TenantId == attempt.TenantId && x.AttemptId == attempt.Id).ToListAsync(cancellationToken));
                });
            if (result == BackupMutationResult.Accepted && changed) expired++;
        }
        return expired;
    }

    public async Task<IReadOnlyList<BackupRetryStarted>> StartDueRetriesAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        await using var scan = PlatformOperationsDbContext.Create(options);
        var due = await scan.BackupRuns.AsNoTracking().Where(run => run.Status == BackupStatus.RetryPending && run.NextAttemptAt <= now
            && scan.BackupJobs.Any(job => job.TenantId == run.TenantId && job.Id == run.JobId && job.Enabled && job.ArchivedAt == null))
            .OrderBy(run => run.NextAttemptAt).ThenBy(run => run.Id).Take(Math.Clamp(limit, 1, 500))
            .Select(run => new { run.TenantId, run.AgentId, run.Id }).ToListAsync(cancellationToken);
        var started = new List<BackupRetryStarted>();
        foreach (var candidate in due)
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            if (!await BackupRunQueries.LockAgentAsync(context, candidate.TenantId, candidate.AgentId, cancellationToken)) continue;
            var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == candidate.TenantId && run.Id == candidate.Id && run.AgentId == candidate.AgentId, cancellationToken);
            if (run is null || !await BackupRunQueries.LockEnabledJobAsync(context, run.TenantId, run.JobId, cancellationToken) || !run.StartScheduledRetry(Guid.NewGuid(), now)) continue;
            context.RecordAudit(AuditEvent.Record(
                now, UserId.System, AuditActorKind.System, AuditActions.BackupRunRetryRequested, run.TenantId,
                "backup_run", run.Id.ToString("D"),
                new Dictionary<string, object?> { ["jobId"] = run.JobId.ToString("D"), ["runId"] = run.Id.ToString("D"), ["attemptId"] = run.CurrentAttempt.Id.ToString("D"), ["retry"] = "Automatic", ["result"] = "started" }));
            try { await context.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { continue; }
            await transaction.CommitAsync(cancellationToken);
            started.Add(new BackupRetryStarted(run.Id, run.AgentId));
        }
        return started;
    }
    public async Task<IReadOnlyList<BackupRetryStarted>> ResumeDueNetworkPausesAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        await using var scan = PlatformOperationsDbContext.Create(options);
        var paused = await (from attempt in scan.BackupRunAttempts.AsNoTracking()
                            join run in scan.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                            where run.Status == BackupStatus.Paused && run.CancellationRequestedAt == null && run.CurrentAttemptNumber == attempt.Number
                               && attempt.Status == BackupStatus.Paused && attempt.PauseReason == TransferPauseReason.PausedByNetworkError
                            orderby attempt.ProgressAt, run.Id
                            select new { run.TenantId, run.AgentId, run.Id }).Take(Math.Clamp(limit, 1, 500)).ToListAsync(cancellationToken);
        var resumed = new List<BackupRetryStarted>();
        foreach (var candidate in paused)
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            if (!await BackupRunQueries.LockAgentAsync(context, candidate.TenantId, candidate.AgentId, cancellationToken)) continue;
            var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == candidate.TenantId && run.Id == candidate.Id && run.AgentId == candidate.AgentId, cancellationToken);
            if (run is null || !run.ResumeAfterNetworkPause(now)) continue;
            context.RecordAudit(AuditEvent.Record(
                now, UserId.System, AuditActorKind.System, AuditActions.BackupRunResumed, run.TenantId,
                "backup_run", run.Id.ToString("D"),
                new Dictionary<string, object?> { ["jobId"] = run.JobId.ToString("D"), ["runId"] = run.Id.ToString("D"), ["attemptId"] = run.CurrentAttempt.Id.ToString("D"), ["result"] = "resumed", ["resume"] = "Automatic" }));
            try { await context.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { continue; }
            await transaction.CommitAsync(cancellationToken);
            resumed.Add(new BackupRetryStarted(run.Id, run.AgentId));
        }
        return resumed;
    }
    private async Task<BackupMutationResult> MutateAsync(BackupLeaseCommand command, Action<BackupRun> mutate, CancellationToken cancellationToken, Func<PlatformDbContext, BackupRun, Task>? prepare = null)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, command.TenantId, command.AgentId, cancellationToken)) return BackupMutationResult.NotFound;
        var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == command.TenantId && run.AgentId == command.AgentId &&
            run.Attempts.Any(attempt => attempt.Id == command.AttemptId && attempt.TenantId == command.TenantId && attempt.AgentId == command.AgentId), cancellationToken);
        if (run is null) return BackupMutationResult.NotFound;
        if (run.CurrentAttempt.Id != command.AttemptId) return BackupMutationResult.Conflict;
        var wasTerminal = run.IsTerminal;
        var attemptWasTerminal = run.CurrentAttempt.IsTerminal;
        try
        {
            if (prepare is not null) await prepare(context, run);
            mutate(run);
        }
        catch (InvalidOperationException) { return BackupMutationResult.Conflict; }
        catch (ArgumentException) { return BackupMutationResult.Conflict; }
        await PublishChainAsync(context, run, wasTerminal, command.Now, cancellationToken);
        if (!run.IsTerminal && run.Status is BackupStatus.RetryPending or BackupStatus.Paused)
        {
            var job = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == run.TenantId && job.Id == run.JobId).Select(job => new { job.Enabled, job.ArchivedAt }).SingleOrDefaultAsync(cancellationToken);
            if (job?.ArchivedAt != null) BackupAudit.CancelRunOfInactiveJob(context, run, null, command.Now);
            else if (job?.Enabled == false && run.Status == BackupStatus.RetryPending) BackupAudit.CancelRunOfInactiveJob(context, run, null, command.Now, "job_disabled");
        }
        BackupAudit.RecordCompletion(context, run, wasTerminal, attemptWasTerminal, command.Now);
        if (!wasTerminal && run.Status == BackupStatus.Succeeded && (flags?.IsEnabled(Features.SizeAnomaly) ?? true)) await EvaluateSizeAnomalyAsync(context, transaction, run, command.Now, cancellationToken);
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return BackupMutationResult.Conflict; }
        await transaction.CommitAsync(cancellationToken);
        if (!wasTerminal && run.IsTerminal) metrics?.RecordBackupRun(run.Status);
        return BackupMutationResult.Accepted;
    }
    private async Task EvaluateSizeAnomalyAsync(PlatformDbContext context, IDbContextTransaction transaction, BackupRun run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        const string savepoint = "size_anomaly";
        await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        var tracked = context.ChangeTracker.Entries().Select(entry => entry.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        try
        {
            var baseline = await context.BackupRuns.AsNoTracking()
                .Where(previous => previous.TenantId == run.TenantId && previous.JobId == run.JobId && previous.BackupType == run.BackupType && previous.Status == BackupStatus.Succeeded && previous.Id != run.Id)
                .OrderByDescending(previous => previous.CompletedAt ?? previous.CreatedAt).ThenByDescending(previous => previous.Id).Take(10)
                .Select(previous => previous.Attempts.Where(attempt => attempt.Status == BackupStatus.Succeeded)
                    .SelectMany(attempt => attempt.Artifacts).Sum(artifact => artifact.SizeBytes)).ToListAsync(cancellationToken);
            run.RecordSizeAnomaly(BackupSizeAnomalyDetector.Evaluate(run.CurrentAttempt.Artifacts.Sum(artifact => artifact.SizeBytes), baseline));
            if (run.IsSizeAnomaly)
            {
                var jobName = await context.BackupJobs.Where(job => job.TenantId == run.TenantId && job.Id == run.JobId).Select(job => job.Name).SingleAsync(cancellationToken);
                await PostgreSqlNotificationStore.RecordOccurrenceAsync(context, run.TenantId,
                    PostgreSqlNotificationObservationSource.SizeAnomaly(run, jobName), notifications ?? new NotificationOptions(), now, cancellationToken);
                context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.BackupRunSizeAnomaly, run.TenantId,
                    "backup_run", run.Id.ToString("D"), new Dictionary<string, object?>
                    {
                        ["jobId"] = run.JobId, ["status"] = run.SizeAnomalyStatus,
                        ["deviationRatio"] = run.SizeAnomalyDeviationRatio, ["baselineBytes"] = run.SizeAnomalyBaselineBytes
                    }));
            }
            await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await transaction.RollbackToSavepointAsync(savepoint, cancellationToken);
            foreach (var entry in context.ChangeTracker.Entries().Where(entry => !tracked.Contains(entry.Entity)).ToList()) entry.State = EntityState.Detached;
            var runEntry = context.Entry(run);
            runEntry.Property(nameof(BackupRun.SizeAnomalyStatus)).CurrentValue = null;
            runEntry.Property(nameof(BackupRun.SizeAnomalyDeviationRatio)).CurrentValue = null;
            runEntry.Property(nameof(BackupRun.SizeAnomalyBaselineBytes)).CurrentValue = null;
            logger.LogError(exception, "Size anomaly evaluation failed for backup run {RunId}; the run completes without an anomaly verdict.", run.Id);
        }
    }
    private static ApplicationCompletion ChainFailed(ApplicationCompletion completion, string code) =>
        completion with { Outcome = "Failed", ReasonCode = code, Artifact = null, Destinations = null };

    private static async Task PublishChainAsync(PlatformDbContext context, BackupRun run, bool wasTerminal, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (wasTerminal || run.Status != BackupStatus.Succeeded) return;
        if (run.Configuration.Files is not null || run.Configuration.Engine != DatabaseEngines.MsSql) return;
        var artifact = context.ChangeTracker.Entries<BackupArtifact>().Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity).SingleOrDefault();
        if (artifact?.ChainMetadata is not { } metadata || metadata.IsCopyOnly) return;
        if (metadata.BackupType == BackupTypes.TransactionLog)
        {
            var active = await ActiveChainAsync(context, run, metadata.DatabaseName, cancellationToken);
            if (active is null) return;
            var members = await context.BackupArtifacts.AsNoTracking()
                .Where(item => item.TenantId == run.TenantId && item.ChainId == active.Id)
                .ToListAsync(cancellationToken);
            var latest = members.Where(item => item.LastLsn is not null)
                .OrderByDescending(item => item.LastLsn).ThenByDescending(item => item.BackupFinishedAt).FirstOrDefault();
            var fork = latest?.RecoveryForkId ?? metadata.RecoveryForkId;
            if (fork is null) return;
            var coveredThrough = members.Select(item => item.LastLsn ?? 0).DefaultIfEmpty(0).Max();
            var admission = active.AdmitLog(metadata, new BackupChainPosition(active.DatabaseFamilyId, fork.Value, coveredThrough));
            if (admission.Outcome is BackupChainAdmissionOutcome.Accepted or BackupChainAdmissionOutcome.Replay)
            {
                artifact.AttachToChain(active.Id);
            }

            return;
        }
        if (metadata.BackupType == BackupTypes.Differential)
        {
            var active = await ActiveChainAsync(context, run, metadata.DatabaseName, cancellationToken);
            if (active is null) return;
            var anchor = await context.BackupArtifacts.AsNoTracking()
                .SingleOrDefaultAsync(item => item.TenantId == run.TenantId && item.Id == active.AnchorArtifactId, cancellationToken);
            if (anchor is null || StoredChainMetadata(anchor) is not { } anchorMetadata) return;
            var admission = active.AdmitDifferential(metadata, anchorMetadata);
            if (admission.Outcome is BackupChainAdmissionOutcome.Accepted or BackupChainAdmissionOutcome.Replay)
            {
                artifact.AttachToChain(active.Id);
            }

            return;
        }

        if (metadata.BackupType != BackupTypes.Full) return;
        if (metadata.DatabaseFamilyId is not { } family) throw new InvalidOperationException("A chain anchor needs a database family identifier.");
        var chains = await context.BackupChains.Where(chain => chain.TenantId == run.TenantId && chain.AgentId == run.AgentId
            && chain.DatabaseName.ToLower() == metadata.DatabaseName.ToLower() && chain.AdmissionState == BackupChainAdmissionState.Active)
            .OrderByDescending(chain => chain.CreatedAt).ThenByDescending(chain => chain.Id).ToListAsync(cancellationToken);
        var otherJobIds = chains.Where(chain => chain.JobId != run.JobId).Select(chain => chain.JobId).Distinct().ToArray();
        var chainEnabledJobIds = otherJobIds.Length == 0 ? [] : (await context.BackupJobs.AsNoTracking()
            .Where(job => job.TenantId == run.TenantId && otherJobIds.Contains(job.Id)).ToListAsync(cancellationToken))
            .Where(job => job.IsChainEnabled).Select(job => job.Id).ToHashSet();
        foreach (var chain in chains)
        {
            if (chain.JobId == run.JobId) chain.Close(now);
            else if (chain.DatabaseFamilyId == family && chainEnabledJobIds.Contains(chain.JobId)) chain.Break(BackupChainBreakReason.ExternalFull, now);
        }
        var created = new BackupChain(Guid.NewGuid(), run.TenantId, run.JobId, run.AgentId, metadata.DatabaseName, family, artifact.Id, metadata.BackupFinishedAt);
        context.BackupChains.Add(created);
        artifact.AttachToChain(created.Id);
    }

    private static Task<BackupChain?> ActiveChainAsync(PlatformDbContext context, BackupRun run, string databaseName, CancellationToken cancellationToken) =>
        context.BackupChains
            .Where(chain => chain.TenantId == run.TenantId && chain.JobId == run.JobId
                && chain.DatabaseName.ToLower() == databaseName.ToLower() && chain.AdmissionState == BackupChainAdmissionState.Active)
            .OrderByDescending(chain => chain.CreatedAt).ThenByDescending(chain => chain.Id)
            .FirstOrDefaultAsync(cancellationToken);

    private static async Task<bool> DifferentialAnchorMatchesAsync(PlatformDbContext context, BackupChain chain,
        BackupPlatform.Contracts.Backups.BackupChainMetadata differential, CancellationToken cancellationToken)
    {
        if (differential.DatabaseFamilyId != chain.DatabaseFamilyId || differential.DifferentialBaseLsn is null) return false;
        var anchor = await context.BackupArtifacts.AsNoTracking()
            .Where(item => item.TenantId == chain.TenantId && item.Id == chain.AnchorArtifactId
                && item.BackupType == BackupTypes.Full && item.IsCopyOnly != true && item.FirstLsn == differential.DifferentialBaseLsn)
            .Select(item => item.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (anchor == Guid.Empty) return false;
        return await context.BackupReplicas.AsNoTracking().AnyAsync(replica => replica.TenantId == chain.TenantId && replica.ArtifactId == anchor
            && replica.VerificationState == "Verified" && replica.Status == BackupReplicaStatus.Available, cancellationToken);
    }
    private static async Task<bool> AnchorHasNoRestorableCopyAsync(PlatformDbContext context, BackupChain chain, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var replicas = await context.BackupReplicas.AsNoTracking()
            .Where(item => item.TenantId == chain.TenantId && item.ArtifactId == chain.AnchorArtifactId)
            .ToListAsync(cancellationToken);
        return replicas.All(item => !item.IsRestorable(now));
    }

    private static string BreakAnchorUnavailable(BackupChain chain, DateTimeOffset at)
    {
        chain.ObserveRequiredMemberUnavailable(at);
        return BackupFailureCodes.ChainAnchorMissing;
    }

    private static BackupPlatform.Domain.Backups.BackupChainMetadata? StoredChainMetadata(BackupArtifact artifact) =>
        artifact.FirstLsn is { } first && artifact.LastLsn is { } last && artifact.BackupFinishedAt is { } finished
            && artifact.DatabaseFamilyId is { } family && artifact.RecoveryForkId is { } fork
            && artifact.RecoveryModel is { } recovery && artifact.SourceDatabaseName is { } databaseName
            ? new BackupPlatform.Domain.Backups.BackupChainMetadata(artifact.BackupType, first, last, artifact.AnchorBaseLsn,
                artifact.DifferentialBaseLsn, family, fork, artifact.ForkPointLsn, finished, artifact.LastValidRestoreTime, recovery,
                artifact.HasBulkLoggedData ?? false, artifact.IsCopyOnly ?? false, databaseName, artifact.SourceUtcOffsetMinutes)
            : null;

    private static BackupPlatform.Domain.Backups.BackupChainMetadata? ToDomainChain(BackupPlatform.Contracts.Backups.BackupChainMetadata? chain) =>
        chain is null ? null : new BackupPlatform.Domain.Backups.BackupChainMetadata(chain.BackupType, chain.FirstLsn, chain.LastLsn, chain.AnchorBaseLsn, chain.DifferentialBaseLsn,
            chain.DatabaseFamilyId, chain.RecoveryForkId, chain.ForkPointLsn, chain.BackupFinishedAt, chain.LastValidRestoreTime, chain.RecoveryModel,
            chain.HasBulkLoggedData, chain.IsCopyOnly, chain.DatabaseName, chain.SourceUtcOffsetMinutes);

    private static BackupPlatform.Contracts.Backups.BackupChainMetadata? ToContractChain(BackupPlatform.Domain.Backups.BackupChainMetadata? chain) =>
        chain is null ? null : new BackupPlatform.Contracts.Backups.BackupChainMetadata
        {
            BackupType = chain.BackupType,
            FirstLsn = chain.FirstLsn,
            LastLsn = chain.LastLsn,
            AnchorBaseLsn = chain.AnchorBaseLsn,
            DifferentialBaseLsn = chain.DifferentialBaseLsn,
            DatabaseFamilyId = chain.DatabaseFamilyId,
            RecoveryForkId = chain.RecoveryForkId,
            ForkPointLsn = chain.ForkPointLsn,
            BackupFinishedAt = chain.BackupFinishedAt,
            LastValidRestoreTime = chain.LastValidRestoreTime,
            RecoveryModel = chain.RecoveryModel,
            HasBulkLoggedData = chain.HasBulkLoggedData,
            IsCopyOnly = chain.IsCopyOnly,
            DatabaseName = chain.DatabaseName,
            SourceUtcOffsetMinutes = chain.SourceUtcOffsetMinutes
        };
    private sealed class CentralUploadEvidence
    {
        public required string FinalKey { get; init; }
        public required long SizeBytes { get; init; }
        public required string Checksum { get; init; }
        public required DateTimeOffset UpdatedAt { get; init; }
    }

    private static ApplicationCompletion ApplyCentralEvidence(ApplicationCompletion completion, CentralUploadEvidence? evidence)
    {
        if (evidence is null || completion.Artifact is not { } artifact) return completion;
        var replicas = artifact.Replicas.Select(replica => replica.StorageProvider != StorageProviderTypes.Central ? replica : replica with
        {
            Key = evidence.FinalKey, SizeBytes = evidence.SizeBytes, Checksum = evidence.Checksum, ChecksumAlgorithm = "sha256",
            VerificationState = "Verified", VerificationMethod = "ReadBack", CreatedAt = evidence.UpdatedAt, VerifiedAt = evidence.UpdatedAt
        }).ToArray();
        var destinations = completion.Destinations?.Select(destination => destination.StorageProvider != StorageProviderTypes.Central ? destination : destination with
        {
            Key = evidence.FinalKey, State = "Verified", Upload = "Succeeded", Verification = "Verified", FailureCode = null, ObjectMayRemain = false
        }).ToArray();
        return completion with
        {
            Artifact = artifact with { SizeBytes = evidence.SizeBytes, ArtifactChecksum = evidence.Checksum, ChecksumAlgorithm = "sha256", Replicas = replicas },
            Destinations = destinations
        };
    }

    private static DomainCompletion MapCompletion(BackupLeaseCommand command, ApplicationCompletion result, BackupRun run,
        IReadOnlyDictionary<string, Guid> connections, IReadOnlyList<BackupArtifactResult> retained)
    {
        var status = result.Outcome switch
        {
            "Succeeded" => BackupStatus.Succeeded,
            "Failed" => BackupStatus.Failed,
            "Cancelled" => BackupStatus.Cancelled,
            _ => throw new ArgumentException("Invalid terminal outcome.")
        };
        var snapshot = run.Configuration.Destinations;
        (BackupDestination Destination, Guid Connection) Resolve(string provider, Guid? named)
        {
            var candidates = snapshot.Where(d => d.StorageProvider == provider && (named is null || d.StorageConnectionId == named)).ToArray();
            if (candidates.Length != 1) throw new ArgumentException("The destination is not part of the run snapshot.");
            var connection = candidates[0].StorageConnectionId ?? connections.GetValueOrDefault(provider);
            return connection == Guid.Empty ? throw new ArgumentException("The destination has no storage connection.") : (candidates[0], connection);
        }
        BackupReplica NewReplica(BackupDestination destination, Guid connection, Guid artifactId, string target, string key, long size, string checksum, string algorithm, string state, string method, DateTimeOffset createdAt, DateTimeOffset? verifiedAt) =>
            new(Guid.NewGuid(), command.TenantId, artifactId, destination.StorageProvider, target, key, size, checksum, algorithm, state, method,
                createdAt, verifiedAt, destination.StorageExecutionLocation, destination.StorageExecutionLocation == BackupStorageExecutionLocation.Agent ? run.AgentId.Value : null, connection);
        BackupArtifact? artifact = null;
        var replicaIds = new Dictionary<(string Provider, Guid Connection), Guid>();
        if (result.Artifact is { } input)
        {
            artifact = new BackupArtifact(Guid.NewGuid(), command.TenantId, command.AttemptId, input.SizeBytes,
                input.SourceChecksum, input.ArtifactChecksum, input.ChecksumAlgorithm, input.CreatedAt, input.SourceMetadataJson, input.AppliedOptionsJson,
                input.Format, input.EncryptionKeyId, input.EncryptionKeyVersion, input.EncryptionWrappedDekBase64, input.EncryptionRecipientsJson, backupType: run.BackupType, chainMetadata: ToDomainChain(input.ChainMetadata));
            foreach (var replica in input.Replicas)
            {
                var (destination, connection) = Resolve(replica.StorageProvider, replica.StorageConnectionId);
                var copy = NewReplica(destination, connection, artifact.Id, replica.StorageTarget, replica.Key, replica.SizeBytes, replica.Checksum, replica.ChecksumAlgorithm,
                    replica.VerificationState, replica.VerificationMethod, replica.CreatedAt, replica.VerifiedAt);
                artifact.AddReplica(copy);
                replicaIds[(destination.StorageProvider, connection)] = copy.Id;
            }
        }
        foreach (var pending in retained)
        {
            artifact ??= new BackupArtifact(Guid.NewGuid(), command.TenantId, command.AttemptId, pending.SizeBytes, pending.SourceChecksum,
                pending.ArtifactChecksum, pending.ChecksumAlgorithm, pending.CreatedAt, pending.SourceMetadataJson, pending.AppliedOptionsJson,
                pending.Format, pending.EncryptionKeyId, pending.EncryptionKeyVersion, pending.EncryptionWrappedDekBase64, pending.EncryptionRecipientsJson, backupType: run.BackupType, chainMetadata: ToDomainChain(pending.ChainMetadata));
            foreach (var replica in pending.Replicas)
            {
                if (artifact.Replicas.Any(r => r.StorageConnectionId == replica.StorageConnectionId) ||
                    result.Destinations?.Any(d => d.StorageConnectionId == replica.StorageConnectionId && d.ObjectMayRemain) == true) continue;
                var (destination, connection) = Resolve(replica.StorageProvider, replica.StorageConnectionId);
                artifact.AddReplica(NewReplica(destination, connection, artifact.Id, replica.StorageTarget, replica.Key, replica.SizeBytes,
                    replica.Checksum, replica.ChecksumAlgorithm, "Failed", "None", replica.CreatedAt, null));
            }
        }
        var outcomes = new List<BackupDestinationOutcome>();
        foreach (var report in result.Destinations ?? [])
        {
            var (destination, connection) = Resolve(report.StorageProvider, report.StorageConnectionId);
            Guid? replicaId = report.State == BackupDestinationStates.Verified
                ? replicaIds.TryGetValue((destination.StorageProvider, connection), out var id) ? id : throw new ArgumentException("A verified destination has no replica.")
                : null;
            if (report.ObjectMayRemain)
            {
                if (artifact is null || !ManagedBackupLayout.TryParseStorageKey(report.Key, out var layout) || layout is null ||
                    layout.TenantId != command.TenantId.Value || layout.JobId != run.JobId || layout.RunId != run.Id || layout.AttemptId != command.AttemptId)
                    throw new ArgumentException("An orphan requires artifact metadata and an object key owned by this attempt.");
                var target = StorageProviderTypes.External(destination.StorageProvider) ? connection.ToString("D") : destination.StorageProvider;
                var orphan = NewReplica(destination, connection, artifact.Id, target, report.Key!, artifact.SizeBytes, artifact.ArtifactChecksum, artifact.ChecksumAlgorithm,
                    "Failed", "None", report.CompletedAt, null);
                artifact.AddReplica(orphan);
            }
            outcomes.Add(new BackupDestinationOutcome(Guid.NewGuid(), command.TenantId, run.Id, command.AttemptId, destination.StorageProvider, connection, destination.IsPrimary,
                destination.StorageExecutionLocation, report.State, report.Upload, report.Verification, report.FailureCode, report.Key, report.ObjectMayRemain, report.StartedAt, report.CompletedAt, replicaId));
        }
        return new DomainCompletion(status, result.ReasonCode, artifact, outcomes, result.StagingNeededBytes, result.StagingAvailableBytes);
    }
}

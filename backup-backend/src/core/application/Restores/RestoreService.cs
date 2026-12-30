using System.Text;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.Application.Restores;

public enum RestoreStartOutcome
{
    Started,
    Replayed,
    ArtifactNotFound,
    JobNotFound,
    AgentNotFound,
    AgentNotActive,
    AgentCannotRestore,
    SourceRejected,
    IdempotencyConflict,
    PrecheckRejected,
}

public sealed record RestoreStartResult(RestoreStartOutcome Outcome, RestoreView? Restore = null, string? Code = null, string? Detail = null,
    RestorePlanPrecheckView? Precheck = null);

public sealed class RestoreService(IRestoreStore store, IRestorePlatformStore platformStore, RestoreExecutionOptions options, TimeProvider time)
{
    public const string StagingReference = "default";

    public Task<RestoreStartResult> StartAsync(TenantId tenantId, Guid artifactId, string idempotencyKey, Guid? requestedByUserId, StartRestoreRequest request, CancellationToken cancellationToken) =>
        CreateAsync(tenantId, artifactId, idempotencyKey, requestedByUserId, request, RestorePurpose.Execution, cancellationToken);

    public async Task<RestoreStartResult> StartChainAsync(TenantId tenantId, Guid jobId, string idempotencyKey, Guid? requestedByUserId, StartChainRestoreRequest request,
        CancellationToken cancellationToken)
    {
        if (!BackupInputValidation.IsValidKey(idempotencyKey)) throw new ArgumentException("A bounded Idempotency-Key is required.");
        var validated = RestoreInputValidation.ValidateChain(jobId, request);
        var command = new RestoreChainCommand(tenantId, jobId, validated.PrecheckId, new AgentId(validated.AgentId), validated.Target, validated.DatabaseName,
            validated.Mode, validated.OverwriteConfirmed, validated.Options, idempotencyKey, validated.Fingerprint, requestedByUserId, time.GetUtcNow());
        var result = await store.CreateChainAsync(command, cancellationToken);
        return result.Outcome switch
        {
            RestoreChainCreateOutcome.Created => new RestoreStartResult(RestoreStartOutcome.Started, ToView(result.Operation!, includeResult: false, options.RollbackRetention, time.GetUtcNow())),
            RestoreChainCreateOutcome.Replayed => new RestoreStartResult(RestoreStartOutcome.Replayed, ToView(result.Operation!, includeResult: false, options.RollbackRetention, time.GetUtcNow())),
            RestoreChainCreateOutcome.JobNotFound => new RestoreStartResult(RestoreStartOutcome.JobNotFound),
            RestoreChainCreateOutcome.AgentNotFound => new RestoreStartResult(RestoreStartOutcome.AgentNotFound),
            RestoreChainCreateOutcome.AgentNotActive => new RestoreStartResult(RestoreStartOutcome.AgentNotActive, Code: "agent_cannot_restore", Detail: "agent_not_active"),
            RestoreChainCreateOutcome.AgentCannotRestore => new RestoreStartResult(RestoreStartOutcome.AgentCannotRestore, Code: "agent_cannot_restore", Detail: "capability_not_supported"),
            RestoreChainCreateOutcome.IdempotencyConflict => new RestoreStartResult(RestoreStartOutcome.IdempotencyConflict, Code: "idempotency_conflict"),
            RestoreChainCreateOutcome.PlanChanged => new RestoreStartResult(RestoreStartOutcome.PrecheckRejected, Code: "plan_changed", Precheck: result.FreshPrecheck),
            RestoreChainCreateOutcome.PrecheckRejected => new RestoreStartResult(RestoreStartOutcome.PrecheckRejected, Code: "precheck_rejected", Precheck: result.FreshPrecheck),
            _ => new RestoreStartResult(RestoreStartOutcome.SourceRejected, Code: RejectionCode(result.Rejection!.Value))
        };
    }

    public Task<RestoreStartResult> PrecheckAsync(TenantId tenantId, Guid artifactId, string idempotencyKey, Guid? requestedByUserId, StartRestorePrecheckRequest request, CancellationToken cancellationToken) =>
        CreateAsync(tenantId, artifactId, idempotencyKey, requestedByUserId,
            new StartRestoreRequest(request.AgentId, request.Target, request.DatabaseName, request.ReplicaId, request.Mode, Options: request.Options), RestorePurpose.Precheck, cancellationToken);

    public Task<RestoreStartResult> VerifyAsync(TenantId tenantId, Guid artifactId, string idempotencyKey, Guid? requestedByUserId, StartRestoreVerificationRequest request, CancellationToken cancellationToken) =>
        CreateAsync(tenantId, artifactId, idempotencyKey, requestedByUserId,
            new StartRestoreRequest(request.AgentId, request.Target, string.Empty, request.ReplicaId, Options: request.Options), RestorePurpose.Verification, cancellationToken);

    public Task<RestoreStartResult> DiscoverAsync(TenantId tenantId, Guid artifactId, string idempotencyKey, Guid? requestedByUserId, StartRestoreDiscoveryRequest request, CancellationToken cancellationToken) =>
        CreateAsync(tenantId, artifactId, idempotencyKey, requestedByUserId,
            new StartRestoreRequest(request.AgentId, request.Target, string.Empty, request.ReplicaId), RestorePurpose.Discovery, cancellationToken);

    private async Task<RestoreStartResult> CreateAsync(TenantId tenantId, Guid artifactId, string idempotencyKey, Guid? requestedByUserId, StartRestoreRequest request,
        RestorePurpose purpose, CancellationToken cancellationToken)
    {
        if (!BackupInputValidation.IsValidKey(idempotencyKey)) throw new ArgumentException("A bounded Idempotency-Key is required.");
        if (artifactId == Guid.Empty) throw new InvalidRestoreRequestException("artifactId");
        var validated = RestoreInputValidation.Validate(artifactId, request, purpose);
        var databaseName = purpose == RestorePurpose.Verification ? PlatformDatabaseNames.NewVerificationName() : validated.DatabaseName;
        var command = new RestoreCommand(tenantId, artifactId, request.ReplicaId, new AgentId(request.AgentId), validated.Target, databaseName, validated.Mode,
            validated.OverwriteConfirmed, validated.Options, idempotencyKey, validated.Fingerprint, requestedByUserId, time.GetUtcNow(), purpose, request.PrecheckId);
        var result = await store.CreateAsync(command, cancellationToken);
        return result.Outcome switch
        {
            RestoreCreateOutcome.Created => new RestoreStartResult(RestoreStartOutcome.Started, ToView(result.Operation!, includeResult: false, options.RollbackRetention, time.GetUtcNow())),
            RestoreCreateOutcome.Replayed => new RestoreStartResult(RestoreStartOutcome.Replayed, ToView(result.Operation!, includeResult: false, options.RollbackRetention, time.GetUtcNow())),
            RestoreCreateOutcome.ArtifactNotFound => new RestoreStartResult(RestoreStartOutcome.ArtifactNotFound),
            RestoreCreateOutcome.AgentNotFound => new RestoreStartResult(RestoreStartOutcome.AgentNotFound),
            RestoreCreateOutcome.AgentNotActive => new RestoreStartResult(RestoreStartOutcome.AgentNotActive, Code: "agent_cannot_restore", Detail: "agent_not_active"),
            RestoreCreateOutcome.AgentCannotRestore => new RestoreStartResult(RestoreStartOutcome.AgentCannotRestore, Code: "agent_cannot_restore", Detail: "capability_not_supported"),
            RestoreCreateOutcome.IdempotencyConflict => new RestoreStartResult(RestoreStartOutcome.IdempotencyConflict, Code: "idempotency_conflict"),
            RestoreCreateOutcome.PrecheckRejected => new RestoreStartResult(RestoreStartOutcome.PrecheckRejected, Code: "precheck_rejected"),
            _ => new RestoreStartResult(RestoreStartOutcome.SourceRejected, Code: RejectionCode(result.Rejection!.Value))
        };
    }

    public async Task<RestoreView?> GetAsync(TenantId tenantId, Guid restoreId, CancellationToken cancellationToken)
    {
        var operation = await store.GetAsync(tenantId, restoreId, cancellationToken);
        return operation is null ? null : ToView(operation, includeResult: true, options.RollbackRetention, time.GetUtcNow());
    }

    public async Task<RestorePageView> ListAsync(TenantId tenantId, RestoreQuery query, CancellationToken cancellationToken)
    {
        var page = await store.ListAsync(tenantId, query, cancellationToken);
        return new RestorePageView([.. page.Items.Select(operation => ToView(operation, includeResult: false, options.RollbackRetention, time.GetUtcNow()))], page.TotalCount, page.Page, page.PageSize);
    }

    public async Task<RestoreView?> CancelAsync(TenantId tenantId, Guid restoreId, CancellationToken cancellationToken, Guid? requestedByUserId = null)
    {
        var operation = await store.RequestCancellationAsync(tenantId, restoreId, time.GetUtcNow(), cancellationToken, requestedByUserId);
        return operation is null ? null : ToView(operation, includeResult: true, options.RollbackRetention, time.GetUtcNow());
    }

    public async Task<(RestoreCleanupRequestOutcome Outcome, RestoreView? Restore)> RequestCleanupAsync(TenantId tenantId, Guid restoreId, RestoreCleanupKind kind, string? confirmDatabaseName,
        Guid? requestedByUserId, CancellationToken cancellationToken)
    {
        var current = await store.GetAsync(tenantId, restoreId, cancellationToken);
        if (current is null) return (RestoreCleanupRequestOutcome.NotFound, null);
        if (current.Cleanup.Kind != kind) return (RestoreCleanupRequestOutcome.NotApplicable, null);
        if (kind == RestoreCleanupKind.RollbackCopy && !string.Equals(confirmDatabaseName, current.Cleanup.DatabaseName, StringComparison.Ordinal))
            return (RestoreCleanupRequestOutcome.ConfirmationMismatch, null);
        var result = await store.RequestCleanupAsync(tenantId, restoreId, time.GetUtcNow(), options.RollbackRetention, requestedByUserId, cancellationToken);
        return (result.Outcome, result.Operation is null ? null : ToView(result.Operation, includeResult: false, options.RollbackRetention, time.GetUtcNow()));
    }


    public async Task<RestoreTaskSnapshot?> ClaimAsync(AgentIdentity identity, CancellationToken cancellationToken)
    {
        var claim = await platformStore.ClaimNextAsync(identity.TenantId, identity.AgentId, time.GetUtcNow(), options.LeaseDuration, options.UnclaimedExpiry, cancellationToken);
        return claim is null ? null : ToSnapshot(claim);
    }

    public Task<RestoreLeaseOutcome> StartAttemptAsync(AgentIdentity identity, Guid attemptId, BackupTaskStartRequest request, CancellationToken cancellationToken)
    {
        if (!RestoreInputValidation.IsValidStart(request)) throw new ArgumentException("Invalid start request.");
        var command = Command(identity, attemptId, request.LeaseToken) with
        {
            SoftwareVersion = request.SoftwareVersion, ProtocolVersion = request.ProtocolVersion, Platform = request.Platform
        };
        return platformStore.StartAsync(command, options.LeaseDuration, cancellationToken);
    }

    public Task<RestoreLeaseOutcome> RenewLeaseAsync(AgentIdentity identity, Guid attemptId, BackupTaskLeaseRequest request, CancellationToken cancellationToken)
    {
        if (request.LeaseToken == Guid.Empty) throw new ArgumentException("A lease token is required.");
        return platformStore.RenewLeaseAsync(Command(identity, attemptId, request.LeaseToken), options.LeaseDuration, cancellationToken);
    }

    public Task<BackupMutationResult> ReportProgressAsync(AgentIdentity identity, Guid attemptId, BackupTaskProgressRequest request, CancellationToken cancellationToken)
    {
        if (!RestoreInputValidation.IsValidProgress(request)) throw new ArgumentException("Invalid progress report.");
        return platformStore.ReportProgressAsync(Command(identity, attemptId, request.LeaseToken), new RestoreProgress(request.Stage, request.Percent), cancellationToken);
    }

    public Task<BackupMutationResult> CompleteAsync(AgentIdentity identity, Guid attemptId, RestoreTaskCompletionRequest request, CancellationToken cancellationToken)
    {
        var completion = RestoreInputValidation.ToCompletion(request);
        return platformStore.CompleteAsync(Command(identity, attemptId, request.LeaseToken), completion, cancellationToken);
    }

    public async Task<RestoreCleanupSnapshot?> ClaimCleanupAsync(AgentIdentity identity, CancellationToken cancellationToken)
    {
        var claim = await platformStore.ClaimCleanupAsync(identity.TenantId, identity.AgentId, time.GetUtcNow(), options.CleanupLeaseDuration, cancellationToken);
        if (claim is null) return null;
        var operation = claim.Operation;
        var target = operation.Target;
        return new RestoreCleanupSnapshot
        {
            Engine = claim.Engine, OperationId = operation.Id, TenantId = operation.TenantId.Value, LeaseToken = claim.LeaseToken, LeaseExpiresAt = operation.Cleanup.LeaseExpiresAt!.Value,
            Kind = operation.Cleanup.Kind.ToString(), DatabaseName = operation.Cleanup.DatabaseName!,
            Target = new RestoreTaskTarget
            {
                Host = target.Host, Port = target.Port, IntegratedSecurity = target.IntegratedSecurity, DatabaseCredentialReference = target.DatabaseCredentialReference,
                Encrypt = target.Encrypt, TrustServerCertificate = target.TrustServerCertificate
            }
        };
    }

    public Task<BackupMutationResult> CompleteCleanupAsync(AgentIdentity identity, Guid operationId, RestoreCleanupCompletionRequest request, CancellationToken cancellationToken)
    {
        if (request.LeaseToken == Guid.Empty) throw new ArgumentException("A lease token is required.");
        var removed = request.Outcome switch { "Dropped" or "NotFound" => true, "Failed" => false, _ => throw new ArgumentException("Invalid cleanup outcome.") };
        if (removed != (request.FailureCode is null) || request.FailureCode is { } code && !RestoreInputValidation.IsSafeCode(code))
            throw new ArgumentException("A failed cleanup carries a stable failure code; a successful one carries none.");
        return platformStore.CompleteCleanupAsync(identity.TenantId, identity.AgentId, operationId, request.LeaseToken, removed, request.FailureCode, time.GetUtcNow(), cancellationToken);
    }

    private RestoreLeaseCommand Command(AgentIdentity identity, Guid attemptId, Guid leaseToken) =>
        new(identity.TenantId, identity.AgentId, attemptId, leaseToken, time.GetUtcNow());


    public static (DateTimeOffset? StopAt, DateTimeOffset? EndOfLogAfterClockChange, int? ClockChangeMinutes) StopTime(DateTimeOffset? target, IReadOnlyList<RestorePartReplica>? parts)
    {
        var newestFirst = parts?.OrderByDescending(part => part.Ordinal).ToArray() ?? [];
        var logEndsAt = newestFirst.FirstOrDefault()?.LogEndsAt;
        if (target is not { } time || time >= logEndsAt) return default;
        if (newestFirst.Length > 0 && logEndsAt is null) return (time, null, null);
        var offsets = newestFirst.Take(2)
            .Select(part => part.SourceUtcOffsetMinutes ?? throw new InvalidOperationException("A restore to a point in time needs the offset of the source."))
            .DefaultIfEmpty(0).ToArray();
        var change = offsets.Max() - offsets.Min();
        return (time.ToOffset(TimeSpan.FromMinutes(offsets.Max())), change == 0 ? null : logEndsAt, change == 0 ? null : change);
    }

    public static RestoreTaskSnapshot ToSnapshot(RestoreClaim claim)
    {
        var operation = claim.Operation;
        var attempt = claim.Attempt;
        var replica = claim.Replica;
        RestoreTaskSource Source(BackupReplica forReplica, RestoreSourceAccess access, string format, string sourceChecksum) => new()
        {
            StorageProvider = forReplica.StorageProvider, StorageTarget = forReplica.StorageTarget, StorageKey = forReplica.Key,
            StorageExecutionLocation = forReplica.ExecutionLocation.ToString(), SizeBytes = forReplica.SizeBytes,
            Checksum = forReplica.Checksum, ChecksumAlgorithm = forReplica.ChecksumAlgorithm, Access = access.ToString(),
            Format = format, SourceChecksum = sourceChecksum
        };
        var source = Source(replica, operation.SourceAccess, claim.ArtifactFormat, claim.SourceChecksum);
        var resolved = claim.PartReplicas?.ToDictionary(part => part.Ordinal);
        var parts = operation.Parts.Count > 0
            ? operation.Parts.OrderBy(part => part.Ordinal)
                .Select(part => new RestoreTaskPart
                {
                    Ordinal = part.Ordinal, ArtifactId = part.ArtifactId, ReplicaId = part.ReplicaId, BackupType = part.BackupType,
                    Source = resolved?.TryGetValue(part.Ordinal, out var reported) == true
                        ? Source(reported.Replica, reported.Access, reported.Format, reported.SourceChecksum)
                        : source
                })
                .ToArray()
            : [new RestoreTaskPart { Ordinal = 1, ArtifactId = operation.ArtifactId, ReplicaId = operation.ReplicaId, BackupType = BackupTypes.Full, Source = source }];
        var stop = StopTime(operation.EffectiveTargetTime, claim.PartReplicas);
        return new RestoreTaskSnapshot
        {
            Engine = claim.Engine,
            OperationId = operation.Id, AttemptId = attempt.Id, AttemptNumber = attempt.Number, TenantId = operation.TenantId.Value, Purpose = operation.Purpose.ToString(),
            LeaseToken = attempt.LeaseToken!.Value, LeaseExpiresAt = attempt.LeaseExpiresAt!.Value,
            Parts = parts,
            StopAt = stop.StopAt,
            EndOfLogAfterClockChange = stop.EndOfLogAfterClockChange,
            ClockChangeMinutes = stop.ClockChangeMinutes,
            Target = new RestoreTaskTarget
            {
                Host = operation.Target.Host, Port = operation.Target.Port, IntegratedSecurity = operation.Target.IntegratedSecurity,
                DatabaseCredentialReference = operation.Target.DatabaseCredentialReference, Encrypt = operation.Target.Encrypt,
                TrustServerCertificate = operation.Target.TrustServerCertificate
            },
            DatabaseName = operation.DatabaseName,
            Mode = operation.Mode.ToString(),
            Options = new RestoreTaskOptions
            {
                TerminateActiveConnections = operation.Options.TerminateActiveConnections, VerifyChecksum = operation.Options.VerifyChecksum,
                VerifyBackup = operation.Options.VerifyBackup,
                Files = operation.Options.Files is { } files ? new RestoreFileSelection(files.Paths, files.RelativeDirectory) : null,
                SourcePaths = claim.SourcePaths
            },
            StagingReference = StagingReference,
            CancellationRequested = operation.CancellationRequestedAt is not null
        };
    }

    public static RestoreView ToView(RestoreOperation operation, bool includeResult, TimeSpan? rollbackRetention = null, DateTimeOffset? now = null)
    {
        var attempts = operation.Attempts.OrderBy(attempt => attempt.Number).ToArray();
        var current = attempts.LastOrDefault();
        var target = operation.Target;
        var options = operation.Options;
        return new RestoreView(operation.Id, operation.ArtifactId, operation.ReplicaId, operation.AgentId.Value, operation.Status, operation.Mode,
            operation.OverwritePolicy, operation.SourceAccess, operation.DatabaseName,
            new RestoreTargetView(target.Host, target.Port, target.IntegratedSecurity, target.DatabaseCredentialReference, target.Encrypt, target.TrustServerCertificate),
            new RestoreOptionsView(options.TerminateActiveConnections, options.VerifyChecksum, options.VerifyBackup,
                options.Files is { } files ? new RestoreFileSelection(files.Paths, files.RelativeDirectory) : null),
            operation.CreatedAt, operation.StartedAt, operation.CompletedAt, operation.CancellationRequestedAt,
            operation.FailureCode, operation.TargetState,
            new RestoreProgressView(current?.ProgressStage, current?.ProgressPercent, current?.ProgressAt),
            operation.PinsAreActive, includeResult ? RestoreInputValidation.ReadResult(operation.ResultJson) : null,
            [.. attempts.Select(attempt => new RestoreAttemptView(attempt.Id, attempt.Number, attempt.Status, attempt.CreatedAt, attempt.LeasedAt, attempt.StartedAt,
                attempt.CompletedAt, attempt.FailureCode, attempt.TargetState, attempt.ProgressStage, attempt.ProgressPercent, attempt.ProgressAt))],
            operation.Purpose, operation.PrecheckId, ToCleanupView(operation, rollbackRetention, now), VerificationOutcome(operation),
            operation.RequestedTargetTime, operation.EffectiveTargetTime, operation.ChainId,
            [.. operation.Parts.OrderBy(part => part.Ordinal).Select(part => new RestorePartView(part.Id, part.Ordinal, part.ArtifactId, part.ReplicaId, part.BackupType,
                part.FirstLsn, part.LastLsn, part.Outcome, part.CreatedAt, part.CompletedAt))]);
    }

    public static string? VerificationOutcome(RestoreOperation operation) => operation.Purpose != RestorePurpose.Verification || !operation.IsTerminal ? null : operation.Status switch
    {
        RestoreStatus.Succeeded => "Restored",
        RestoreStatus.Failed or RestoreStatus.AgentLost => "Failed",
        _ => "NotRun"
    };

    private static RestoreCleanupView? ToCleanupView(RestoreOperation operation, TimeSpan? rollbackRetention, DateTimeOffset? now)
    {
        var cleanup = operation.Cleanup;
        if (cleanup.Kind == RestoreCleanupKind.None) return null;
        DateTimeOffset? retainedUntil = cleanup.Kind == RestoreCleanupKind.RollbackCopy && rollbackRetention is { } retention && operation.CompletedAt is { } completed ? completed + retention : null;
        var canRequest = now is { } at && cleanup.CanBeRequested(at) && (cleanup.State != RestoreCleanupState.Retained || retainedUntil is null || retainedUntil <= at);
        return new RestoreCleanupView(cleanup.Kind, cleanup.State, cleanup.DatabaseName, cleanup.Attempts, cleanup.NextAttemptAt, cleanup.LastFailureCode,
            cleanup.NeedsAttention(now ?? DateTimeOffset.UtcNow), canRequest, retainedUntil);
    }

    public static string RejectionCode(RestoreSourceRejection rejection)
    {
        var name = rejection.ToString();
        var code = new StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            if (index > 0 && char.IsUpper(name[index])) code.Append('_');
            code.Append(char.ToLowerInvariant(name[index]));
        }
        return code.ToString();
    }

}

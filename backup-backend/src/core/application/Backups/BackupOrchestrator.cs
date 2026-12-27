using BackupPlatform.Domain.Storage;
using System.Text.Json.Serialization;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Storage;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Application.Restores;

namespace BackupPlatform.Application.Backups;

public sealed record BackupRetryPolicyRequest(int? MaxAttempts = null, double? InitialDelaySeconds = null, double? MaxDelaySeconds = null, string? Backoff = null, double? Jitter = null);
public sealed record BackupRetryPolicyView(int MaxAttempts, double InitialDelaySeconds, double MaxDelaySeconds, string Backoff, double Jitter);
public sealed record BackupRetentionPolicyRequest(bool? Enabled = null, double? KeepForSeconds = null, double? DeleteGracePeriodSeconds = null, string? Version = null);
public sealed record BackupRetentionPolicyView(bool Enabled, double KeepForSeconds, double DeleteGracePeriodSeconds);
public sealed record CreateBackupJobRequest(string Name, Guid AgentId, BackupExecutionConfiguration Configuration, BackupRetryPolicyRequest? RetryPolicy = null, string? OverlapPolicy = null, BackupPlanRequest? Plan = null, BackupRetentionPolicyRequest? Retention = null, bool? Enabled = null);
public sealed record UpdateBackupJobRequest(string Name, Guid AgentId, BackupExecutionConfiguration Configuration, BackupRetryPolicyRequest? RetryPolicy = null, string? OverlapPolicy = null,
    BackupPlanRequest? Plan = null, BackupRetentionPolicyRequest? Retention = null, bool? Enabled = null, string? Version = null);
public sealed record BackupJobUpdated(BackupJobView Job, string? ReplacedCredentialReference);
public sealed record BackupLastRunView(Guid Id, BackupRunViewStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, string? ReasonCode);
public sealed record BackupChainView(Guid Id, string AdmissionState, Guid AnchorArtifactId, string DatabaseName, Guid DatabaseFamilyId,
    DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, DateTimeOffset LastMemberAt, string? BrokenReason);
public sealed record BackupJobView(Guid Id, Guid AgentId, string Name, [property: JsonConverter(typeof(JsonStringEnumConverter<BackupOverlapPolicy>))] BackupOverlapPolicy OverlapPolicy, BackupRetryPolicyView RetryPolicy, bool Enabled, DateTimeOffset CreatedAt, BackupExecutionConfiguration Configuration, BackupPlanView? Plan = null, BackupRetentionPolicyView? Retention = null, BackupLastRunView? LastRun = null, string? AgentName = null, DateTimeOffset? NextOccurrenceAt = null, DateTimeOffset? ArchivedAt = null, bool AgentRevoked = false, BackupChainView? Chain = null, RestorePointWindowView? RestorableWindow = null, bool RestoreOnlyByDownload = false, string? Version = null, bool OlderBackupsKept = false);
public sealed record BackupRunChainMemberView(Guid RunId, Guid ArtifactId, string BackupType, DateTimeOffset CreatedAt, long SizeBytes, decimal? FirstLsn = null, decimal? LastLsn = null);
public sealed record BackupRunChainView(Guid Id, string AdmissionState, string? BrokenReason, IReadOnlyList<BackupRunChainMemberView> Members);
public sealed record BackupRunView(Guid Id, Guid JobId, Guid AgentId, BackupRunViewStatus Status, string BackupType, BackupTriggerView TriggerType, BackupExecutionConfiguration Configuration, int CurrentAttemptNumber, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, DateTimeOffset? CancellationRequestedAt, string? ReasonCode, string? Reason, BackupRetryView Retry, IReadOnlyList<BackupAttemptView> Attempts, DateTimeOffset? ScheduledFor = null, double? ScheduleDelaySeconds = null, DateTimeOffset? ClaimDeadline = null, BackupRetentionPolicyView? Retention = null, string? JobName = null, string? AgentName = null, BackupReplicationView? Replication = null, BackupSizeAnomalyView? SizeAnomalyStatus = null, double? SizeAnomalyDeviationRatio = null, long? SizeAnomalyBaselineBytes = null, BackupRunChainView? Chain = null, string? FailureDetail = null, BackupSkippedFilesView? SkippedFiles = null)
{
    public bool IsSizeAnomaly => SizeAnomalyStatus == BackupSizeAnomalyView.SizeAnomalyWarning;
    public BackupPauseReasonView? PauseReason { get; init; }
    public bool PauseRequested { get; init; }
}
public sealed record BackupSkippedFileEntryView(string Path, string Reason);
public sealed record BackupSkippedFilesView(int Count, IReadOnlyList<BackupSkippedFileEntryView> Items);
public static class BackupSkippedFilesViewMapper
{
    public static BackupSkippedFilesView? ToView(this BackupPlatform.Domain.Backups.BackupSkippedFiles? skipped) =>
        skipped is null ? null : new(skipped.Count, skipped.Items.Select(item => new BackupSkippedFileEntryView(item.Path, item.Reason)).ToArray());
}
public sealed record BackupRetryView(int MaxAttempts, int AttemptsUsed, string State, DateTimeOffset? NextAttemptAt, string? LastFailureCode, string? LastFailureReason, bool? LastFailureRetryable, [property: JsonConverter(typeof(JsonStringEnumConverter<BackupOverlapPolicy>))] BackupOverlapPolicy OverlapPolicy, BackupRetryPolicyView Policy);
public sealed record BackupAttemptView(Guid Id, int Number, BackupRunViewStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, string? ReasonCode, string? Reason, bool? Retryable, string? ProgressStage, double? ProgressPercent, DateTimeOffset? ProgressAt, IReadOnlyList<BackupArtifactView> Artifacts, BackupTriggerView? Trigger = null, BackupReplicationView? Replication = null, long? StagingNeededBytes = null, long? StagingAvailableBytes = null, string? FailureDetail = null, BackupSkippedFilesView? SkippedFiles = null);
public sealed record BackupArtifactView(Guid Id, long SizeBytes, string SourceChecksum, string ArtifactChecksum, string ChecksumAlgorithm, DateTimeOffset CreatedAt, IReadOnlyList<BackupReplicaView> Replicas,
    string State = "Available", DateTimeOffset? AcceptedAt = null, DateTimeOffset? RetentionExpiresAt = null, DateTimeOffset? RetentionPinnedAt = null, DateTimeOffset? DeleteAfter = null, string? DeleteReason = null,
    Guid? RunId = null, Guid? JobId = null, Guid? AttemptId = null, string? JobName = null, string? DatabaseName = null, string? AgentName = null, bool CancelDeleteAllowed = false, Guid? AgentId = null, string BackupType = "Full", BackupMetadataView? BackupMetadata = null,
    BackupReplicationView? Replication = null, ArtifactEncryptionView? Encryption = null,
    IReadOnlyList<string>? SourcePaths = null, DateTimeOffset? LastValidRestoreTime = null, bool? HasBulkLoggedData = null);
public sealed record ArtifactEncryptionView(string Format, string KeyId, int KeyVersion, IReadOnlyList<ArtifactRecipientView> Recipients);
public sealed record ArtifactRecipientView(string Type, string KeyId, int KeyVersion);
public sealed record BackupReplicaView(Guid Id, string StorageProvider, string StorageTarget, string Key, long SizeBytes, string Checksum, string ChecksumAlgorithm, string VerificationState, string VerificationMethod, DateTimeOffset CreatedAt, DateTimeOffset? VerifiedAt,
    string Status = "Available", bool Usable = true, DateTimeOffset? DeleteRequestedAt = null, DateTimeOffset? DeleteAfter = null, string? DeleteReason = null, DateTimeOffset? DeletedAt = null,
    int DeleteAttempts = 0, string? DeleteFailureCode = null, DateTimeOffset? DeleteNextAttemptAt = null,
    string DeletionExecutor = "Backend", bool WaitingForAgent = false, Guid? StorageConnectionId = null, DateTimeOffset? DeleteAbandonedAt = null);
public sealed record BackupReplicationView(int RequiredVerifiedReplicas, int VerifiedReplicas, int DestinationCount, string Status, bool PolicySatisfied, IReadOnlyList<BackupDestinationHealthView> Destinations);
public sealed record BackupDestinationHealthView(string StorageProvider, Guid? StorageConnectionId, bool IsPrimary, string State, string? FailureCode, string? FailureReason, bool ObjectMayRemain, Guid? ReplicaId, string? ReplicaStatus, string? RefusalCode = null, DateTimeOffset? RefusalAt = null);
public sealed class BackupOrchestrator(IBackupRunStore store, IBackupRunPlatformStore platformStore, TimeProvider time, BackupSchedulingOptions? scheduling = null, BackupRetentionOptions? retention = null, ITenantWrapKeyPlatformStore? wrapKeys = null,
    ArtifactRecoveryOptions? recovery = null, ITenantRecoveryKeyPlatformStore? tenantRecoveryKeys = null, IStorageCapacityProbeTrigger? probeTrigger = null)
{
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(120);

    public async Task<BackupJobCreation?> FindReplayAsync(TenantId tenantId, BackupJobIdempotency idempotency, CancellationToken cancellationToken)
    {
        var existing = await store.FindJobByIdempotencyKeyAsync(tenantId, idempotency.Key, cancellationToken);
        return existing is null ? null : Replay(existing, idempotency);
    }

    private BackupJobCreation Replay(BackupJob existing, BackupJobIdempotency idempotency) => existing.RequestFingerprint == idempotency.Fingerprint
        ? new(BackupJobCreateOutcome.Replayed, ToView(existing, time.GetUtcNow()))
        : new(BackupJobCreateOutcome.Conflict, null);

    public async Task<BackupJobCreation> CreateJobAsync(TenantId tenantId, CreateBackupJobRequest request, BackupJobIdempotency idempotency, CancellationToken cancellationToken, UserId? actor = null)
    {
        var candidate = NewJob(tenantId, request, idempotency);
        var job = await store.CreateJobAsync(candidate, cancellationToken, actor);
        if (job is null) return new(BackupJobCreateOutcome.NotFound, null);
        return job.Id == candidate.Id ? new(BackupJobCreateOutcome.Created, ToView(job, time.GetUtcNow())) : Replay(job, idempotency);
    }

    public async Task<BackupJobView?> CreateJobAsync(TenantId tenantId, CreateBackupJobRequest request, CancellationToken cancellationToken, UserId? actor = null)
    {
        var job = await store.CreateJobAsync(NewJob(tenantId, request, null), cancellationToken, actor);
        return job is null ? null : ToView(job, time.GetUtcNow());
    }

    private BackupJob NewJob(TenantId tenantId, CreateBackupJobRequest request, BackupJobIdempotency? idempotency)
    {
        BackupInputValidation.Validate(request);
        var configuration = ToDomain(request.Configuration);
        var now = time.GetUtcNow();
        var options = scheduling ?? new BackupSchedulingOptions();
        var overlap = ResolveOverlap(request);
        var plan = BackupScheduleService.ToPlanDomain(request.Plan, null, now, options);
        BackupPlan.EnsureSupportedTypes(configuration.Engine, plan);
        BackupRetentionPolicy policy;
        try { policy = ToDomain(request.Retention, retention ?? new BackupRetentionOptions(), null); }
        catch (ArgumentException) { throw new InvalidBackupJobException("retention"); }
        var newJob = new BackupJob(Guid.NewGuid(), tenantId, request.Name.Trim(), new AgentId(request.AgentId), configuration, now,
            ToDomain(request.RetryPolicy), overlap, plan, policy);
        if (request.Enabled is false) newJob.Disable();
        if (idempotency is not null) newJob.RecordCreationRequest(idempotency.Key, idempotency.Fingerprint);
        return newJob;
    }

    public async Task<BackupJobUpdated?> UpdateJobAsync(TenantId tenantId, Guid jobId, UpdateBackupJobRequest request, CancellationToken cancellationToken, UserId? actor = null)
    {
        var validation = new CreateBackupJobRequest(request.Name, request.AgentId, request.Configuration, request.RetryPolicy, request.OverlapPolicy, request.Plan, request.Retention);
        BackupInputValidation.Validate(validation);
        var now = time.GetUtcNow();
        var schedulingOptions = scheduling ?? new BackupSchedulingOptions();
        var retentionOptions = retention ?? new BackupRetentionOptions();
        string? previousReference = null;
        var wasCopyOnly = false;
        void ApplyRest(BackupJob target)
        {
            if (request.Plan is not null)
            {
                var plan = BackupScheduleService.ToPlanDomain(request.Plan, target, now, schedulingOptions);
                BackupPlan.EnsureSupportedTypes(target.Configuration.Engine, plan);
                if ((target.Configuration.CopyOnly || wasCopyOnly) && BackupPlan.IsChainPlan(plan))
                {
                    if (!request.Plan.ConfirmNextFullIsAnchor)
                        throw new InvalidBackupScheduleException("copyOnly", "copy_only_confirmation_required",
                            "Enabling differential or log backups turns copy-only off and makes the next full the chain anchor; confirm it first.");
                    if (target.Configuration.CopyOnly) target.Reconfigure(target.Configuration with { CopyOnly = false });
                }
                target.ChangePlan(plan);
            }
            if (request.Retention is not null)
            {
                try { target.ChangeRetention(ToDomain(request.Retention, retentionOptions, target.RetentionPolicy)); }
                catch (ArgumentException) { throw new InvalidBackupJobException("retention"); }
            }
            if (request.Enabled is true) target.Enable(now);
            else if (request.Enabled is false) target.Disable();
        }
        var command = new BackupJobUpdate(request.Name, new AgentId(request.AgentId), ToDomain(request.Configuration),
            request.RetryPolicy is null ? null : ToDomain(request.RetryPolicy),
            request.OverlapPolicy is null ? null : ToDomain(request.OverlapPolicy), ApplyRest, previous =>
            {
                previousReference = previous.Configuration.DatabaseCredentialReference;
                wasCopyOnly = previous.Configuration.CopyOnly;
            }, BackupVersion.Parse(request.Version));
        var job = await store.UpdateJobAsync(tenantId, jobId, command, cancellationToken, actor, now);
        if (job is null) return null;
        return new BackupJobUpdated(ToView(job, now), previousReference is not null && previousReference != job.Configuration.DatabaseCredentialReference ? previousReference : null);
    }

    private static BackupConfiguration ToDomain(BackupExecutionConfiguration c)
    {
        var destinations = (c.Destinations ?? []).Select(d => new BackupDestination(d.StorageProvider, d.StorageConnectionId, d.IsPrimary)
        {
            StorageExecutionLocation = d.StorageExecutionLocation switch
            {
                "Backend" => BackupStorageExecutionLocation.Backend,
                "Agent" => BackupStorageExecutionLocation.Agent,
                _ => throw new ArgumentException("Invalid storage execution location for destination.")
            },
            Direct = d.StorageProvider == StorageProviderTypes.Local
        }).ToArray();

        return new(c.Engine, c.Database, c.Host, c.Port,
            c.IntegratedSecurity, c.DatabaseCredentialReference, c.Encrypt, c.TrustServerCertificate, c.StagingReference,
            c.StoragePrefix, c.CopyOnly, c.ChecksumPolicy, c.CompressionPolicy)
        {
            Destinations = destinations,
            RequiredVerifiedReplicaCount = c.RequiredVerifiedReplicaCount > 0 ? c.RequiredVerifiedReplicaCount : 1,
            EncryptionPolicy = c.EncryptionPolicy,
            EnforceThreeTwoOne = c.EnforceThreeTwoOne,
            SourceSite = c.SourceSite,
            Files = c.Files is { } files ? new FileBackupPolicy { Paths = files.Paths, Includes = files.Includes, Excludes = files.Excludes, SymlinkPolicy = files.SymlinkPolicy } : null
        };
    }

    public Task<BackupStartResult> StartRunAsync(TenantId tenantId, Guid jobId, string key, CancellationToken cancellationToken, UserId? actor = null, string backupType = BackupTypes.Full)
    {
        if (!BackupInputValidation.IsValidKey(key))
        {
            throw new ArgumentException("A bounded Idempotency-Key is required.");
        }
        if (!BackupTypes.IsKnown(backupType)) throw new ArgumentException("Unknown backup type.", nameof(backupType));
        return store.StartRunAsync(tenantId, jobId, key, time.GetUtcNow(), cancellationToken, actor, backupType);
    }

    public Task<BackupRun?> CancelAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken, UserId? actor = null) =>
        store.RequestCancellationAsync(tenantId, runId, time.GetUtcNow(), cancellationToken, actor);

    public Task<BackupRetryResult> RetryAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken, UserId? actor = null) =>
        store.RetryRunAsync(tenantId, runId, time.GetUtcNow(), cancellationToken, actor);

    public async Task<BackupTaskSnapshot?> ClaimAsync(AgentIdentity identity, CancellationToken cancellationToken)
    {
        var claim = await platformStore.ClaimNextAsync(identity.TenantId, identity.AgentId, time.GetUtcNow(), LeaseDuration, cancellationToken);
        if (claim is null) return null;
        var policy = claim.Run.Configuration.EncryptionPolicy;
        BackupEncryptionInstruction? encryption = null;
        if (policy != "Off")
        {
            var key = await (wrapKeys ?? throw new InvalidOperationException("Encryption requires a tenant wrap key store.")).EnsureActiveAsync(claim.Run.TenantId, cancellationToken);
            var recipients = new List<BackupEncryptionRecipient> { Recipient(BackupRecipientTypes.TenantWrap, key.Version, key.KeyId, key.PublicKeySpki) };
            if (recovery?.PlatformRecovery is { } platform) recipients.Add(Recipient(BackupRecipientTypes.PlatformRecovery, platform.Version, platform.KeyId, platform.PublicKeySpki));
            if (tenantRecoveryKeys is not null && await tenantRecoveryKeys.GetAsync(claim.Run.TenantId, cancellationToken) is { } tenantKey)
                recipients.Add(Recipient(BackupRecipientTypes.TenantRecovery, tenantKey.Version, tenantKey.KeyId, tenantKey.PublicKeySpki));
            encryption = new BackupEncryptionInstruction { Required = policy == "Required", Recipients = recipients };
        }
        return new BackupTaskSnapshot
        {
            RunId = claim.Run.Id, JobId = claim.Run.JobId, TenantId = claim.Run.TenantId.Value,
            AttemptId = claim.Attempt.Id, AttemptNumber = claim.Attempt.Number,
            LeaseToken = claim.Attempt.LeaseToken!.Value, LeaseExpiresAt = claim.Attempt.LeaseExpiresAt!.Value,
            MaxArtifactBytes = claim.MaxArtifactBytes, QuotaDecisionRequired = claim.QuotaDecisionRequired, BackupType = claim.Run.BackupType,
            ResumeTransfer = claim.Attempt.StartedAt.HasValue,
            Checkpoints = (await platformStore.GetCheckpointsAsync(identity.TenantId, claim.Attempt.Id, cancellationToken))
                .Select(x => new TransferCheckpointContract { StorageProvider = x.StorageProvider, DestinationId = x.DestinationId,
                    VerifiedByteOffset = x.VerifiedByteOffset, ProviderState = x.ProviderState }).ToArray(),
            Configuration = ToWire(claim.Run.Configuration), CancellationRequested = claim.Run.CancellationRequestedAt is not null,
            Encryption = encryption
        };
    }

    public BackupLeaseCommand Command(AgentIdentity identity, Guid attemptId, Guid leaseToken) =>
        new(identity.TenantId, identity.AgentId, attemptId, leaseToken, time.GetUtcNow());

    public Task<BackupMutationResult> EndRefusedAsync(AgentIdentity identity, Guid attemptId, Guid leaseToken, string reason, CancellationToken cancellationToken) =>
        platformStore.CompleteAttemptAsync(Command(identity, attemptId, leaseToken), new BackupCompletion("Failed", reason, null), cancellationToken);

    public async Task<BackupMutationResult> CompleteAsync(AgentIdentity identity, Guid attemptId, BackupTaskCompletionRequest request, CancellationToken cancellationToken)
    {
        var claim = await platformStore.GetAttemptAsync(identity.TenantId, identity.AgentId, attemptId, cancellationToken);
        if (claim is null) return BackupMutationResult.NotFound;
        if (!BackupInputValidation.IsValidCompletion(request, claim.Run.Configuration, claim.Run.BackupType, claim.Attempt.Platform))
        {
            throw new ArgumentException("Invalid completion metadata.");
        }
        if (request.Status == "Paused")
            return await platformStore.CompleteAttemptAsync(Command(identity, attemptId, request.LeaseToken),
                new BackupCompletion("Paused", request.FailureCode, null), cancellationToken);
        request = await ApplyEncryptionPolicyAsync(identity.TenantId, claim.Run.Configuration, request, cancellationToken);
        var a = request.Artifact;
        var artifact = a is null ? null : new BackupArtifactResult(a.SizeBytes, a.SourceChecksum, a.ArtifactChecksum, a.ChecksumAlgorithm,
            a.CreatedAt, a.SourceMetadataJson, a.AppliedOptionsJson, a.Replicas.Select(r => new BackupReplicaResult(r.StorageProvider, r.StorageTarget,
                r.Key, r.SizeBytes, r.Checksum, r.ChecksumAlgorithm, r.VerificationState, r.VerificationMethod, r.CreatedAt, r.VerifiedAt, r.StorageConnectionId)).ToArray(),
            a.Format, a.EncryptionKeyId, a.EncryptionKeyVersion, a.EncryptionWrappedDekBase64, a.Format == ArtifactFormats.Bpe2 ? RecipientIndex(a.EncryptionRecipients) : null, a.Chain);
        var destinations = request.Destinations.Select(d => new BackupDestinationReport(d.StorageProvider, d.StorageConnectionId, d.State, d.Upload, d.Verification,
            d.FailureCode, d.Key, d.ObjectMayRemain, d.StartedAt, d.CompletedAt)).ToArray();
        var skipped = request.SkippedFiles is { } s ? new BackupPlatform.Domain.Backups.BackupSkippedFiles(s.Count,
            (s.Items ?? []).Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Path))
                .Select(item => new BackupPlatform.Contracts.Backups.BackupSkippedFileEntry(item.Path.TrimEnd('/'), item.Reason))
                .Where(item => BackupInputValidation.ValidSkippedEntry(item, claim.Attempt.Platform))
                .Select(item => new BackupPlatform.Domain.Backups.BackupSkippedFileEntry(item.Path, item.Reason))
                .Take(100).ToArray()) : null;
        var mutationResult = await platformStore.CompleteAttemptAsync(Command(identity, attemptId, request.LeaseToken), new BackupCompletion(request.Status, request.FailureCode, artifact, destinations, request.StagingNeededBytes, request.StagingAvailableBytes, request.FailureDetail, skipped), cancellationToken);
        if (mutationResult == BackupMutationResult.Accepted && probeTrigger is not null)
        {
            var connectionIds = destinations
                .Where(d => d.StorageConnectionId.HasValue && d.StorageConnectionId.Value != Guid.Empty)
                .Select(d => d.StorageConnectionId!.Value)
                .Concat(claim.Run.Configuration.Destinations
                    .Where(d => d.StorageConnectionId.HasValue && d.StorageConnectionId.Value != Guid.Empty)
                    .Select(d => d.StorageConnectionId!.Value))
                .Distinct()
                .ToList();

            foreach (var connId in connectionIds)
            {
                probeTrigger.EnqueueProbe(identity.TenantId, connId);
            }
        }
        return mutationResult;
    }
    private async Task<BackupTaskCompletionRequest> ApplyEncryptionPolicyAsync(TenantId tenantId, BackupConfiguration configuration, BackupTaskCompletionRequest request, CancellationToken cancellationToken)
    {
        if (request.Artifact is not { } a) return request;
        if (a.Format == ArtifactFormats.Bpe2)
        {
            if (wrapKeys is null || !await wrapKeys.OwnsKeyAsync(tenantId, a.EncryptionKeyId!, a.EncryptionKeyVersion!.Value, cancellationToken)
                || !await RecipientsAreIssuedAsync(tenantId, a.EncryptionRecipients, cancellationToken))
                throw new ArgumentException("Invalid completion metadata.");
            return request;
        }
        if (request.Status != "Succeeded" || configuration.EncryptionPolicy != "Required") return request;
        return request with
        {
            Status = "Failed", FailureCode = BackupFailureCodes.EncryptionRequired, Artifact = a with { Replicas = [] },
            Destinations = request.Destinations.Select(d => d.State != "Verified" ? d : d with
            {
                State = "Failed", Verification = "Failed", FailureCode = BackupFailureCodes.EncryptionRequired, ObjectMayRemain = true
            }).ToArray()
        };
    }

    private async Task<bool> RecipientsAreIssuedAsync(TenantId tenantId, IReadOnlyList<BackupTaskArtifactRecipient> recipients, CancellationToken cancellationToken)
    {
        var platform = recovery?.PlatformRecovery;
        var tenantKey = tenantRecoveryKeys is null ? null : await tenantRecoveryKeys.GetAsync(tenantId, cancellationToken);
        var reportedPlatform = recipients.SingleOrDefault(recipient => recipient.Type == BackupRecipientTypes.PlatformRecovery);
        var reportedTenant = recipients.SingleOrDefault(recipient => recipient.Type == BackupRecipientTypes.TenantRecovery);
        return (platform is null ? reportedPlatform is null : reportedPlatform is not null && reportedPlatform.KeyId == platform.KeyId && reportedPlatform.KeyVersion == platform.Version)
            && (tenantKey is null ? reportedTenant is null : reportedTenant is not null && reportedTenant.KeyId == tenantKey.KeyId && reportedTenant.KeyVersion == tenantKey.Version);
    }

    private static BackupEncryptionRecipient Recipient(string type, int version, string keyId, byte[] spki) =>
        new() { Type = type, KeyVersion = version, KeyId = keyId, PublicKeySpkiBase64 = Convert.ToBase64String(spki) };

    private static string RecipientIndex(IReadOnlyList<BackupTaskArtifactRecipient> recipients) =>
        System.Text.Json.JsonSerializer.Serialize(recipients.Select(recipient => new { type = recipient.Type, keyId = recipient.KeyId, keyVersion = recipient.KeyVersion }));

    public static BackupRetryPolicy ToDomain(BackupRetryPolicyRequest? request)
    {
        if (request is null) return BackupRetryPolicy.Default;
        var policy = BackupRetryPolicy.Default;
        BackupBackoffStrategy? backoff = request.Backoff is null ? null
            : TryParseName<BackupBackoffStrategy>(request.Backoff, out var parsed) ? parsed
            : throw new ArgumentException("Unknown backoff strategy.");
        return (policy with
        {
            MaxAttempts = request.MaxAttempts ?? policy.MaxAttempts,
            InitialDelay = request.InitialDelaySeconds is { } initial ? Seconds(initial) : policy.InitialDelay,
            MaxDelay = request.MaxDelaySeconds is { } max ? Seconds(max) : policy.MaxDelay,
            Backoff = backoff ?? policy.Backoff,
            Jitter = request.Jitter ?? policy.Jitter
        }).Validate();
    }

    public static BackupOverlapPolicy ToDomain(string? overlap) => overlap is null ? BackupOverlapPolicy.Skip
        : TryParseName<BackupOverlapPolicy>(overlap, out var parsed) ? parsed
        : throw new ArgumentException("Unknown overlap policy.");

    private static bool TryParseName<T>(string value, out T result) where T : struct, Enum
    {
        foreach (var name in Enum.GetNames<T>())
        {
            if (!string.Equals(name, value, StringComparison.OrdinalIgnoreCase)) continue;
            result = Enum.Parse<T>(name);
            return true;
        }
        result = default;
        return false;
    }

    private static TimeSpan Seconds(double value) =>
        double.IsFinite(value) && value is >= 0 and <= 86_400 ? TimeSpan.FromSeconds(value) : throw new ArgumentException("A delay is out of range.");

    public static BackupRetryPolicyView ToView(BackupRetryPolicy policy) => new(policy.MaxAttempts, policy.InitialDelay.TotalSeconds,
        policy.MaxDelay.TotalSeconds, policy.Backoff.ToString(), policy.Jitter);

    public static BackupRetentionPolicyView ToView(BackupRetentionPolicy policy) => new(policy.Enabled, policy.KeepFor.TotalSeconds, policy.DeleteGracePeriod.TotalSeconds);

    public static BackupRetentionPolicy ToDomain(BackupRetentionPolicyRequest? request, BackupRetentionOptions options, BackupRetentionPolicy? basis)
    {
        var start = basis ?? options.DefaultPolicy();
        if (request is null) return start.Validate();
        var policy = (start with
        {
            Enabled = request.Enabled ?? start.Enabled,
            KeepFor = request.KeepForSeconds is { } keep ? RetentionSeconds(keep) : start.KeepFor,
            DeleteGracePeriod = request.DeleteGracePeriodSeconds is { } grace ? RetentionSeconds(grace) : start.DeleteGracePeriod
        }).Validate();
        if (policy.Enabled && policy.KeepFor < options.MinimumKeepFor) throw new ArgumentException("KeepFor is below the platform minimum.");
        if (policy.DeleteGracePeriod < options.MinimumDeleteGracePeriod) throw new ArgumentException("DeleteGracePeriod is below the platform minimum.");
        return policy;
    }

    private static TimeSpan RetentionSeconds(double value) =>
        double.IsFinite(value) && value > 0 && value <= BackupRetentionPolicy.MaximumKeepForLimit.TotalSeconds ? TimeSpan.FromSeconds(value) : throw new ArgumentException("A retention duration is out of range.");

    public static BackupArtifactView ToView(BackupArtifact artifact, BackupRetentionPolicy? retention, Guid? runId = null, Guid? jobId = null, BackupConfiguration? snapshot = null)
    {
        var waiting = artifact.Replicas.Where(r => r.DeleteAfter is not null && r.Status is BackupReplicaStatus.DeletePending or BackupReplicaStatus.DeleteFailed or BackupReplicaStatus.Deleting).ToArray();
        return new(artifact.Id, artifact.SizeBytes, artifact.SourceChecksum, artifact.ArtifactChecksum, artifact.ChecksumAlgorithm, artifact.CreatedAt,
            artifact.Replicas.Select(ToView).ToArray(), artifact.State.ToString(), artifact.AcceptedAt, artifact.RetentionExpiresAt(retention), artifact.RetentionPinnedAt,
            waiting.Length == 0 ? null : waiting.Min(r => r.DeleteAfter), waiting.OrderBy(r => r.DeleteAfter).FirstOrDefault()?.DeleteReason?.ToString(),
            runId, jobId, artifact.AttemptId, CancelDeleteAllowed: artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.DeletePending && replica.VerificationState == "Verified"), BackupType: artifact.BackupType,
            BackupMetadata: BackupMetadataProjection.Read(artifact.SourceMetadataJson, artifact.AppliedOptionsJson),
            Replication: snapshot is null ? null : ToView(BackupReplicationEvaluator.ForArtifact(snapshot, artifact.Replicas)),
            Encryption: ToEncryptionView(artifact),
            SourcePaths: snapshot?.Files?.Paths.ToArray(), LastValidRestoreTime: artifact.LastValidRestoreTime, HasBulkLoggedData: artifact.HasBulkLoggedData);
    }

    private static ArtifactEncryptionView? ToEncryptionView(BackupArtifact artifact)
    {
        if (artifact.Format != BackupArtifact.BpeFormat) return null;
        var recipients = artifact.EncryptionRecipientsJson is null ? []
            : System.Text.Json.JsonSerializer.Deserialize<ArtifactRecipientView[]>(artifact.EncryptionRecipientsJson, System.Text.Json.JsonSerializerOptions.Web) ?? [];
        return new ArtifactEncryptionView(artifact.Format, artifact.EncryptionKeyId!, artifact.EncryptionKeyVersion!.Value, recipients);
    }

    public static BackupReplicaView ToView(BackupReplica r) => new(r.Id, r.StorageProvider, r.StorageTarget, r.Key, r.SizeBytes, r.Checksum, r.ChecksumAlgorithm,
        r.VerificationState, r.VerificationMethod, r.CreatedAt, r.VerifiedAt, r.Status.ToString(), r.IsUsable, r.DeleteRequestedAt, r.DeleteAfter,
        r.DeleteReason?.ToString(), r.DeletedAt, r.DeleteAttempts, r.DeleteFailureCode, r.DeleteNextAttemptAt, r.AgentExecuted ? nameof(BackupStorageExecutionLocation.Agent) : r.ExecutionLocation.ToString(), r.WaitingForAgent,
        r.StorageConnectionId == Guid.Empty ? null : r.StorageConnectionId, r.DeleteAbandonedAt);

    public static BackupJobView ToView(BackupJob job, DateTimeOffset now) => new(job.Id, job.AgentId.Value, job.Name, job.OverlapPolicy,
        ToView(job.RetryPolicy), job.Enabled, job.CreatedAt, ToWire(job.Configuration), BackupScheduleService.ToView(job, now), ToView(job.RetentionPolicy), ArchivedAt: job.ArchivedAt,
        NextOccurrenceAt: job.IsScheduled ? BackupPlan.NextOccurrence(job.Plan, now) : null);

    private static BackupOverlapPolicy ResolveOverlap(CreateBackupJobRequest request) =>
        request.OverlapPolicy is null ? BackupOverlapPolicy.Skip : ToDomain(request.OverlapPolicy);

    public static BackupRunView ToView(BackupRun run, BackupRetentionPolicy? retention)
    {
        var lastFailure = run.Attempts.Where(a => a.Status is BackupStatus.Failed or BackupStatus.AgentLost).OrderBy(a => a.Number).LastOrDefault();
        var retry = new BackupRetryView(run.RetryPolicy.MaxAttempts, run.CurrentAttemptNumber, run.RetryState.ToString(), run.NextAttemptAt,
            lastFailure?.TerminalReason, Reason(lastFailure?.TerminalReason), lastFailure is null ? null : BackupFailureCodes.IsRetryable(lastFailure.TerminalReason),
            run.OverlapPolicy, ToView(run.RetryPolicy));
        return new(run.Id, run.JobId, run.AgentId.Value, RunStatus(run.Status, run.CancellationRequestedAt), run.BackupType, Enum.Parse<BackupTriggerView>(run.TriggerType),
            ToWire(run.Configuration), run.CurrentAttemptNumber, run.CreatedAt, run.StartedAt, run.CompletedAt, run.CancellationRequestedAt,
            run.TerminalReason, Reason(run.TerminalReason), retry, run.Attempts.OrderBy(a => a.Number).Select(a => new BackupAttemptView(a.Id, a.Number,
                RunStatus(a.Status, null), a.CreatedAt, a.StartedAt, a.CompletedAt, a.TerminalReason, Reason(a.TerminalReason),
                a.Status is BackupStatus.Failed or BackupStatus.AgentLost ? BackupFailureCodes.IsRetryable(a.TerminalReason) : null, a.ProgressStage, a.ProgressPercent,
                a.ProgressAt, a.Artifacts.Select(artifact => ToView(artifact, retention, run.Id, run.JobId, run.Configuration)).ToArray(),
                AttemptTrigger(run, a), ToView(BackupReplicationEvaluator.ForAttempt(run.Configuration, a)), a.StagingNeededBytes, a.StagingAvailableBytes, a.FailureDetail,
                a.Status == BackupStatus.Succeeded ? run.SkippedFiles.ToView() : null)).ToArray(),
            run.ScheduledOccurrence, run.ScheduledOccurrence is { } scheduledFor ? Math.Max(0, (run.CreatedAt - scheduledFor).TotalSeconds) : null, run.ClaimDeadline, ToView(run.RetentionPolicy),
            Replication: ToView(EffectiveReplication(run)), SizeAnomalyStatus: run.SizeAnomalyStatus is null ? null : Enum.Parse<BackupSizeAnomalyView>(run.SizeAnomalyStatus),
            SizeAnomalyDeviationRatio: run.SizeAnomalyDeviationRatio, SizeAnomalyBaselineBytes: run.SizeAnomalyBaselineBytes,
            FailureDetail: run.Status is BackupStatus.Failed or BackupStatus.AgentLost ? lastFailure?.FailureDetail : run.CurrentAttempt.FailureDetail,
            SkippedFiles: run.SkippedFiles.ToView())
        { PauseReason = run.CurrentAttempt.PauseReason is { } pauseReason ? Enum.Parse<BackupPauseReasonView>(pauseReason.ToString()) : null, PauseRequested = run.CurrentAttempt.PauseRequested };
    }

    private static BackupReplicationHealth? EffectiveReplication(BackupRun run)
    {
        var health = run.Attempts.OrderByDescending(a => a.Status == BackupStatus.Succeeded).ThenByDescending(a => a.Number)
            .Select(a => BackupReplicationEvaluator.ForAttempt(run.Configuration, a)).FirstOrDefault(h => h is not null);
        return health;
    }

    private static BackupReplicationView? ToView(BackupReplicationHealth? health) => health is null ? null : new(health.RequiredVerifiedReplicas, health.VerifiedReplicas,
        health.DestinationCount, health.Status, health.PolicySatisfied, [.. health.Destinations.Select(d => new BackupDestinationHealthView(
            d.StorageProvider, d.StorageConnectionId, d.IsPrimary, d.State, d.FailureCode, Reason(d.FailureCode), d.ObjectMayRemain, d.ReplicaId, d.ReplicaStatus))]);

    private static BackupTriggerView AttemptTrigger(BackupRun run, BackupRunAttempt attempt)
    {
        if (attempt.Number == 1) return Enum.Parse<BackupTriggerView>(run.TriggerType);
        if (run.Facts.Any(fact => fact.AttemptId == attempt.Id && fact.Kind == "BackupManualRetryStarted")) return BackupTriggerView.ManualRetry;
        if (run.Facts.Any(fact => fact.AttemptId == attempt.Id && fact.Kind == "BackupAutomaticRetryStarted")) return BackupTriggerView.AutomaticRetry;
        return BackupTriggerView.Retry;
    }

    public static BackupRunViewStatus RunStatus(BackupStatus status, DateTimeOffset? cancellationRequestedAt) =>
        cancellationRequestedAt is not null && status is BackupStatus.Leased or BackupStatus.Running ? BackupRunViewStatus.CancellationRequested : Enum.Parse<BackupRunViewStatus>(status.ToString());

    public static string AdmissionMessage(string? code) => code switch
    {
        BackupAdmissionDenialCodes.SubscriptionRequired => "The tenant has no active subscription; no run was started.",
        BackupAdmissionDenialCodes.QuotaSizeUnknown => "The backup size is not yet known, so space cannot be reserved safely under the hard storage quota; no run was started. Ask an administrator to establish a size estimate.",
        BackupAdmissionDenialCodes.QuotaBoundedUploadUnsupported => "The agent does not enforce the hard storage quota before uploading; update the agent. No run was started.",
        BackupAdmissionDenialCodes.StorageConnectionDisabled => "The job's storage connection is disabled; no run was started. Existing backups on it stay available.",
        BackupAdmissionDenialCodes.StorageConnectionUnavailable => "The job's storage connection does not exist for this tenant and provider; no run was started.",
        BackupAdmissionDenialCodes.MultiDestinationExecutionNotSupported => "This occurrence was recorded while multi-destination backup execution was not available; no run was started.",
        BackupAdmissionDenialCodes.AgentMultiDestinationUnsupported => "The job's agent has not reported support for multi-destination backups: it is outdated, or it has not finished connecting yet (a new agent reports within seconds of its first heartbeat). Retry shortly or update the agent. No run was started.",
        BackupAdmissionDenialCodes.AgentCentralUploadUnsupported => "The job's agent has not reported support for uploading to central storage over HTTPS; update the agent and enable central upload in its configuration. No run was started.",
        BackupAdmissionDenialCodes.AgentEngineUnsupported => "The job's agent has not reported support for the selected backup engine; no run was started.",
        BackupAdmissionDenialCodes.DestinationCombinationUnsupported => "The job's storage destinations cannot run together as configured: the same connection is used more than once, or the job's agent does not support one of the destination types or the 3-2-1 check; no run was started.",
        BackupAdmissionDenialCodes.ThreeTwoOneUnsatisfied => "The job enforces 3-2-1, but its destinations do not span at least two media classes with one off-site copy; set the media class and site of the storage connections and the job's source site, then retry. No run was started.",
        BackupAdmissionDenialCodes.QuotaExceeded => "The backup does not fit in the remaining storage quota; no run was started.",
        BackupAdmissionDenialCodes.AgentDirectStorageUnsupported => "The job's storage destination needs a direct transfer that the agent has not reported support for; update the agent. No run was started.",
        BackupAdmissionDenialCodes.SystemDatabaseMaster => "The system database master only supports a plain full backup; choose another database or remove the other backup types. No run was started.",
        BackupAdmissionDenialCodes.SystemDatabaseTempdb => "The system database tempdb cannot be backed up; choose another database. No run was started.",
        BackupAdmissionDenialCodes.SystemDatabaseModel => "The system database model only supports a plain full backup; choose another database or remove the other backup types. No run was started.",
        BackupAdmissionDenialCodes.DatabaseSnapshot => "A database snapshot only supports a plain full backup; choose the source database. No run was started.",
        BackupAdmissionDenialCodes.ChainCopyOnly => "A copy-only job cannot have differential or log backups; turn off copy-only or remove those backup types. No run was started.",
        BackupAdmissionDenialCodes.ChainJobExists => "Another job already keeps the backup chain of this database; add the backup types to that job or disable it. No run was started.",
        BackupAdmissionDenialCodes.ChainRequired => "There is no full backup to build on yet; run a full backup first. No run was started.",
        BackupAdmissionDenialCodes.ChainAnchorMissing => "The full backup this one builds on is no longer available; run a new full backup.",
        BackupAdmissionDenialCodes.RecoveryModelSimple => "The database uses the SIMPLE recovery model, which has no log backups; switch it to FULL and run a new full backup, or remove log backups. No run was started.",
        BackupAdmissionDenialCodes.RecoveryModelUnknown => "The recovery model of the database is not known yet; run a full backup first. No run was started.",
        BackupAdmissionDenialCodes.AgentBackupTypeUnsupported => "The job's agent has not reported support for this backup type; update the agent. No run was started.",
        BackupAdmissionDenialCodes.BackupTypeNotInPlan => "The job's plan does not include this backup type; add it to the plan or choose another type. No run was started.",
        BackupAdmissionDenialCodes.CopyOnlyConfirmationRequired => "This database already has a backup chain; confirm a copy-only job or add the backup types to the existing job. No run was started.",
        _ => "No run was started for an unexpected reason; try again and, if it continues, give support the error code."
    };


    public static string? Reason(string? code) => code switch
    {
        null => null,
        BackupFailureCodes.PreCheckFailed => "The database backup pre-check failed.",
        BackupFailureCodes.SqlBackupFailed => "The backup could not be completed.",
        BackupFailureCodes.VerificationFailed => "The database backup did not pass verification.",
        BackupFailureCodes.HashFailed => "The backup checksum could not be computed.",
        BackupFailureCodes.QuotaExceeded => "The actual backup size exceeds the space available under the hard storage quota; the destination upload was refused.",
        BackupFailureCodes.StorageInsufficientSpace => "The backup storage does not have enough free space for this backup.",
        BackupFailureCodes.EncryptionRequired => "The job requires encryption but the backup artifact was not encrypted.",
        BackupFailureCodes.StorageWriteFailed => "The backup could not be written to the backup storage.",
        BackupFailureCodes.ReplicaVerificationFailed => "The stored backup replica did not pass verification.",
        BackupFailureCodes.DatabaseUnavailable => "The database server could not be reached.",
        BackupFailureCodes.OperationTimedOut => "A backup operation timed out.",
        BackupFailureCodes.StorageUnavailable => "The backup storage was temporarily unavailable.",
        BackupFailureCodes.StorageScopeNotConfigured => "Central storage has no folder scope configured for this tenant; the platform administrator must fix the central storage setting.",
        BackupFailureCodes.DatabaseNotFound => "The database does not exist on the server.",
        BackupFailureCodes.InvalidConfiguration => "The backup configuration is invalid.",
        BackupFailureCodes.UnsupportedCapability => "The database does not support a requested backup capability.",
        BackupFailureCodes.AuthenticationFailed => "The database credentials were rejected.",
        BackupFailureCodes.PermissionDenied => "A required permission is missing.",
        BackupFailureCodes.ServerCertificateUntrusted => "The database server's certificate could not be verified.",
        BackupFailureCodes.ServerTlsUnavailable => "The database server does not offer an encrypted connection; enable TLS on it or turn off connection encryption.",
        BackupFailureCodes.NetworkDenied => "The storage destination is blocked by the network security policy; check the destination address and storage settings.",
        BackupFailureCodes.StorageAuthenticationFailed => "The backup storage rejected the stored credentials.",
        BackupFailureCodes.StorageHostKeyMismatch => "The backup storage server's SSH host key does not match the pinned fingerprint.",
        BackupFailureCodes.StagingInvalid => "The staging directory is not usable.",
        BackupFailureCodes.AgentNotConfigured => "The agent is not set up to run this backup: its staging folder, local backup folder or database client tools are missing.",
        BackupFailureCodes.WalSegmentRemoved => "The PostgreSQL server removed WAL files that the physical backup still needed; use the Streaming backup mode or raise wal_keep_size on the server.",
        BackupFailureCodes.SnapshotFailed => "The point-in-time snapshot of the source could not be created.",
        BackupFailureCodes.ChainAnchorMissing => "The full backup this one builds on is no longer available, so this backup could not be kept; take a new full backup.",
        BackupFailureCodes.ChainBroken => "The backup chain is broken, so this backup could not be kept; take a new full backup.",
        BackupFailureCodes.ResultRefused => "The server did not accept the result because the backup program does not fit this server; update the backup program.",
        BackupFailureCodes.ResultNotAccepted => "The server did not accept the result of the backup.",
        BackupFailureCodes.ServerOutdated => "The backup program is newer than the server; update the server.",
        BackupFailureCodes.Cancelled => "The backup was cancelled.",
        BackupFailureCodes.ScheduleGraceExpired => "The scheduled backup could not start within its grace period and was dropped.",
        BackupFailureCodes.AgentLost => "The agent lease expired before the backup completed.",
        BackupFailureCodes.FileAccessDenied => "A file or folder to back up could not be read because of missing permissions.",
        BackupFailureCodes.FileLocked => "A file to back up could not be read because another program is using it.",
        BackupFailureCodes.FileBackupFailed => "The file backup could not be completed.",
        BackupFailureCodes.StagingDiskFull => "There is no space left in the backup computer's temporary folder.",
        _ => "The backup could not complete because of an internal error."
    };
    public static BackupExecutionConfiguration ToWire(BackupConfiguration c) => new()
    {
        Engine = c.Engine, Database = c.Database, Host = c.Host, Port = c.Port, IntegratedSecurity = c.IntegratedSecurity,
        DatabaseCredentialReference = c.DatabaseCredentialReference, Encrypt = c.Encrypt, TrustServerCertificate = c.TrustServerCertificate,
        StagingReference = c.StagingReference, StoragePrefix = c.StoragePrefix,
        CopyOnly = c.CopyOnly, ChecksumPolicy = c.ChecksumPolicy, CompressionPolicy = c.CompressionPolicy, EncryptionPolicy = c.EncryptionPolicy,
        Destinations = c.Destinations.Select(d => new BackupDestinationContract
        {
            StorageProvider = d.StorageProvider,
            StorageConnectionId = d.StorageConnectionId,
            StorageTarget = d.StorageTarget,
            StorageExecutionLocation = d.StorageExecutionLocation.ToString(),
            IsPrimary = d.IsPrimary,
            Direct = d.Direct,
            MediaClass = d.MediaClass,
            Site = d.Site,
            OffsiteVerified = d.OffsiteVerified
        }).ToArray(),
        RequiredVerifiedReplicaCount = c.RequiredVerifiedReplicaCount,
        EnforceThreeTwoOne = c.EnforceThreeTwoOne,
        SourceSite = c.SourceSite,
        Files = c.Files is { } files ? new BackupFileSelection { Paths = files.Paths, Includes = files.Includes, Excludes = files.Excludes, SymlinkPolicy = files.SymlinkPolicy } : null
    };
}

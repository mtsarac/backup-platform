using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public enum BackupManualRetryResult
{
    Started,
    Succeeded,
    Cancelled,
    InProgress,
    AttemptsExhausted
}

public sealed class BackupRun : ITenantOwned
{
    private readonly List<BackupRunAttempt> _attempts = [];
    private readonly List<BackupLifecycleFact> _facts = [];
    private IReadOnlyList<BackupRunAttempt>? _attemptView;
    private IReadOnlyList<BackupLifecycleFact>? _factView;
    private BackupRun() { TenantId = null!; AgentId = null!; Configuration = null!; IdempotencyKey = null!; RetryPolicy = null!; RetentionPolicy = null!; }
    public BackupRun(Guid id, TenantId tenantId, Guid jobId, AgentId agentId, BackupConfiguration configuration, string idempotencyKey, DateTimeOffset createdAt,
        BackupRetryPolicy? retryPolicy = null, BackupOverlapPolicy overlapPolicy = BackupOverlapPolicy.Skip,
        string triggerType = BackupTriggerTypes.Manual, DateTimeOffset? scheduledOccurrence = null, DateTimeOffset? claimDeadline = null,
        BackupRetentionPolicy? retentionPolicy = null, string backupType = BackupTypes.Full)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(jobId);
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(agentId);
        BackupGuard.Text(idempotencyKey, 128);
        if (!BackupTypes.IsKnown(backupType)) throw new ArgumentException("Unknown backup type.", nameof(backupType));
        if (!Enum.IsDefined(overlapPolicy)) throw new ArgumentException("Unknown overlap policy.");
        var scheduled = triggerType == BackupTriggerTypes.Scheduled;
        if (triggerType is not (BackupTriggerTypes.Manual or BackupTriggerTypes.Scheduled)) throw new ArgumentException("Unknown trigger type.");
        if (scheduled != scheduledOccurrence.HasValue || scheduled != claimDeadline.HasValue) throw new ArgumentException("Only a scheduled run has an occurrence and a claim deadline.");
        if (claimDeadline < scheduledOccurrence) throw new ArgumentException("The claim deadline cannot precede the occurrence.");
        Id = id;
        TenantId = tenantId;
        JobId = jobId;
        AgentId = agentId;
        Configuration = configuration.Validate() with { };
        RetryPolicy = (retryPolicy ?? BackupRetryPolicy.Default).Validate();
        RetentionPolicy = (retentionPolicy ?? BackupRetentionPolicy.Default).Validate();
        OverlapPolicy = overlapPolicy;
        BackupType = backupType;
        IdempotencyKey = idempotencyKey;
        CreatedAt = createdAt;
        TriggerType = triggerType;
        ScheduledOccurrence = scheduledOccurrence is { } occurrence ? BackupGuard.Timestamp(occurrence) : null;
        ClaimDeadline = claimDeadline is { } deadline ? BackupGuard.Timestamp(deadline) : null;
        Status = BackupStatus.Pending;
        Fact("BackupRunCreated", null, createdAt);
    }

    public static BackupRun ForScheduledOccurrence(Guid id, BackupJob job, DateTimeOffset occurrence, DateTimeOffset createdAt, BackupConfiguration? configuration = null) =>
        ForScheduledOccurrence(id, job, job.FullEntry, occurrence, createdAt, configuration);

    public static BackupRun ForScheduledOccurrence(Guid id, BackupJob job, BackupPlanEntry entry, DateTimeOffset occurrence, DateTimeOffset createdAt, BackupConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.Schedule.Enabled) throw new InvalidOperationException("The plan entry is not scheduled.");
        return new BackupRun(id, job.TenantId, job.Id, job.AgentId, configuration ?? job.Configuration, ScheduledKey(entry.BackupType, occurrence), createdAt, job.RetryPolicy, job.OverlapPolicy,
            BackupTriggerTypes.Scheduled, occurrence, occurrence + entry.Schedule.MissedRunGracePeriod, job.RetentionPolicy, entry.BackupType);
    }

    public static string ScheduledKey(string backupType, DateTimeOffset occurrence) => "scheduled-" + backupType + "-" + occurrence.UtcDateTime.ToString("yyyyMMddTHHmmssfffZ", System.Globalization.CultureInfo.InvariantCulture);
    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid JobId { get; private set; }
    public AgentId AgentId { get; private set; }
    public BackupConfiguration Configuration { get; private set; }
    public BackupRetryPolicy RetryPolicy { get; private set; }
    public BackupRetentionPolicy RetentionPolicy { get; private set; }
    public BackupOverlapPolicy OverlapPolicy { get; private set; }
    public string IdempotencyKey { get; private set; }
    public BackupStatus Status { get; private set; }
    public int CurrentAttemptNumber { get; private set; }
    public BackupRetryState RetryState { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string BackupType { get; private set; } = BackupTypes.Full;
    public string TriggerType { get; private set; } = BackupTriggerTypes.Manual;
    public DateTimeOffset? ScheduledOccurrence { get; private set; }
    public DateTimeOffset? ClaimDeadline { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? CancellationRequestedAt { get; private set; }
    public string? TerminalReason { get; private set; }
    public bool IsSizeAnomaly => SizeAnomalyStatus == BackupSizeAnomalyStatuses.SizeAnomalyWarning;
    public string? SizeAnomalyStatus { get; private set; }
    public double? SizeAnomalyDeviationRatio { get; private set; }
    public BackupSkippedFiles? SkippedFiles { get; private set; }
    public long? SizeAnomalyBaselineBytes { get; private set; }

    public void RecordSizeAnomaly(BackupSizeAnomalyResult result)
    {
        if (Status != BackupStatus.Succeeded || SizeAnomalyStatus is not null) throw new InvalidOperationException("Only a newly succeeded run can be evaluated.");
        SizeAnomalyStatus = result.Status;
        SizeAnomalyDeviationRatio = result.DeviationRatio;
        SizeAnomalyBaselineBytes = result.BaselineMeanBytes;
    }
    public IReadOnlyList<BackupRunAttempt> Attempts => _attemptView ??= _attempts.AsReadOnly();
    public IReadOnlyList<BackupLifecycleFact> Facts => _factView ??= _facts.AsReadOnly();
    public BackupRunAttempt CurrentAttempt => _attempts.Single(attempt => attempt.Number == CurrentAttemptNumber);
    public bool IsTerminal => IsTerminalStatus(Status);
    public static bool IsTerminalStatus(BackupStatus status) => status is BackupStatus.Succeeded or BackupStatus.Failed or BackupStatus.Cancelled or BackupStatus.AgentLost;
    public bool IsActive => !IsTerminal;

    public BackupRunAttempt QueueFirstAttempt(Guid id, DateTimeOffset now)
    {
        if (CurrentAttemptNumber != 0) throw new InvalidOperationException("The run already has its first attempt.");
        return AddAttempt(id, now, now, "AttemptQueued");
    }

    public bool ExpireUnclaimed(DateTimeOffset now)
    {
        if (Status != BackupStatus.Pending || CurrentAttemptNumber != 1 || CurrentAttempt.LeasedAt.HasValue || ClaimDeadline is not { } deadline || deadline >= now) return false;
        CurrentAttempt.CancelPending(now);
        EndTerminal(BackupStatus.Cancelled, BackupFailureCodes.ScheduleGraceExpired, BackupRetryState.None, now, "BackupScheduledRunExpired");
        return true;
    }

    public bool StartScheduledRetry(Guid attemptId, DateTimeOffset now)
    {
        if (Status != BackupStatus.RetryPending || NextAttemptAt is not { } due || due > now) return false;
        AddAttempt(attemptId, now, due, "BackupRetryStarted");
        Fact("BackupAutomaticRetryStarted", attemptId, now);
        return true;
    }

    public BackupManualRetryResult RequestManualRetry(Guid attemptId, DateTimeOffset now)
    {
        switch (Status)
        {
            case BackupStatus.Succeeded: return BackupManualRetryResult.Succeeded;
            case BackupStatus.Cancelled: return BackupManualRetryResult.Cancelled;
            case BackupStatus.Pending or BackupStatus.Leased or BackupStatus.Running or BackupStatus.Paused: return BackupManualRetryResult.InProgress;
        }
        if (!RetryPolicy.HasAttemptsRemaining(CurrentAttemptNumber)) return BackupManualRetryResult.AttemptsExhausted;
        AddAttempt(attemptId, now, now, "BackupRetryStarted");
        Fact("BackupManualRetryStarted", attemptId, now);
        return BackupManualRetryResult.Started;
    }

    public void Claim(Guid token, DateTimeOffset now, TimeSpan duration)
    {
        if (Status != BackupStatus.Pending) throw new InvalidOperationException("Only a pending run can be claimed.");
        CurrentAttempt.Claim(token, now, duration);
        Status = BackupStatus.Leased;
        Fact("AttemptLeased", CurrentAttempt.Id, now);
    }
    public void Start(Guid token, DateTimeOffset now, string software, string protocol, string platform)
    {
        var wasRunning = Status == BackupStatus.Running;
        CurrentAttempt.Start(token, now, software, protocol, platform);
        Status = BackupStatus.Running;
        StartedAt ??= now;
        if (!wasRunning) Fact("BackupRunStarted", CurrentAttempt.Id, now);
    }
    public void Renew(Guid token, DateTimeOffset now, TimeSpan duration) => CurrentAttempt.Renew(token, now, duration);
    public void Progress(Guid token, DateTimeOffset now, string stage, double? percent) => CurrentAttempt.Progress(token, now, stage, percent);
    public void RequestPause()
    {
        if (CancellationRequestedAt.HasValue) throw new InvalidOperationException("Cancellation is already requested.");
        CurrentAttempt.RequestPause();
    }
    public void Pause(Guid token, DateTimeOffset now, TransferPauseReason reason)
    {
        if (CancellationRequestedAt.HasValue) throw new InvalidOperationException("Cancellation is already requested.");
        CurrentAttempt.Pause(token, now, reason);
        Status = BackupStatus.Paused;
        Fact("BackupRunPaused", CurrentAttempt.Id, now);
    }
    public void Resume(DateTimeOffset now)
    {
        if (CancellationRequestedAt.HasValue) throw new InvalidOperationException("Cancellation is already requested.");
        CurrentAttempt.Resume();
        Status = BackupStatus.Pending;
        Fact("BackupRunResumed", CurrentAttempt.Id, now);
    }

    public const int MaxNetworkResumes = BackupRetryPolicy.MaximumAttemptsLimit;

    public bool ResumeAfterNetworkPause(DateTimeOffset now)
    {
        if (Status != BackupStatus.Paused || CancellationRequestedAt.HasValue || RetryPolicy.MaxAttempts == 1
            || CurrentAttempt is not { PauseReason: TransferPauseReason.PausedByNetworkError, ProgressAt: { } pausedAt } attempt) return false;
        var resumed = _facts.Count(fact => fact.AttemptId == attempt.Id && fact.Kind == "BackupNetworkResumeStarted");
        if (resumed >= MaxNetworkResumes || pausedAt + RetryPolicy.DelayAfter(resumed + 1, 0) > now) return false;
        Resume(now);
        Fact("BackupNetworkResumeStarted", attempt.Id, now);
        return true;
    }

    public void Complete(Guid token, DateTimeOffset now, BackupCompletion completion, double jitter = 0)
    {
        if (completion.Status != BackupStatus.Succeeded && completion.Artifact is { } artifact &&
            artifact.Replicas.Any(replica => replica.VerificationState == "Verified") &&
            !(Configuration.EnforceThreeTwoOne && completion.Status == BackupStatus.Failed &&
              completion.FailureCode == BackupFailureCodes.StorageUnavailable &&
              !BackupReplicationEvaluator.ForArtifact(Configuration, artifact.Replicas).PolicySatisfied))
            throw new ArgumentException("Only a replication policy failure may retain verified copies from an unsuccessful attempt.");
        if (!CurrentAttempt.Complete(token, now, completion, RetentionPolicy, SkippedFiles)) return;
        if (completion.Status == BackupStatus.Succeeded) SkippedFiles = completion.SkippedFiles;
        AfterAttemptEnded(now, jitter);
    }

    public void RequestCancellation(DateTimeOffset now)
    {
        if (IsTerminal || CancellationRequestedAt.HasValue) return;
        CancellationRequestedAt = now;
        Fact("BackupCancellationRequested", CurrentAttempt.Id, now);
        switch (Status)
        {
            case BackupStatus.Paused:
                CurrentAttempt.Resume();
                goto case BackupStatus.Pending;
            case BackupStatus.Pending:
                CurrentAttempt.CancelPending(now);
                EndCancelled(now);
                break;
            case BackupStatus.RetryPending:
                EndCancelled(now);
                break;
        }
    }

    public bool AbandonUpload(DateTimeOffset now)
    {
        if (IsTerminal) return false;
        CurrentAttempt.Abandon(now);
        EndTerminal(CurrentAttempt.Status, CurrentAttempt.TerminalReason, BackupRetryState.NotRetryable, now, "BackupRunFailed");
        return true;
    }

    public bool Expire(DateTimeOffset now, double jitter = 0, bool retainTransfer = false)
    {
        if (!CurrentAttempt.Expire(now, retainTransfer && !CancellationRequestedAt.HasValue)) return false;
        if (CurrentAttempt.Status == BackupStatus.Paused)
        {
            Status = BackupStatus.Paused;
            Fact("BackupRunPaused", CurrentAttempt.Id, now);
            return true;
        }
        AfterAttemptEnded(now, jitter);
        return true;
    }

    private void AfterAttemptEnded(DateTimeOffset now, double jitter)
    {
        var attempt = CurrentAttempt;
        if (attempt.Status == BackupStatus.Succeeded)
        {
            EndTerminal(BackupStatus.Succeeded, null, BackupRetryState.None, now, "BackupRunSucceeded");
            return;
        }
        if (attempt.Status == BackupStatus.Cancelled || CancellationRequestedAt.HasValue)
        {
            EndCancelled(now);
            return;
        }
        var retryable = BackupFailureCodes.IsRetryable(attempt.TerminalReason);
        if (retryable && RetryPolicy.HasAttemptsRemaining(attempt.Number))
        {
            Status = BackupStatus.RetryPending;
            RetryState = BackupRetryState.Scheduled;
            NextAttemptAt = BackupGuard.Timestamp(now + RetryPolicy.DelayAfter(attempt.Number, jitter));
            CompletedAt = null;
            TerminalReason = null;
            Fact("BackupRetryScheduled", attempt.Id, now);
            return;
        }
        if (retryable) Fact("BackupRetryExhausted", attempt.Id, now);
        EndTerminal(attempt.Status, attempt.TerminalReason, retryable ? BackupRetryState.Exhausted : BackupRetryState.NotRetryable, now, "BackupRunFailed");
    }

    private void EndCancelled(DateTimeOffset now) => EndTerminal(BackupStatus.Cancelled, BackupFailureCodes.Cancelled, BackupRetryState.None, now, "BackupRunCancelled");

    private void EndTerminal(BackupStatus status, string? reason, BackupRetryState retryState, DateTimeOffset now, string fact)
    {
        Status = status;
        TerminalReason = reason;
        RetryState = retryState;
        NextAttemptAt = null;
        CompletedAt = now;
        Fact(fact, CurrentAttempt.Id, now);
    }

    private BackupRunAttempt AddAttempt(Guid id, DateTimeOffset now, DateTimeOffset eligibleAt, string fact)
    {
        if (_attempts.Any(attempt => attempt.Id == id)) throw new ArgumentException("An attempt identifier cannot be reused.");
        if (!RetryPolicy.HasAttemptsRemaining(CurrentAttemptNumber)) throw new InvalidOperationException("The attempt budget is spent.");
        var attempt = new BackupRunAttempt(id, TenantId, Id, AgentId, checked(CurrentAttemptNumber + 1), now, eligibleAt);
        _attempts.Add(attempt);
        CurrentAttemptNumber = attempt.Number;
        Status = BackupStatus.Pending;
        RetryState = BackupRetryState.None;
        NextAttemptAt = null;
        CompletedAt = null;
        TerminalReason = null;
        Fact(fact, attempt.Id, now);
        return attempt;
    }

    private void Fact(string kind, Guid? attemptId, DateTimeOffset now) =>
        _facts.Add(new BackupLifecycleFact(Guid.NewGuid(), TenantId, Id, attemptId, kind, now));
}

public sealed class BackupLifecycleFact : ITenantOwned
{
    private BackupLifecycleFact() { TenantId = null!; Kind = null!; }
    internal BackupLifecycleFact(Guid id, TenantId tenantId, Guid runId, Guid? attemptId, string kind, DateTimeOffset at)
    { Id = id; TenantId = tenantId; RunId = runId; AttemptId = attemptId; Kind = kind; At = at; }
    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid RunId { get; private set; }
    public Guid? AttemptId { get; private set; }
    public string Kind { get; private set; }
    public DateTimeOffset At { get; private set; }
}

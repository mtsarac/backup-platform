using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public sealed class BackupRunAttempt : ITenantOwned
{
    private readonly List<BackupArtifact> _artifacts = [];
    private IReadOnlyList<BackupArtifact>? _artifactView;
    private BackupSkippedFiles? _skippedFiles;
    private readonly List<BackupDestinationOutcome> _outcomes = [];
    private IReadOnlyList<BackupDestinationOutcome>? _outcomeView;
    private BackupRunAttempt() { TenantId = null!; AgentId = null!; }
    internal BackupRunAttempt(Guid id, TenantId tenantId, Guid runId, AgentId agentId, int number, DateTimeOffset createdAt, DateTimeOffset? eligibleAt = null)
    {
        BackupGuard.Id(id);
        Id = id;
        TenantId = tenantId;
        RunId = runId;
        AgentId = agentId;
        Number = number;
        CreatedAt = createdAt;
        EligibleAt = eligibleAt is { } due && due < createdAt ? due : createdAt;
        Status = BackupStatus.Pending;
    }
    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid RunId { get; private set; }
    public AgentId AgentId { get; private set; }
    public int Number { get; private set; }
    public BackupStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset EligibleAt { get; private set; }
    public DateTimeOffset? LeasedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public string? SoftwareVersion { get; private set; }
    public string? ProtocolVersion { get; private set; }
    public string? Platform { get; private set; }
    public string? ProgressStage { get; private set; }
    public double? ProgressPercent { get; private set; }
    public DateTimeOffset? ProgressAt { get; private set; }
    public string? TerminalReason { get; private set; }
    public string? FailureDetail { get; private set; }
    public long? StagingNeededBytes { get; private set; }
    public long? StagingAvailableBytes { get; private set; }
    public bool PauseRequested { get; private set; }
    public TransferPauseReason? PauseReason { get; private set; }
    public IReadOnlyList<BackupArtifact> Artifacts => _artifactView ??= _artifacts.AsReadOnly();
    public IReadOnlyList<BackupDestinationOutcome> DestinationOutcomes => _outcomeView ??= _outcomes.AsReadOnly();
    public bool IsTerminal => Status is BackupStatus.Succeeded or BackupStatus.Failed or BackupStatus.Cancelled or BackupStatus.AgentLost;
    public bool HasLease(Guid token, DateTimeOffset now) => token != Guid.Empty && LeaseToken == token && LeaseExpiresAt > now && !IsTerminal;
    internal void RequestPause()
    {
        if (Status is not (BackupStatus.Running or BackupStatus.Leased)) throw new InvalidOperationException("Only an active transfer can pause.");
        PauseRequested = true;
    }
    internal void Pause(Guid token, DateTimeOffset now, TransferPauseReason reason)
    {
        RequireLease(token, now);
        if (!Enum.IsDefined(reason)) throw new ArgumentException("Invalid pause reason.");
        Status = BackupStatus.Paused;
        PauseReason = reason;
        PauseRequested = false;
        LeaseToken = null;
        LeaseExpiresAt = null;
        ProgressStage = "Paused";
        ProgressAt = now;
    }
    internal void Resume()
    {
        if (Status != BackupStatus.Paused) throw new InvalidOperationException("Only a paused attempt can resume.");
        Status = BackupStatus.Pending;
        PauseReason = null;
    }
    internal void Claim(Guid token, DateTimeOffset now, TimeSpan duration)
    {
        if (Status != BackupStatus.Pending || duration <= TimeSpan.Zero) throw new InvalidOperationException("Attempt cannot be claimed.");
        BackupGuard.Id(token);
        Status = BackupStatus.Leased;
        LeaseToken = token;
        LeasedAt = now;
        LeaseExpiresAt = now + duration;
    }
    internal void Start(Guid token, DateTimeOffset now, string software, string protocol, string platform)
    {
        RequireLease(token, now);
        BackupGuard.Text(software, 64);
        BackupGuard.Text(protocol, 32);
        BackupGuard.Text(platform, 32);
        if (Status == BackupStatus.Running)
        {
            if (SoftwareVersion != software || ProtocolVersion != protocol || Platform != platform)
                throw new InvalidOperationException("Start metadata is immutable.");
            return;
        }
        Status = BackupStatus.Running;
        StartedAt = now;
        SoftwareVersion = software;
        ProtocolVersion = protocol;
        Platform = platform;
    }
    internal void Renew(Guid token, DateTimeOffset now, TimeSpan duration)
    {
        RequireLease(token, now);
        if (duration <= TimeSpan.Zero) throw new ArgumentException("Invalid lease duration.");
        var expires = now + duration;
        if (expires > LeaseExpiresAt) LeaseExpiresAt = expires;
    }
    internal void Progress(Guid token, DateTimeOffset now, string stage, double? percent)
    {
        RequireLease(token, now);
        if (Status != BackupStatus.Running) throw new InvalidOperationException("Attempt is not running.");
        BackupGuard.Text(stage, 64);
        if (percent is not null && (!double.IsFinite(percent.Value) || percent is < 0 or > 100))
            throw new ArgumentException("Invalid progress percentage.");
        if (ProgressAt > now) return;
        ProgressStage = stage;
        ProgressPercent = percent;
        ProgressAt = now;
    }
    public void RecordTransfer(Guid token, DateTimeOffset now, BackupArtifact artifact)
    {
        RequireLease(token, now);
        if (Status != BackupStatus.Running || artifact.AttemptId != Id || artifact.TenantId != TenantId)
            throw new InvalidOperationException("Only a running lease holder may record a transfer.");
        var existing = _artifacts.SingleOrDefault();
        if (existing is null)
        {
            artifact.QueueOrphanCleanup(now);
            _artifacts.Add(artifact);
            return;
        }
        if (existing.SizeBytes != artifact.SizeBytes || existing.ArtifactChecksum != artifact.ArtifactChecksum)
            throw new ArgumentException("Transfers must refer to the same staged artifact.");
        var replica = artifact.Replicas.Single();
        var prior = existing.Replicas.SingleOrDefault(r => r.StorageConnectionId == replica.StorageConnectionId);
        if (prior is not null)
        {
            if (prior.Key != replica.Key) throw new ArgumentException("One destination cannot upload multiple objects in an attempt.");
            return;
        }
        existing.AddReplica(new BackupReplica(replica.Id, TenantId, existing.Id, replica.StorageProvider, replica.StorageTarget, replica.Key,
            replica.SizeBytes, replica.Checksum, replica.ChecksumAlgorithm, "Unverified", "None", replica.CreatedAt, null,
            replica.ExecutionLocation, replica.OwningAgentId, replica.StorageConnectionId));
        existing.QueueOrphanCleanup(now);
    }
    internal bool Complete(Guid token, DateTimeOffset now, BackupCompletion completion, BackupRetentionPolicy retention, BackupSkippedFiles? runSkippedFiles = null)
    {
        if (IsTerminal)
        {
            if (LeaseToken != token || !Matches(completion, runSkippedFiles)) throw new InvalidOperationException("Terminal outcome is immutable.");
            return false;
        }
        RequireLease(token, now);
        if (completion.Status is not (BackupStatus.Succeeded or BackupStatus.Failed or BackupStatus.Cancelled))
            throw new ArgumentException("Invalid terminal outcome.");
        if (completion.Status == BackupStatus.Failed && !BackupFailureCodes.IsAgentReportable(completion.FailureCode)
            && !BackupFailureCodes.IsPlatformGenerated(completion.FailureCode))
            throw new ArgumentException("Invalid failure category.");
        if (completion.Status == BackupStatus.Cancelled && completion.FailureCode is not (null or "Cancelled"))
            throw new ArgumentException("Invalid cancellation category.");
        if (completion.Status == BackupStatus.Succeeded)
        {
            if (Status != BackupStatus.Running || completion.Artifact is null || completion.FailureCode is not null)
                throw new InvalidOperationException("Success requires a running attempt and artifact.");
        }
        _artifacts.Clear();
        if (completion.Artifact is { } artifact)
        {
            if (artifact.AttemptId != Id || artifact.TenantId != TenantId)
                throw new ArgumentException("Artifact ownership mismatch.");
            if (completion.Status == BackupStatus.Succeeded || artifact.Replicas.Any(replica => replica.VerificationState == "Verified")) artifact.Seal(now, retention);
            else artifact.SealOrphans(now);
            _artifacts.Add(artifact);
        }
        foreach (var outcome in completion.Outcomes ?? [])
        {
            if (outcome.AttemptId != Id || outcome.TenantId != TenantId || outcome.RunId != RunId ||
                _outcomes.Any(existing => existing.StorageProvider == outcome.StorageProvider && existing.StorageConnectionId == outcome.StorageConnectionId))
                throw new ArgumentException("Destination outcome does not belong to this attempt.");
            _outcomes.Add(outcome);
        }
        StagingNeededBytes = completion.StagingNeededBytes;
        _skippedFiles = completion.SkippedFiles;
        StagingAvailableBytes = completion.StagingAvailableBytes;
        FailureDetail = completion.FailureDetail;
        Finish(completion.Status, completion.FailureCode, now);
        return true;
    }
    internal void CancelPending(DateTimeOffset now)
    {
        if (Status != BackupStatus.Pending) throw new InvalidOperationException("Attempt is not pending.");
        Finish(BackupStatus.Cancelled, "Cancelled", now);
    }
    internal void Abandon(DateTimeOffset now)
    {
        if (!IsTerminal) Finish(BackupStatus.AgentLost, BackupFailureCodes.AgentLost, now);
    }
    internal bool Expire(DateTimeOffset now, bool retainTransfer = false)
    {
        if (Status is not (BackupStatus.Leased or BackupStatus.Running) || LeaseExpiresAt > now) return false;
        if (retainTransfer)
        {
            Status = BackupStatus.Paused;
            PauseReason = TransferPauseReason.PausedByNetworkError;
            PauseRequested = false;
            LeaseToken = null;
            LeaseExpiresAt = null;
            ProgressStage = "Paused";
            ProgressAt = now;
            return true;
        }
        Finish(BackupStatus.AgentLost, "AgentLost", now);
        return true;
    }
    private bool Matches(BackupCompletion completion, BackupSkippedFiles? runSkippedFiles) => Status == completion.Status && TerminalReason == completion.FailureCode &&
        FailureDetail == completion.FailureDetail && (completion.SkippedFiles is null || SameSkippedFiles(runSkippedFiles ?? _skippedFiles, completion.SkippedFiles)) &&
        StagingNeededBytes == completion.StagingNeededBytes && StagingAvailableBytes == completion.StagingAvailableBytes &&
        (completion.Artifact is null ? _artifacts.Count == 0 : _artifacts.Count == 1 && _artifacts[0].SameResult(completion.Artifact)) &&
        _outcomes.Count == (completion.Outcomes?.Count ?? 0) && (completion.Outcomes ?? []).All(incoming => _outcomes.Any(stored => stored.SameResult(incoming)));
    private static bool SameSkippedFiles(BackupSkippedFiles? left, BackupSkippedFiles? right) =>
        left is not null && right is not null && left.Count == right.Count && left.Items.SequenceEqual(right.Items);
    private void Finish(BackupStatus status, string? reason, DateTimeOffset now)
    {
        if (IsTerminal) throw new InvalidOperationException("Terminal outcome is immutable.");
        if (reason is not null) BackupGuard.Reference(reason);
        Status = status;
        TerminalReason = reason;
        CompletedAt = now;
        ProgressStage = status switch
        {
            BackupStatus.Succeeded => "Completed",
            BackupStatus.Cancelled => "Cancelled",
            _ => "Failed"
        };
        if (status == BackupStatus.Succeeded) ProgressPercent = 100;
        ProgressAt = now;
    }
    private void RequireLease(Guid token, DateTimeOffset now)
    {
        if (!HasLease(token, now)) throw new InvalidOperationException("The attempt lease is expired or lost.");
    }
}

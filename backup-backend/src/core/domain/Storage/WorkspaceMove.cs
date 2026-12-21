using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Storage;

public enum WorkspaceMoveState
{
    Pending = 1,
    Copying = 2,
    Verifying = 3,
    Committing = 4,
    Cleaning = 5,
    Completed = 6,
    Failed = 7
}

public enum WorkspaceMoveCleanupState
{
    None = 1,
    Pending = 2,
    Deleting = 3,
    Failed = 4,
    Done = 5
}

public static class WorkspaceMoveCodes
{
    public const string MaintenanceNotConfirmed = "maintenance_not_confirmed";
    public const string AreaNotFound = "area_not_found";
    public const string AreaDisabled = "area_disabled";
    public const string SameArea = "same_area";
    public const string StorageUnavailable = "storage_unavailable";
    public const string WorkspaceBusy = "workspace_busy";
    public const string MountAccessActive = "mount_access_active";
    public const string MoveInProgress = "move_in_progress";
    public const string PreviousMoveUncleaned = "previous_move_uncleaned";
    public const string InsufficientSpace = "insufficient_space";
    public const string CopyFailed = "copy_failed";
    public const string VerificationFailed = "verification_failed";
    public const string CommitFailed = "commit_failed";
    public const string CleanupFailed = "cleanup_failed";
}

public sealed class WorkspaceMove : ITenantOwned
{
    public const int MaximumStagingLength = 512;
    public const int MaximumPhaseLength = 32;
    public const int MaximumErrorLength = 200;

    private WorkspaceMove()
    {
        TenantId = null!;
        Phase = null!;
        StagingIdentity = null!;
    }

    public WorkspaceMove(
        Guid id, TenantId workspaceId, Guid sourceAreaId, Guid targetAreaId,
        string stagingIdentity, long totalBytes, DateTimeOffset now)
    {
        BackupGuard.Id(id);
        ArgumentNullException.ThrowIfNull(workspaceId);
        if (sourceAreaId == Guid.Empty || targetAreaId == Guid.Empty || sourceAreaId == targetAreaId)
            throw new ArgumentException("A move needs two different storage areas.");
        if (totalBytes < 0) throw new ArgumentOutOfRangeException(nameof(totalBytes));
        Id = id;
        TenantId = workspaceId;
        SourceAreaId = sourceAreaId;
        TargetAreaId = targetAreaId;
        StagingIdentity = Staging(stagingIdentity);
        TotalBytes = totalBytes;
        ReservedBytes = totalBytes;
        State = WorkspaceMoveState.Pending;
        Phase = "pending";
        CleanupState = WorkspaceMoveCleanupState.None;
        CreatedAt = BackupGuard.Timestamp(now);
        UpdatedAt = CreatedAt;
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid SourceAreaId { get; private set; }
    public Guid TargetAreaId { get; private set; }
    public WorkspaceMoveState State { get; private set; }
    public WorkspaceMoveCleanupState CleanupState { get; private set; }
    public string Phase { get; private set; }
    public long TotalBytes { get; private set; }
    public long CopiedBytes { get; private set; }
    public long VerifiedBytes { get; private set; }
    public long ReservedBytes { get; private set; }
    public string StagingIdentity { get; private set; }
    public int AttemptCount { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }
    public DateTimeOffset? CommittedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    public bool IsTerminal => State is WorkspaceMoveState.Completed or WorkspaceMoveState.Failed;
    public bool NeedsFence => State is WorkspaceMoveState.Pending or WorkspaceMoveState.Copying
        or WorkspaceMoveState.Verifying or WorkspaceMoveState.Committing;
    public bool NeedsCleanup => CommittedAt is not null && CleanupState != WorkspaceMoveCleanupState.Done;

    public void StartAttempt(DateTimeOffset now)
    {
        AttemptCount++;
        UpdatedAt = BackupGuard.Timestamp(now);
    }

    public void Enter(WorkspaceMoveState state, string phase, DateTimeOffset now)
    {
        if (!Enum.IsDefined(state)) throw new ArgumentOutOfRangeException(nameof(state));
        State = state;
        Phase = PhaseName(phase);
        UpdatedAt = BackupGuard.Timestamp(now);
    }

    public void RecordProgress(long copiedBytes, long verifiedBytes, long reservedBytes, DateTimeOffset now)
    {
        CopiedBytes = Math.Clamp(copiedBytes, 0, TotalBytes);
        VerifiedBytes = Math.Clamp(verifiedBytes, 0, TotalBytes);
        ReservedBytes = Math.Clamp(reservedBytes, 0, TotalBytes);
        UpdatedAt = BackupGuard.Timestamp(now);
    }

    public void MarkPublished(DateTimeOffset now)
    {
        PublishedAt = BackupGuard.Timestamp(now);
        Phase = "published";
        UpdatedAt = PublishedAt.Value;
    }

    public void RebaseTotal(long totalBytes, DateTimeOffset now)
    {
        if (totalBytes < CopiedBytes || totalBytes < VerifiedBytes || totalBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(totalBytes));
        TotalBytes = totalBytes;
        ReservedBytes = Math.Max(0, totalBytes - CopiedBytes);
        UpdatedAt = BackupGuard.Timestamp(now);
    }

    public void Commit(DateTimeOffset now)
    {
        if (PublishedAt is null) throw new InvalidOperationException("A move is committed only after its staging data is published.");
        CommittedAt = BackupGuard.Timestamp(now);
        State = WorkspaceMoveState.Cleaning;
        CleanupState = WorkspaceMoveCleanupState.Pending;
        Phase = "cleanup";
        UpdatedAt = CommittedAt.Value;
    }

    public void CleanupStarted(DateTimeOffset now)
    {
        CleanupState = WorkspaceMoveCleanupState.Deleting;
        UpdatedAt = BackupGuard.Timestamp(now);
    }

    public void CleanupFailed(string code, DateTimeOffset now)
    {
        CleanupState = WorkspaceMoveCleanupState.Failed;
        LastError = Error(code);
        UpdatedAt = BackupGuard.Timestamp(now);
    }

    public void Complete(DateTimeOffset now)
    {
        State = WorkspaceMoveState.Completed;
        CleanupState = WorkspaceMoveCleanupState.Done;
        Phase = "completed";
        LastError = null;
        ReservedBytes = 0;
        CompletedAt = BackupGuard.Timestamp(now);
        UpdatedAt = CompletedAt.Value;
    }

    public void Fail(string code, DateTimeOffset now)
    {
        State = WorkspaceMoveState.Failed;
        Phase = "failed";
        LastError = Error(code);
        UpdatedAt = BackupGuard.Timestamp(now);
    }

    public void Rollback(string code, DateTimeOffset now)
    {
        Fail(code, now);
        CleanupState = WorkspaceMoveCleanupState.Done;
        ReservedBytes = 0;
    }

    private static string Staging(string stagingIdentity)
    {
        var value = stagingIdentity?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaximumStagingLength || value.Any(char.IsControl))
            throw new ArgumentException("Invalid staging identity.", nameof(stagingIdentity));
        return value;
    }

    private static string PhaseName(string phase)
    {
        var value = phase?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaximumPhaseLength || value.Any(char.IsControl))
            throw new ArgumentException("Invalid move phase.", nameof(phase));
        return value;
    }

    private static string Error(string code)
    {
        var value = code?.Trim();
        if (string.IsNullOrEmpty(value)) value = WorkspaceMoveCodes.CopyFailed;
        return value.Length > MaximumErrorLength ? value[..MaximumErrorLength] : value;
    }
}

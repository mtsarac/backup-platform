using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public enum BackupOccurrenceOutcome
{
    RunCreated = 1,
    SkippedOverlap = 2,
    MissedGraceExpired = 3,
    MissedSuperseded = 4,
    JobDisabled = 5,
    AdmissionDenied = 6
}

public static class BackupOccurrenceReasons
{
    public const string RunCreated = "run_created";
    public const string ActiveRun = "active_run";
    public const string AgentUnavailable = "agent_unavailable";
    public const string GraceElapsed = "grace_elapsed";
    public const string SupersededByLater = "superseded_by_later_occurrence";
    public const string JobDisabled = "job_disabled";
    public const string ScheduleDisabled = "schedule_disabled";
}

public static class BackupAdmissionDenialCodes
{
    public const string SubscriptionRequired = "subscription_required";
    public const string QuotaExceeded = "quota_exceeded";
    public const string QuotaSizeUnknown = "quota_size_unknown";
    public const string QuotaBoundedUploadUnsupported = "quota_bounded_upload_unsupported";
    public const string StorageConnectionDisabled = "storage_connection_disabled";
    public const string StorageConnectionUnavailable = "storage_connection_unavailable";
    public const string MultiDestinationExecutionNotSupported = "multi_destination_execution_not_supported";
    public const string AgentMultiDestinationUnsupported = "agent_multi_destination_unsupported";
    public const string AgentDirectStorageUnsupported = "agent_direct_storage_unsupported";
    public const string AgentCentralUploadUnsupported = "agent_central_upload_unsupported";
    public const string DestinationCombinationUnsupported = "destination_combination_unsupported";
    public const string ThreeTwoOneUnsatisfied = "three_two_one_unsatisfied";
    public const string AgentEngineUnsupported = "agent_engine_unsupported";

    public static bool IsKnown(string? code) => code is SubscriptionRequired or QuotaExceeded or QuotaSizeUnknown or StorageConnectionDisabled or StorageConnectionUnavailable
        or MultiDestinationExecutionNotSupported or AgentMultiDestinationUnsupported or AgentCentralUploadUnsupported or AgentEngineUnsupported or DestinationCombinationUnsupported or ThreeTwoOneUnsatisfied or QuotaBoundedUploadUnsupported;
}

public static class BackupTriggerTypes
{
    public const string Manual = "Manual";
    public const string Scheduled = "Scheduled";
    public const string Retry = "Retry";
}

public sealed class BackupScheduleOccurrence : ITenantOwned
{
    private BackupScheduleOccurrence() { TenantId = null!; Outcome = default; Reason = null!; }
    public BackupScheduleOccurrence(Guid id, TenantId tenantId, Guid jobId, DateTimeOffset scheduledAt, BackupOccurrenceOutcome outcome, string reason, Guid? runId, DateTimeOffset decidedAt)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(jobId);
        ArgumentNullException.ThrowIfNull(tenantId);
        if (!Enum.IsDefined(outcome)) throw new ArgumentException("Unknown occurrence outcome.");
        BackupGuard.Reference(reason);
        if ((outcome is BackupOccurrenceOutcome.RunCreated or BackupOccurrenceOutcome.SkippedOverlap) != runId.HasValue)
            throw new ArgumentException("RunCreated and SkippedOverlap name a run; no other outcome does.");
        Id = id;
        TenantId = tenantId;
        JobId = jobId;
        ScheduledAt = BackupGuard.Timestamp(scheduledAt);
        Outcome = outcome;
        Reason = reason;
        RunId = runId;
        DecidedAt = BackupGuard.Timestamp(decidedAt);
    }
    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid JobId { get; private set; }
    public DateTimeOffset ScheduledAt { get; private set; }
    public BackupOccurrenceOutcome Outcome { get; private set; }
    public string Reason { get; private set; }
    public Guid? RunId { get; private set; }
    public DateTimeOffset DecidedAt { get; private set; }
}

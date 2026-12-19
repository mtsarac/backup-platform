using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestoreContext
{
    public DatabaseRestoreContext(
        DatabaseRestorePipelineRequest request,
        IDatabaseRestoreProvider? provider,
        IStorageProvider? storage,
        RestoreStageTracker tracker,
        ILogger logger,
        TimeProvider time,
        StagingUsageRegistry? usage)
    {
        Request = request;
        Provider = provider;
        Storage = storage;
        Tracker = tracker;
        Logger = logger;
        Time = time;
        Usage = usage;
        Staging = new AgentStagingDirectory(request.Staging.AgentDirectory);
    }

    public DatabaseRestorePipelineRequest Request { get; }
    public IDatabaseRestoreProvider? Provider { get; }
    public IStorageProvider? Storage { get; }
    public RestoreStageTracker Tracker { get; }
    public ILogger Logger { get; }
    public TimeProvider Time { get; }
    public AgentStagingDirectory Staging { get; }
    public StagingUsageRegistry? Usage { get; }

    public List<IDisposable> Holds { get; } = [];
    public List<BackupWarning> Warnings { get; } = [];
    public List<BackupPreCheckItem> PreCheck { get; } = [];
    public List<string> StagedFiles { get; } = [];

    public DateTimeOffset StartedAt { get; set; }
    public string? StagedName { get; set; }
    public long CopiedBytes { get; set; }
    public bool CopyOverflow { get; set; }
    public ContentChecksum? CopiedChecksum { get; set; }
    public bool ChecksumVerified { get; set; }
    public bool BackupVerified { get; set; }
    public RestoreBackupInspection? Inspection { get; set; }
    public RestorePlan? Plan { get; set; }
    public bool ExecuteStarted { get; set; }
    public DatabaseRestoreResult? ExecuteResult { get; set; }
    public StagingCleanup StagingCleanup { get; set; } = StagingCleanup.NotNeeded;
    public RestoreVerificationReport? VerificationReport { get; set; }
    public VerificationCleanup VerificationCleanup { get; set; } = VerificationCleanup.NotCreated;
    public string? VerificationCleanupReason { get; set; }

    public void Pass(string checkId, string reason, string message) =>
        PreCheck.Add(new BackupPreCheckItem(checkId, BackupPreCheckStatus.Passed, reason, message));

    public void Warn(string checkId, string reason, string message) =>
        PreCheck.Add(new BackupPreCheckItem(checkId, BackupPreCheckStatus.Warning, reason, message));

    public RestoreStageFailedException FailCheck(
        RestoreExecutionStage stage,
        string code,
        string checkId,
        string reason,
        string message,
        BackupFailureCause cause = BackupFailureCause.Unclassified,
        Exception? exception = null)
    {
        PreCheck.Add(new BackupPreCheckItem(checkId, BackupPreCheckStatus.Failed, reason, message, cause));
        return Fail(stage, code, reason, message, exception);
    }

    public RestoreStageFailedException Fail(
        RestoreExecutionStage stage,
        string code,
        string reason,
        string message,
        Exception? exception = null) =>
        new(Classify(stage, code, reason, message, exception));

    public RestorePipelineFailure Classify(RestoreExecutionStage stage, string code, string reason, string message, Exception? exception)
    {
        DatabaseRestorePipeline.LogStageFailed(Logger, exception, stage, code, reason);
        return new RestorePipelineFailure(code, stage, reason, message);
    }

    public RestoreStageFailedException ProviderFailure(RestoreFailure failure)
    {
        if (failure.Kind == RestoreFailureKind.Cancelled)
        {
            return new RestoreStageFailedException(new RestorePipelineFailure(
                RestoreAgentFailureCodes.Cancelled, failure.Stage, failure.ReasonCode, failure.Message));
        }

        return Fail(failure.Stage, RestoreFailureMapping.Map(failure.ReasonCode, failure.Cause, failure.Kind), failure.ReasonCode, failure.Message);
    }

    public RestoreStageFailedException StorageFailure(RestoreExecutionStage stage, StorageException exception, string? checkId = null)
    {
        var code = RestoreFailureMapping.FromStorage(exception.Kind);
        var reason = exception.Kind == StorageFailureKind.NotFound ? RestorePipelineReasons.ReplicaMissing : RestorePipelineReasons.ReplicaReadFailed;
        return checkId is null
            ? Fail(stage, code, reason, exception.Message, exception)
            : FailCheck(stage, code, checkId, reason, exception.Message, exception: exception);
    }

    public void FailOnFailedItem(BackupPreCheckReport report, RestoreExecutionStage stage)
    {
        if (report.CanProceed)
        {
            return;
        }

        var first = report.Items.First(item => item.Status == BackupPreCheckStatus.Failed);
        throw Fail(stage, RestoreFailureMapping.Map(first.ReasonCode, first.Cause, RestoreFailureKind.PreCheckFailed), first.ReasonCode, first.Message);
    }
}

using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestorePartRun(int ordinal, DatabaseRestorePartRequest part)
{
    public int Ordinal { get; } = ordinal;
    public DatabaseRestorePartRequest Part { get; } = part;
    public string? StagedName { get; set; }
    public List<string> StagedFiles { get; } = [];
    public long CopiedBytes { get; set; }
    public bool CopyOverflow { get; set; }
    public ContentChecksum? CopiedChecksum { get; set; }
    public bool ChecksumVerified { get; set; }
    public bool BackupVerified { get; set; }
    public RestoreBackupInspection? Inspection { get; set; }
    public DatabaseRestoreStepOutcome? Outcome { get; set; }
}

internal sealed class DatabaseRestoreContext
{
    public DatabaseRestoreContext(
        DatabaseRestorePipelineRequest request,
        IDatabaseRestoreProvider? provider,
        IReadOnlyList<IStorageProvider?> storages,
        RestoreStageTracker tracker,
        ILogger logger,
        TimeProvider time,
        StagingUsageRegistry? usage)
    {
        Request = request;
        Provider = provider;
        Storages = storages;
        Tracker = tracker;
        Logger = logger;
        Time = time;
        Usage = usage;
        Staging = new AgentStagingDirectory(request.Staging.AgentDirectory);
        Parts = [.. request.Parts.Select((part, index) => new DatabaseRestorePartRun(index + 1, part))];
    }

    public DatabaseRestorePipelineRequest Request { get; }
    public IDatabaseRestoreProvider? Provider { get; }
    public IReadOnlyList<IStorageProvider?> Storages { get; }

    public RestoreStageTracker Tracker { get; }
    public ILogger Logger { get; }
    public TimeProvider Time { get; }
    public AgentStagingDirectory Staging { get; }
    public StagingUsageRegistry? Usage { get; }

    public IReadOnlyList<DatabaseRestorePartRun> Parts { get; }
    public int CurrentIndex { get; private set; } = -1;
    public DatabaseRestorePartRun Current => Parts[CurrentIndex];

    public DatabaseRestorePartRun Advance()
    {
        CurrentIndex++;
        return Current;
    }

    public void Reset() => CurrentIndex = -1;

    public List<IDisposable> Holds { get; } = [];

    public List<BackupWarning> Warnings { get; } = [];

    public List<BackupPreCheckItem> PreCheck { get; } = [];

    public DateTimeOffset StartedAt { get; set; }

    public RestoreBackupInspection? Inspection => Parts[0].Inspection;

    public RestorePlan? Plan { get; set; }

    public bool ExecuteStarted { get; set; }

    public DatabaseRestoreResult? ExecuteResult { get; set; }

    public StagingCleanup StagingCleanup { get; set; } = StagingCleanup.NotNeeded;

    public RestoreVerificationReport? VerificationReport { get; set; }

    public VerificationCleanup VerificationCleanup { get; set; } = VerificationCleanup.NotCreated;

    public string? VerificationCleanupReason { get; set; }

    public bool ChecksumVerified => Parts.All(part => part.ChecksumVerified);

    public bool BackupVerified => Parts.All(part => part.BackupVerified);

    public IEnumerable<string> StagedFiles => Parts.SelectMany(part => part.StagedFiles);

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
        PreCheck.Add(new BackupPreCheckItem(checkId, BackupPreCheckStatus.Failed, reason, Named(message), cause));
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
        return new RestorePipelineFailure(code, stage, reason, Named(message), CurrentIndex < 0 ? null : Current.Ordinal);
    }

    private string Named(string message) =>
        CurrentIndex < 0 || Parts.Count < 2 ? message : $"Part {Current.Ordinal} ({Current.Part.BackupType}): {message}";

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

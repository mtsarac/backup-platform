namespace BackupPlatform.Domain.Restores;

public enum RestorePurpose
{
    Execution = 1,
    Precheck = 2,
    Discovery = 3,
    Verification = 4
}

public enum RestoreMode
{
    NewDatabase = 1,
    ReplaceExistingDatabase = 2
}

public enum RestoreOverwritePolicy
{
    Forbidden = 1,
    ReplaceExisting = 2
}

public enum RestoreSourceAccess
{
    AgentLocal = 1,
    CentralStorage = 2,
    BackendRelayed = 3,
    AgentDirect = 4
}

public enum RestoreStatus
{
    Pending = 1, Leased = 2, Running = 3, Succeeded = 4, Failed = 5, Cancelled = 6, AgentLost = 7
}

public enum RestoreTargetState
{
    NotModified = 1,
    Online = 2,
    PartiallyRestored = 3,
    Unknown = 4
}

public enum RestorePartOutcome
{
    Pending = 1, Applied = 2, Failed = 3, Cancelled = 4
}

public static class RestoreStages
{
    public const string Preparing = "Preparing";
    public const string DownloadingArtifact = "DownloadingArtifact";
    public const string VerifyingChecksum = "VerifyingChecksum";
    public const string InspectingBackup = "InspectingBackup";
    public const string PreparingTarget = "PreparingTarget";
    public const string Restoring = "Restoring";
    public const string Finalizing = "Finalizing";
    public const string Verifying = "Verifying";
    public const string CleaningUp = "CleaningUp";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> All { get; } =
        [Preparing, DownloadingArtifact, VerifyingChecksum, InspectingBackup, PreparingTarget, Restoring, Finalizing, Verifying, CleaningUp, Completed, Failed, Cancelled];

    public static bool IsKnown(string? stage) => stage is not null && All.Contains(stage, StringComparer.Ordinal);

}

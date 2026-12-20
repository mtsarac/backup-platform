namespace BackupPlatform.Domain.Backups;

public enum BackupChainBreakReason
{
    LogCoverage = 1,
    LogFork,
    DifferentialBase,
    RequiredMember,
    ExternalFull,
    ExternalLog,
    ResetFork
}

public static class BackupChainBreakReasonText
{
    public static string Of(BackupChainBreakReason reason) => reason switch
    {
        BackupChainBreakReason.LogCoverage => "log-coverage",
        BackupChainBreakReason.LogFork => "log-fork",
        BackupChainBreakReason.DifferentialBase => "differential-base",
        BackupChainBreakReason.RequiredMember => "required-member",
        BackupChainBreakReason.ExternalFull => "external-full",
        BackupChainBreakReason.ExternalLog => "external-log",
        BackupChainBreakReason.ResetFork => "reset-fork",
        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };
}

public static class BackupRecoveryModels
{
    public const string Simple = "Simple";
    public const string Full = "Full";
    public const string BulkLogged = "BulkLogged";
}

public enum BackupChainAdmissionEvent
{
    SimpleRecoveryModel = 1,
    FullRecoveryModel
}

public enum BackupChainAdmissionOutcome
{
    Accepted = 1,
    Replay,
    Recorded,
    Broken,
    Skipped
}

public sealed record BackupChainAdmissionResult
{
    private BackupChainAdmissionResult(BackupChainAdmissionOutcome outcome, BackupChainBreakReason? breakReason = null, BackupChainAdmissionEvent? admissionEvent = null)
    {
        Outcome = outcome;
        BreakReason = breakReason;
        Event = admissionEvent;
    }

    public BackupChainAdmissionOutcome Outcome { get; }
    public BackupChainBreakReason? BreakReason { get; }
    public BackupChainAdmissionEvent? Event { get; }

    public static BackupChainAdmissionResult Accepted() => new(BackupChainAdmissionOutcome.Accepted);
    public static BackupChainAdmissionResult Replay() => new(BackupChainAdmissionOutcome.Replay);
    public static BackupChainAdmissionResult Recorded(BackupChainAdmissionEvent admissionEvent) => new(BackupChainAdmissionOutcome.Recorded, admissionEvent: admissionEvent);
    public static BackupChainAdmissionResult Broken(BackupChainBreakReason reason) => new(BackupChainAdmissionOutcome.Broken, reason);
    public static BackupChainAdmissionResult Skipped() => new(BackupChainAdmissionOutcome.Skipped);
}

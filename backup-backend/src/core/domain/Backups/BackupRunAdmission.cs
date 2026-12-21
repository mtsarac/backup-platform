namespace BackupPlatform.Domain.Backups;

public sealed record BackupRunAdmissionFacts
{
    public string Engine { get; init; } = DatabaseEngines.MsSql;
    public string SourceDatabase { get; init; } = string.Empty;
    public bool IsSnapshot { get; init; }
    public string BackupType { get; init; } = BackupTypes.Full;
    public bool CopyOnly { get; init; }
    public bool PlanEnablesChain { get; init; }
    public bool AnotherChainJob { get; init; }
    public string? AnchorRecoveryModel { get; init; }
    public bool AgentSupportsType { get; init; } = true;
    public bool HasActiveChain { get; init; } = true;
}

public enum BackupRunAdmissionOutcome
{
    Admitted = 1,
    Refused,
    NoChainSkipped,
    AnchorLost
}

public sealed record BackupRunAdmissionDecision
{
    private BackupRunAdmissionDecision(BackupRunAdmissionOutcome outcome, string? code)
    {
        Outcome = outcome;
        Code = code;
    }

    public BackupRunAdmissionOutcome Outcome { get; }
    public string? Code { get; }
    public bool IsAdmitted => Outcome == BackupRunAdmissionOutcome.Admitted;

    public static BackupRunAdmissionDecision Admitted { get; } = new(BackupRunAdmissionOutcome.Admitted, null);
    public static BackupRunAdmissionDecision Refused(string code) => new(BackupRunAdmissionOutcome.Refused, code);
    public static BackupRunAdmissionDecision NoChainSkipped() => new(BackupRunAdmissionOutcome.NoChainSkipped, BackupOccurrenceReasons.NoActiveChain);
    public static BackupRunAdmissionDecision AnchorLost() => new(BackupRunAdmissionOutcome.AnchorLost, BackupAdmissionDenialCodes.ChainAnchorMissing);
}

public static class BackupRunAdmission
{
    public static BackupRunAdmissionDecision DecideForManualRun(BackupRunAdmissionFacts facts) => Decide(facts, scheduled: false);

    public static BackupRunAdmissionDecision DecideForScheduledOccurrence(BackupRunAdmissionFacts facts) => Decide(facts, scheduled: true);

    public static BackupRunAdmissionDecision DecideForCompletion(BackupRunAdmissionFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.BackupType != BackupTypes.Full && !facts.HasActiveChain
            ? BackupRunAdmissionDecision.AnchorLost()
            : BackupRunAdmissionDecision.Admitted;
    }

    public static bool IsChainPlan(IEnumerable<BackupPlanEntry> entries) => BackupPlan.IsChainPlan(entries);

    private static BackupRunAdmissionDecision Decide(BackupRunAdmissionFacts facts, bool scheduled)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (SourceDatabaseRefusal(facts) is { } source) return BackupRunAdmissionDecision.Refused(source);
        if (facts.PlanEnablesChain && facts.CopyOnly) return BackupRunAdmissionDecision.Refused(BackupAdmissionDenialCodes.ChainCopyOnly);
        if (facts.BackupType != BackupTypes.Full && !facts.HasActiveChain)
            return scheduled ? BackupRunAdmissionDecision.NoChainSkipped() : BackupRunAdmissionDecision.Refused(BackupAdmissionDenialCodes.ChainRequired);
        if (facts.BackupType == BackupTypes.TransactionLog && RecoveryRefusal(facts.AnchorRecoveryModel) is { } recovery)
            return BackupRunAdmissionDecision.Refused(recovery);
        if (facts.BackupType != BackupTypes.Full && !facts.AgentSupportsType) return BackupRunAdmissionDecision.Refused(BackupAdmissionDenialCodes.AgentBackupTypeUnsupported);
        if (facts.PlanEnablesChain && facts.AnotherChainJob) return BackupRunAdmissionDecision.Refused(BackupAdmissionDenialCodes.ChainJobExists);
        return BackupRunAdmissionDecision.Admitted;
    }

    private static string? SourceDatabaseRefusal(BackupRunAdmissionFacts facts)
    {
        if (facts.Engine != DatabaseEngines.MsSql || (facts.BackupType == BackupTypes.Full && !facts.PlanEnablesChain)) return null;
        var name = facts.SourceDatabase.Trim();
        if (name.Equals("master", StringComparison.OrdinalIgnoreCase)) return BackupAdmissionDenialCodes.SystemDatabaseMaster;
        if (name.Equals("tempdb", StringComparison.OrdinalIgnoreCase)) return BackupAdmissionDenialCodes.SystemDatabaseTempdb;
        if (name.Equals("model", StringComparison.OrdinalIgnoreCase)) return BackupAdmissionDenialCodes.SystemDatabaseModel;
        return facts.IsSnapshot ? BackupAdmissionDenialCodes.DatabaseSnapshot : null;
    }

    private static string? RecoveryRefusal(string? recoveryModel) =>
        recoveryModel switch
        {
            null => BackupAdmissionDenialCodes.RecoveryModelUnknown,
            var model when string.Equals(model, BackupRecoveryModels.Simple, StringComparison.OrdinalIgnoreCase) => BackupAdmissionDenialCodes.RecoveryModelSimple,
            var model when string.Equals(model, BackupRecoveryModels.Full, StringComparison.OrdinalIgnoreCase) => null,
            var model when string.Equals(model, BackupRecoveryModels.BulkLogged, StringComparison.OrdinalIgnoreCase) => null,
            _ => BackupAdmissionDenialCodes.RecoveryModelUnknown
        };
}

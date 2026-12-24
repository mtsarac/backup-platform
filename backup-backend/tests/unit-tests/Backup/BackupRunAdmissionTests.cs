using BackupPlatform.Domain.Backups;

namespace BackupPlatform.UnitTests.Backup;

public sealed class BackupRunAdmissionTests
{
    private static BackupRunAdmissionFacts Facts() => new() { SourceDatabase = "Database", HasActiveChain = true };

    [Theory]
    [InlineData("master", BackupAdmissionDenialCodes.SystemDatabaseMaster)]
    [InlineData("MASTER", BackupAdmissionDenialCodes.SystemDatabaseMaster)]
    [InlineData("tempdb", BackupAdmissionDenialCodes.SystemDatabaseTempdb)]
    [InlineData("model", BackupAdmissionDenialCodes.SystemDatabaseModel)]
    public void A_system_database_is_refused_with_its_own_reason(string database, string code)
    {
        var decision = BackupRunAdmission.DecideForManualRun(Facts() with { SourceDatabase = database, PlanEnablesChain = true });
        Assert.Equal((BackupRunAdmissionOutcome.Refused, code), (decision.Outcome, decision.Code));
    }

    [Fact]
    public void A_database_snapshot_is_refused_with_its_own_reason()
    {
        var decision = BackupRunAdmission.DecideForManualRun(Facts() with { SourceDatabase = "Database_snapshot", IsSnapshot = true, PlanEnablesChain = true });
        Assert.Equal((BackupRunAdmissionOutcome.Refused, BackupAdmissionDenialCodes.DatabaseSnapshot), (decision.Outcome, decision.Code));
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { SourceDatabase = "Database_snapshot", PlanEnablesChain = true }).IsAdmitted);
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { SourceDatabase = "master" }).IsAdmitted);
    }

    [Fact]
    public void A_non_sql_server_source_is_not_judged_by_sql_server_database_names()
    {
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { Engine = DatabaseEngines.PostgreSql, SourceDatabase = "master" }).IsAdmitted);
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { Engine = DatabaseEngines.FileSystem, SourceDatabase = "documents" }).IsAdmitted);
    }

    [Fact]
    public void A_copy_only_plan_that_enables_a_chain_is_refused()
    {
        var decision = BackupRunAdmission.DecideForManualRun(Facts() with { CopyOnly = true, PlanEnablesChain = true });
        Assert.Equal((BackupRunAdmissionOutcome.Refused, BackupAdmissionDenialCodes.ChainCopyOnly), (decision.Outcome, decision.Code));
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { CopyOnly = true }).IsAdmitted);
    }

    [Fact]
    public void A_manual_typed_run_without_a_chain_is_refused_and_a_scheduled_one_is_skipped()
    {
        var differential = Facts() with { BackupType = BackupTypes.Differential, HasActiveChain = false };
        var manual = BackupRunAdmission.DecideForManualRun(differential);
        Assert.Equal((BackupRunAdmissionOutcome.Refused, BackupAdmissionDenialCodes.ChainRequired), (manual.Outcome, manual.Code));
        var scheduled = BackupRunAdmission.DecideForScheduledOccurrence(differential);
        Assert.Equal((BackupRunAdmissionOutcome.NoChainSkipped, BackupOccurrenceReasons.NoActiveChain), (scheduled.Outcome, scheduled.Code));
    }

    [Fact]
    public void A_full_run_opens_a_chain_and_needs_none()
    {
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { HasActiveChain = false }).IsAdmitted);
        Assert.True(BackupRunAdmission.DecideForCompletion(Facts() with { HasActiveChain = false }).IsAdmitted);
    }

    [Fact]
    public void A_log_run_needs_a_recovery_model_that_allows_logs()
    {
        foreach (var model in new[] { "Simple", "simple" })
            Assert.Equal(BackupAdmissionDenialCodes.RecoveryModelSimple, BackupRunAdmission.DecideForManualRun(Facts() with { BackupType = BackupTypes.TransactionLog, AnchorRecoveryModel = model }).Code);
        Assert.Equal(BackupAdmissionDenialCodes.RecoveryModelUnknown, BackupRunAdmission.DecideForManualRun(Facts() with { BackupType = BackupTypes.TransactionLog }).Code);
        Assert.Equal(BackupAdmissionDenialCodes.RecoveryModelUnknown, BackupRunAdmission.DecideForManualRun(Facts() with { BackupType = BackupTypes.TransactionLog, AnchorRecoveryModel = "Unexpected" }).Code);
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { BackupType = BackupTypes.TransactionLog, AnchorRecoveryModel = "Full" }).IsAdmitted);
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { BackupType = BackupTypes.TransactionLog, AnchorRecoveryModel = "BulkLogged" }).IsAdmitted);
    }

    [Fact]
    public void A_run_is_refused_when_the_agent_does_not_report_the_capability()
    {
        var decision = BackupRunAdmission.DecideForManualRun(Facts() with { BackupType = BackupTypes.Differential, AgentSupportsType = false });
        Assert.Equal((BackupRunAdmissionOutcome.Refused, BackupAdmissionDenialCodes.AgentBackupTypeUnsupported), (decision.Outcome, decision.Code));
    }

    [Fact]
    public void A_second_chain_job_is_refused_only_for_a_chain_plan()
    {
        Assert.Equal(BackupAdmissionDenialCodes.ChainJobExists,
            BackupRunAdmission.DecideForManualRun(Facts() with { PlanEnablesChain = true, AnotherChainJob = true }).Code);
        Assert.True(BackupRunAdmission.DecideForManualRun(Facts() with { PlanEnablesChain = false, AnotherChainJob = true }).IsAdmitted);
    }

    [Fact]
    public void An_admitted_typed_run_that_lost_its_anchor_fails_with_a_chain_reason()
    {
        var lost = BackupRunAdmission.DecideForCompletion(Facts() with { BackupType = BackupTypes.TransactionLog, HasActiveChain = false });
        Assert.Equal((BackupRunAdmissionOutcome.AnchorLost, BackupAdmissionDenialCodes.ChainAnchorMissing), (lost.Outcome, lost.Code));
        Assert.True(BackupRunAdmission.DecideForCompletion(Facts() with { BackupType = BackupTypes.Differential }).IsAdmitted);
    }
}

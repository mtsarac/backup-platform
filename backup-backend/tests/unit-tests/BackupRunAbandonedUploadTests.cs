using BackupPlatform.Domain.Backups;
using static BackupPlatform.UnitTests.BackupRunTestSupport;

namespace BackupPlatform.UnitTests;

/// <summary>A central upload the agent stopped sending is discarded by recovery; nobody cancelled the run, so it must not read as cancelled.</summary>
public sealed class BackupRunAbandonedUploadTests
{
    private static readonly DateTimeOffset Later = Now.AddHours(7);

    [Fact]
    public void A_running_attempt_whose_agent_went_silent_ends_as_agent_lost_without_a_retry()
    {
        var run = NewRun();
        Begin(run, Now);

        Assert.True(run.AbandonUpload(Later));

        AssertAgentLost(run);
    }

    [Fact]
    public void A_resumed_attempt_still_waiting_for_its_agent_ends_as_agent_lost()
    {
        var run = NewRun();
        run.Pause(Begin(run, Now), Now.AddSeconds(30), TransferPauseReason.PausedByNetworkError);
        Assert.True(run.ResumeAfterNetworkPause(Now.AddMinutes(5)));
        Assert.Equal(BackupStatus.Pending, run.Status);

        Assert.True(run.AbandonUpload(Later));

        AssertAgentLost(run);
    }

    [Fact]
    public void A_paused_attempt_ends_as_agent_lost()
    {
        var run = NewRun();
        run.Pause(Begin(run, Now), Now.AddSeconds(30), TransferPauseReason.Operator);

        Assert.True(run.AbandonUpload(Later));

        AssertAgentLost(run);
    }

    [Fact]
    public void A_scheduled_retry_is_withdrawn_and_the_run_keeps_its_last_failure()
    {
        var run = NewRun();
        Fail(run, BackupFailureCodes.StorageUnavailable, Now);
        Assert.Equal(BackupStatus.RetryPending, run.Status);

        Assert.True(run.AbandonUpload(Later));

        Assert.Equal(BackupStatus.Failed, run.Status);
        Assert.Equal(BackupFailureCodes.StorageUnavailable, run.TerminalReason);
        Assert.Equal(BackupRetryState.NotRetryable, run.RetryState);
        Assert.Null(run.NextAttemptAt);
    }

    [Fact]
    public void A_finished_run_is_left_alone()
    {
        var run = NewRun();
        Succeed(run, Begin(run, Now), Now);

        Assert.False(run.AbandonUpload(Later));
        Assert.Equal(BackupStatus.Succeeded, run.Status);
    }

    private static void AssertAgentLost(BackupRun run)
    {
        Assert.Equal(BackupStatus.AgentLost, run.Status);
        Assert.Equal(BackupFailureCodes.AgentLost, run.TerminalReason);
        Assert.Equal(BackupRetryState.NotRetryable, run.RetryState);
        Assert.Null(run.CancellationRequestedAt);
        Assert.Equal(BackupStatus.AgentLost, run.CurrentAttempt.Status);
        Assert.Equal(Later, run.CompletedAt);
    }
}

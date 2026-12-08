using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using Npgsql;
using static BackupPlatform.IntegrationTests.Scheduling.ScheduleKit;

namespace BackupPlatform.IntegrationTests.Scheduling;

public sealed class ScheduleAuditFindingsTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private readonly ScheduleKit _kit = new(fixture);

    private async Task RequestDeletionAsync(StoreAgent agent)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("UPDATE tenants SET \"DeletionRequestedAt\" = @at WHERE \"Id\" = @tenant", connection);
        command.Parameters.AddWithValue("at", H(1, 10));
        command.Parameters.AddWithValue("tenant", agent.TenantId.Value);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task AScheduleOfATenantWhoseDeletionWasRequestedNeverCreatesARun()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        await _kit.SeenAsync(agent, H(1, 19));
        var job = await _kit.AddJobAsync(agent);
        await RequestDeletionAsync(agent);

        var evaluation = await _kit.Store().EvaluateAsync(job.TenantId, job.Id, H(1, 20), default);

        Assert.Null(evaluation.CreatedRunId);
        Assert.Empty(await _kit.RunsOfAsync(job));
        var due = await _kit.Store().FindDueJobsAsync(H(1, 20), 10, default);
        Assert.DoesNotContain(due, reference => reference.JobId == job.Id);
        Assert.DoesNotContain(await _kit.Store().ListScheduledJobsAsync(default), scheduled => scheduled.Id == job.Id);
    }

    [Fact]
    public async Task JobsWhoseAgentIsAwayNeverUseUpTheSweepBatchOfJobsThatCanStart()
    {
        var away = await _kit.Runs.AddAgentAsync();
        var present = await _kit.Runs.AddAgentAsync();
        var awayJob = await _kit.AddJobAsync(away);
        var presentJob = await _kit.AddJobAsync(present);
        if (awayJob.Id.CompareTo(presentJob.Id) > 0) (away, present, awayJob, presentJob) = (present, away, presentJob, awayJob);
        await _kit.SeenAsync(present, H(1, 5));
        var service = _kit.Service(new MutableClock(H(1, 5)), options: new BackupSchedulingOptions { SweepBatchSize = 1 });

        var report = await service.SweepAsync(default);

        Assert.Equal(1, report.RunsCreated);
        Assert.Equal(H(1), Assert.Single(await _kit.RunsOfAsync(presentJob)).ScheduledOccurrence);
    }
}

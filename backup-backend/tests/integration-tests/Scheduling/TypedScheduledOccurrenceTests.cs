using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static BackupPlatform.IntegrationTests.Scheduling.ScheduleKit;

namespace BackupPlatform.IntegrationTests.Scheduling;

public sealed class TypedScheduledOccurrenceTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private readonly ScheduleKit _kit = new(fixture);

    private static async Task<BackupScheduleEvaluation> EvaluateAsync(ScheduleKit kit, BackupJob job, DateTimeOffset now) =>
        await kit.Store().EvaluateAsync(job.TenantId, job.Id, now, default);

    [Fact]
    public async Task CoincidingTypesAreAdmittedByPriorityAndEveryLoserIsAnOverlapSkip()
    {
        var agent = await TypedAgentAsync();
        await _kit.SeenAsync(agent, H(1, 5));
        var job = await _kit.AddPlanJobAsync(agent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, from: H(0, 30))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, from: H(0, 30))),
            BackupPlanEntry.Create(BackupTypes.TransactionLog, Entry(true, from: H(0, 30)))
        ]);

        var evaluation = await EvaluateAsync(_kit, job, H(1, 5));

        var run = await _kit.RunAsync(job, evaluation.CreatedRunId!.Value);
        Assert.Equal(BackupTypes.Full, run.BackupType);
        var occurrences = await _kit.OccurrencesAsync(job);
        Assert.Equal(3, occurrences.Count);
        Assert.All(occurrences, occurrence => Assert.Equal(H(1), occurrence.ScheduledAt));
        Assert.Equal((BackupOccurrenceOutcome.RunCreated, run.Id), (OfType(occurrences, BackupTypes.Full).Outcome, OfType(occurrences, BackupTypes.Full).RunId));
        Assert.All(occurrences.Where(occurrence => occurrence.BackupType != BackupTypes.Full),
            occurrence => Assert.Equal((BackupOccurrenceOutcome.SkippedOverlap, run.Id), (occurrence.Outcome, occurrence.RunId)));
    }

    [Fact]
    public async Task TheOccurrenceUniquenessKeyIncludesTheBackupType()
    {
        var agent = await TypedAgentAsync();
        await _kit.SeenAsync(agent, H(1, 5));
        var job = await _kit.AddPlanJobAsync(agent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, from: H(0, 30))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, from: H(0, 30)))
        ]);
        await EvaluateAsync(_kit, job, H(1, 5));

        await using var context = fixture.CreatePlatformContext();
        context.BackupScheduleOccurrences.Add(new BackupScheduleOccurrence(Guid.NewGuid(), job.TenantId, job.Id, BackupTypes.Differential,
            H(1), BackupOccurrenceOutcome.MissedGraceExpired, BackupOccurrenceReasons.GraceElapsed, null, H(2)));
        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)duplicate.InnerException!).SqlState);
    }

    [Fact]
    public async Task DifferentialOutranksLogWhenTheFullIsNotDue()
    {
        var agent = await TypedAgentAsync();
        await _kit.SeenAsync(agent, H(1, 5));
        var job = await _kit.AddPlanJobAsync(agent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, from: H(2))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, from: H(0, 30))),
            BackupPlanEntry.Create(BackupTypes.TransactionLog, Entry(true, from: H(0, 30)))
        ]);
        await AddActiveChainAsync(agent, job);

        var evaluation = await EvaluateAsync(_kit, job, H(1, 5));

        var run = await _kit.RunAsync(job, evaluation.CreatedRunId!.Value);
        Assert.Equal(BackupTypes.Differential, run.BackupType);
        var occurrences = await _kit.OccurrencesAsync(job);
        var log = Assert.Single(occurrences, occurrence => occurrence.BackupType == BackupTypes.TransactionLog);
        Assert.Equal((BackupOccurrenceOutcome.SkippedOverlap, run.Id), (log.Outcome, log.RunId));
    }

    [Fact]
    public async Task EachTypeUsesItsOwnGraceAndAMissOutsideItIsRecordedWithItsType()
    {
        var agent = await TypedAgentAsync();
        await _kit.SeenAsync(agent, H(1, 5));
        var job = await _kit.AddPlanJobAsync(agent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, from: H(2))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, "0 */6 * * *", grace: TimeSpan.FromMinutes(5), from: H(0).AddMinutes(-1)))
        ]);

        var evaluation = await EvaluateAsync(_kit, job, H(1, 5));

        Assert.Null(evaluation.CreatedRunId);
        var missed = Assert.Single(await _kit.OccurrencesAsync(job), occurrence => occurrence.BackupType == BackupTypes.Differential);
        Assert.Equal((H(0), BackupOccurrenceOutcome.MissedGraceExpired), (missed.ScheduledAt, missed.Outcome));
    }

    [Fact]
    public async Task ADisabledEntryFiresNothingWhileAnEnabledEntryStillFires()
    {
        var agent = await TypedAgentAsync();
        await _kit.SeenAsync(agent, H(1, 5));
        var job = await _kit.AddPlanJobAsync(agent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, from: H(0, 30))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(false, "0 */6 * * *", from: H(0, 30)))
        ]);

        var evaluation = await EvaluateAsync(_kit, job, H(1, 5));

        Assert.Equal(BackupTypes.Full, (await _kit.RunAsync(job, evaluation.CreatedRunId!.Value)).BackupType);
        Assert.DoesNotContain(await _kit.OccurrencesAsync(job), occurrence => occurrence.BackupType == BackupTypes.Differential);
        Assert.Equal("0 */6 * * *", (await _kit.JobAsync(job)).Entry(BackupTypes.Differential)!.Schedule.CronExpression);
    }

    [Fact]
    public async Task AScheduledTypedOccurrenceWithoutAChainIsSkippedWithAnExplanation()
    {
        var agent = await TypedAgentAsync();
        await _kit.SeenAsync(agent, H(1, 5));
        var job = await _kit.AddPlanJobAsync(agent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, from: H(2))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, from: H(0, 30)))
        ]);

        var evaluation = await EvaluateAsync(_kit, job, H(1, 5));

        Assert.Null(evaluation.CreatedRunId);
        var skipped = Assert.Single(await _kit.OccurrencesAsync(job), occurrence => occurrence.BackupType == BackupTypes.Differential);
        Assert.Equal((BackupOccurrenceOutcome.SkippedNoChain, BackupOccurrenceReasons.NoActiveChain), (skipped.Outcome, skipped.Reason));
    }

    [Fact]
    public async Task ManyWorkersEvaluatingCoincidingTypesCreateOneOccurrencePerTypeAndOneRun()
    {
        var agent = await TypedAgentAsync();
        await _kit.SeenAsync(agent, H(1, 1));
        var job = await _kit.AddPlanJobAsync(agent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, from: H(0, 30))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, from: H(0, 30))),
            BackupPlanEntry.Create(BackupTypes.TransactionLog, Entry(true, from: H(0, 30)))
        ]);

        var results = await Task.WhenAll(Enumerable.Range(0, 14).Select(_ => Task.Run(() =>
            _kit.Store().EvaluateAsync(job.TenantId, job.Id, H(1, 1), default))));

        Assert.Single(results, result => result.CreatedRunId is not null);
        var run = Assert.Single(await _kit.RunsOfAsync(job));
        Assert.Equal(BackupTypes.Full, run.BackupType);
        var occurrences = await _kit.OccurrencesAsync(job);
        Assert.Equal(3, occurrences.Count);
        Assert.Equal((BackupOccurrenceOutcome.RunCreated, run.Id), (OfType(occurrences, BackupTypes.Full).Outcome, OfType(occurrences, BackupTypes.Full).RunId));
        Assert.All(occurrences.Where(occurrence => occurrence.BackupType != BackupTypes.Full),
            occurrence => Assert.Equal((BackupOccurrenceOutcome.SkippedOverlap, run.Id), (occurrence.Outcome, occurrence.RunId)));
    }

    [Fact]
    public async Task QueuePolicyAdmitsEachCoincidingTypeAsItsOwnRun()
    {
        var agent = await TypedAgentAsync();
        await _kit.SeenAsync(agent, H(1, 5));
        var job = await _kit.AddPlanJobAsync(agent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, from: H(0, 30))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, from: H(0, 30)))
        ], BackupOverlapPolicy.Queue);
        await AddActiveChainAsync(agent, job);

        var first = await EvaluateAsync(_kit, job, H(1, 5));
        var second = await EvaluateAsync(_kit, job, H(1, 5));

        Assert.Equal(BackupTypes.Full, (await _kit.RunAsync(job, first.CreatedRunId!.Value)).BackupType);
        Assert.Equal(BackupTypes.Differential, (await _kit.RunAsync(job, second.CreatedRunId!.Value)).BackupType);
        Assert.Equal(2, (await _kit.RunsOfAsync(job)).Count);
    }

    private static BackupScheduleOccurrence OfType(IEnumerable<BackupScheduleOccurrence> occurrences, string backupType) =>
        occurrences.Single(occurrence => occurrence.BackupType == backupType);

    private async Task<StoreAgent> TypedAgentAsync()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        await using var context = fixture.CreatePlatformContext();
        foreach (var identifier in new[] { "mssql.backup.differential", "mssql.backup.log" })
            context.AgentCapabilities.Add(new AgentCapabilityRecord(agent.AgentId, agent.TenantId, identifier, CapabilitySupport.Supported, null, "fixture", H(0)));
        await context.SaveChangesAsync();
        return agent;
    }

    private async Task AddActiveChainAsync(StoreAgent agent, BackupJob job)
    {
        await using var context = fixture.CreatePlatformContext();
        context.BackupChains.Add(new BackupChain(Guid.NewGuid(), agent.TenantId, job.Id, agent.AgentId, job.Configuration.Database,
            Guid.NewGuid(), Guid.NewGuid(), H(0)));
        await context.SaveChangesAsync();
    }
}

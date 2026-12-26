using System.Data.Common;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NpgsqlTypes;
using Xunit.Abstractions;
using static BackupPlatform.IntegrationTests.Scheduling.ScheduleKit;

namespace BackupPlatform.IntegrationTests.Scheduling;

public sealed class ScheduleDueJobsQueryTests(PostgreSqlFixture fixture, ITestOutputHelper output) : IClassFixture<PostgreSqlFixture>
{
    private readonly ScheduleKit _kit = new(fixture);

    private async Task RequestDeletionAsync(StoreAgent agent)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(fixture.ConnectionString);
        await using var command = new NpgsqlCommand("UPDATE tenants SET \"DeletionRequestedAt\" = @at WHERE \"Id\" = @tenant", connection);
        command.Parameters.AddWithValue("at", H(1, 10));
        command.Parameters.AddWithValue("tenant", agent.TenantId.Value);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private async Task<BackupJob> AddPlanJobForDatabaseAsync(StoreAgent agent, string databaseName, IReadOnlyList<BackupPlanEntry> plan)
    {
        var connection = await BackupStoreHarness.EnsureConnectionAsync(fixture, agent.TenantId, "local");
        var configuration = BackupStoreHarness.Configuration("local", BackupStorageExecutionLocation.Backend, connection.Id) with
        {
            CopyOnly = false,
            Database = databaseName
        };
        var job = new BackupJob(Guid.NewGuid(), agent.TenantId, $"Scheduled-{databaseName}", agent.AgentId, configuration, BackupStoreHarness.T0, null, BackupOverlapPolicy.Skip, plan);
        return (await _kit.Runs.Store().CreateJobAsync(job, default))!;
    }

    private async Task AddOccurrencesAsync(BackupJob job, string backupType, params DateTimeOffset[] scheduledAts)
    {
        await using var context = fixture.CreatePlatformContext();
        foreach (var scheduledAt in scheduledAts)
        {
            context.BackupScheduleOccurrences.Add(new BackupScheduleOccurrence(
                Guid.NewGuid(), job.TenantId, job.Id, backupType, scheduledAt,
                BackupOccurrenceOutcome.MissedGraceExpired, BackupOccurrenceReasons.GraceElapsed, null, scheduledAt.AddMinutes(1)));
        }
        await context.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<ScheduledJobReference>> LegacyFindDueJobsAsync(DateTimeOffset now, int limit)
    {
        await using var context = fixture.CreatePlatformContext();
        var candidates = await context.BackupJobs.AsNoTracking().Where(job => job.Enabled && job.Plan.Any(entry => entry.Schedule.Enabled)
                && !context.Tenants.Any(tenant => tenant.Id == job.TenantId && tenant.DeletionRequestedAt != null))
            .Select(job => new { job.TenantId, job.AgentId, job.Id, Plan = job.Plan }).ToListAsync();
        var jobIds = candidates.Select(candidate => candidate.Id).ToArray();
        var lasts = await context.BackupScheduleOccurrences.AsNoTracking().Where(occurrence => jobIds.Contains(occurrence.JobId))
            .GroupBy(occurrence => new { occurrence.JobId, occurrence.BackupType })
            .Select(group => new { group.Key.JobId, group.Key.BackupType, Last = group.Max(occurrence => (DateTimeOffset?)occurrence.ScheduledAt) })
            .ToListAsync();
        var lastLookup = lasts.ToDictionary(item => (item.JobId, item.BackupType), item => item.Last);
        var due = candidates.Where(candidate => candidate.Plan.Any(entry => entry.Schedule.Enabled
            && BackupScheduleEvaluator.HasDueOccurrence(entry.Schedule, lastLookup.GetValueOrDefault((candidate.Id, entry.BackupType)), now))).ToArray();
        var startable = new HashSet<Guid>();
        foreach (var candidate in due)
        {
            var active = await context.Agents.AnyAsync(agent => agent.TenantId == candidate.TenantId && agent.Id == candidate.AgentId && agent.Status == AgentStatus.Active);
            if (!active) continue;
            var lastSeen = await context.AgentConnectivity.AsNoTracking()
                .Where(record => record.TenantId == candidate.TenantId && record.AgentId == candidate.AgentId)
                .Select(record => (DateTimeOffset?)record.LastSeenAt).SingleOrDefaultAsync();
            if (AgentConnectivityEvaluator.Evaluate(lastSeen, now, new AgentConnectivityOptions().OfflineTimeout) == AgentConnectivityState.Online)
                startable.Add(candidate.Id);
        }
        return due.OrderBy(candidate => startable.Contains(candidate.Id) ? 0 : 1).ThenBy(candidate => candidate.Id)
            .Take(Math.Clamp(limit, 1, 1000))
            .Select(candidate => new ScheduledJobReference(candidate.TenantId, candidate.Id)).ToArray();
    }

    [Fact]
    public async Task FindDueJobsMatchesLegacyGroupByAcrossTypesDisabledEntriesAndJobsWithoutOccurrences()
    {
        var now = H(3, 15);
        var firstAgent = await _kit.Runs.AddAgentAsync();
        var secondAgent = await _kit.Runs.AddAgentAsync();
        var deletingAgent = await _kit.Runs.AddAgentAsync();
        await _kit.SeenAsync(firstAgent, now);
        await _kit.SeenAsync(secondAgent, now);
        await _kit.SeenAsync(deletingAgent, now);
        await RequestDeletionAsync(deletingAgent);

        var dueByDifferential = await AddPlanJobForDatabaseAsync(firstAgent, "db-due-diff",
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, "0 * * * *", from: H(0))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, "*/30 * * * *", from: H(0))),
            BackupPlanEntry.Create(BackupTypes.TransactionLog, Entry(false, "*/15 * * * *", from: H(0)))
        ]);
        await AddOccurrencesAsync(dueByDifferential, BackupTypes.Full, H(1), H(2), H(3));
        await AddOccurrencesAsync(dueByDifferential, BackupTypes.Differential, H(1, 30), H(2), H(2, 30));

        var upToDateMultiType = await AddPlanJobForDatabaseAsync(firstAgent, "db-up-to-date",
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, "0 * * * *", from: H(0))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, "0 */2 * * *", from: H(0)))
        ]);
        await AddOccurrencesAsync(upToDateMultiType, BackupTypes.Full, H(1), H(2), H(3));
        await AddOccurrencesAsync(upToDateMultiType, BackupTypes.Differential, H(0), H(2));

        var neverOccurredDue = await AddPlanJobForDatabaseAsync(firstAgent, "db-never-due",
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, "0 * * * *", from: H(0))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, "*/30 * * * *", from: H(0)))
        ]);

        var neverOccurredFuture = await _kit.AddJobAsync(firstAgent, cron: "0 * * * *", from: H(5));

        var allEntriesDisabled = await AddPlanJobForDatabaseAsync(firstAgent, "db-all-disabled",
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(false, "0 * * * *", from: H(0))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(false, "*/30 * * * *", from: H(0)))
        ]);
        await AddOccurrencesAsync(allEntriesDisabled, BackupTypes.Full, H(1));

        var disabledJob = await _kit.AddJobAsync(firstAgent, cron: "0 * * * *", from: H(0));
        await _kit.DisableAsync(disabledJob);

        var overdueOnlyOnDisabledEntry = await AddPlanJobForDatabaseAsync(firstAgent, "db-disabled-overdue",
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(false, "0 * * * *", from: H(0))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, "0 * * * *", from: H(0)))
        ]);
        await AddOccurrencesAsync(overdueOnlyOnDisabledEntry, BackupTypes.Full, H(1));
        await AddOccurrencesAsync(overdueOnlyOnDisabledEntry, BackupTypes.Differential, H(2), H(3));

        var secondTenantDue = await _kit.AddJobAsync(secondAgent, cron: "0 * * * *", from: H(0));
        await AddOccurrencesAsync(secondTenantDue, BackupTypes.Full, H(1), H(2));

        var deletingTenantJob = await _kit.AddJobAsync(deletingAgent, cron: "0 * * * *", from: H(0));

        var seededJobIds = new HashSet<Guid>
        {
            dueByDifferential.Id, upToDateMultiType.Id, neverOccurredDue.Id, neverOccurredFuture.Id,
            allEntriesDisabled.Id, disabledJob.Id, overdueOnlyOnDisabledEntry.Id, secondTenantDue.Id, deletingTenantJob.Id
        };

        var actual = await _kit.Store().FindDueJobsAsync(now, 1000, default);
        var legacy = await LegacyFindDueJobsAsync(now, 1000);

        Assert.Equal(legacy, actual);
        var actualSeeded = actual.Where(reference => seededJobIds.Contains(reference.JobId)).Select(reference => reference.JobId).OrderBy(id => id).ToArray();
        var expectedSeeded = new[] { dueByDifferential.Id, neverOccurredDue.Id, secondTenantDue.Id }.OrderBy(id => id).ToArray();
        Assert.Equal(expectedSeeded, actualSeeded);
    }

    [Fact]
    public async Task FindDueJobsUsesUniqueOccurrenceIndexInSingleQuery()
    {
        var firstAgent = await _kit.Runs.AddAgentAsync();
        var secondAgent = await _kit.Runs.AddAgentAsync();
        var firstJob = await _kit.AddPlanJobAsync(firstAgent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, "0 * * * *", from: H(0))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, "*/30 * * * *", from: H(0)))
        ]);
        var secondJob = await _kit.AddPlanJobAsync(secondAgent,
        [
            BackupPlanEntry.Create(BackupTypes.Full, Entry(true, "0 * * * *", from: H(0))),
            BackupPlanEntry.Create(BackupTypes.Differential, Entry(true, "*/30 * * * *", from: H(0)))
        ]);

        await fixture.ExecuteAsync($$"""
            INSERT INTO backup_schedule_occurrences ("Id", "TenantId", "JobId", "BackupType", "ScheduledAt", "Outcome", "Reason", "DecidedAt")
            SELECT gen_random_uuid(), seed.tenant, seed.job, seed.backup_type,
                   timestamptz '2026-01-01T00:00:00Z' + (entry || ' minutes')::interval,
                   'MissedGraceExpired', 'grace_elapsed',
                   timestamptz '2026-01-01T00:01:00Z' + (entry || ' minutes')::interval
            FROM generate_series(1, 2500) entry
            CROSS JOIN (VALUES
                ('{{firstJob.TenantId.Value}}'::uuid, '{{firstJob.Id}}'::uuid, 'Full'),
                ('{{firstJob.TenantId.Value}}'::uuid, '{{firstJob.Id}}'::uuid, 'Differential'),
                ('{{secondJob.TenantId.Value}}'::uuid, '{{secondJob.Id}}'::uuid, 'Full'),
                ('{{secondJob.TenantId.Value}}'::uuid, '{{secondJob.Id}}'::uuid, 'Differential')
            ) seed(tenant, job, backup_type);
            ANALYZE backup_jobs;
            ANALYZE backup_plan_entries;
            ANALYZE backup_schedule_occurrences;
            """);

        var recorder = new SqlRecorder();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(fixture.ConnectionString).AddInterceptors(recorder).Options;
        var store = new PostgreSqlBackupSchedulePlatformStore(options, AdmitAllBackupAdmission.Instance);

        await store.FindDueJobsAsync(H(3, 15), 100, default);

        var occurrenceQueries = recorder.Commands
            .Where(command => command.Text.Contains("backup_schedule_occurrences", StringComparison.Ordinal))
            .ToArray();
        var query = Assert.Single(occurrenceQueries);

        await using var connection = await RuntimeSession.OpenPlatformAsync(fixture.ConnectionString);
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS, COSTS OFF) " + query.Text, connection, transaction);
        foreach (var parameter in query.Parameters)
            command.Parameters.Add(new NpgsqlParameter(parameter.Name, parameter.Type) { Value = parameter.Value ?? DBNull.Value });
        var lines = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        }
        await transaction.RollbackAsync();
        var plan = string.Join(Environment.NewLine, lines);
        output.WriteLine($"FindDueJobsAsync SQL:{Environment.NewLine}{query.Text}{Environment.NewLine}Plan:{Environment.NewLine}{plan}");

        Assert.DoesNotContain("GROUP BY", query.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IX_backup_schedule_occurrences_TenantId_JobId_BackupType_Sched~", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan on backup_schedule_occurrences", plan, StringComparison.Ordinal);
    }

    private sealed class SqlRecorder : DbCommandInterceptor
    {
        public List<(string Text, List<(string Name, NpgsqlDbType Type, object? Value)> Parameters)> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add((command.CommandText, command.Parameters.Cast<DbParameter>()
                .Select(parameter => (parameter.ParameterName, ((NpgsqlParameter)parameter).NpgsqlDbType, parameter.Value)).ToList()));
            return ValueTask.FromResult(result);
        }
    }
}

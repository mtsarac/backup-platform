using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Domain.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Completion = BackupPlatform.Application.Backups.BackupCompletion;
using WireChain = BackupPlatform.Contracts.Backups.BackupChainMetadata;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupChainPersistenceTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly decimal ExactLsn = 123456789012345678901234m;
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    [Fact]
    public async Task A_conventional_full_opens_one_active_anchor_visible_on_the_job_detail()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await harness.StartRunAsync(store, job, "chain-anchor", T0);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, T0))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, T0);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(T0.AddMinutes(1), Chain(T0.AddMinutes(1))), T0.AddMinutes(1));

        await using var context = fixture.CreatePlatformContext();
        var chain = Assert.Single(await context.BackupChains.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        Assert.Equal(job.Id, chain.JobId);
        Assert.Equal(Family, chain.DatabaseFamilyId);
        Assert.Equal(T0.AddMinutes(1), chain.CreatedAt);
        Assert.Equal(T0.AddMinutes(1), chain.LastMemberAt);
        Assert.Null(chain.ClosedAt);
        var artifact = await context.BackupArtifacts.SingleAsync(item => item.AttemptId == claim.Attempt.Id);
        Assert.Equal(artifact.Id, chain.AnchorArtifactId);
        Assert.Equal(chain.Id, artifact.ChainId);

        var detail = await new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId))
            .GetJobAsync(agent.TenantId, job.Id, T0.AddMinutes(2), default);
        Assert.NotNull(detail);
        Assert.NotNull(detail.Chain);
        Assert.Equal(chain.Id, detail.Chain.Id);
        Assert.Equal("Active", detail.Chain.AdmissionState);
        Assert.Equal(T0.AddMinutes(1), detail.Chain.CreatedAt);
        Assert.Equal(T0.AddMinutes(1), detail.Chain.LastMemberAt);
        Assert.Null(detail.Chain.ClosedAt);
    }

    [Fact]
    public async Task Losing_the_only_replica_of_the_full_breaks_the_chain_and_health_until_a_new_full()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "anchor-to-lose", T0);
        await CompleteLogAsync(harness, store, agent, job, "log-after-anchor", T0.AddMinutes(10),
            Chain(T0.AddMinutes(11), type: BackupTypes.TransactionLog, first: ExactLsn + 5, last: ExactLsn + 20));
        var initial = await HealthAsync(agent.TenantId, job.Id, T0.AddMinutes(12));
        Assert.Equal(BackupHealthState.Healthy, initial.State);

        Guid replicaId;
        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
            replicaId = await context.BackupReplicas.Where(item => item.ArtifactId == chain.AnchorArtifactId)
                .Select(item => item.Id).SingleAsync();
        }
        await new PostgreSqlReplicaMissingReporter(fixture.Options).ReportMissingAsync(agent.TenantId, replicaId, default);

        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
            Assert.Equal(BackupChainAdmissionState.Broken, chain.AdmissionState);
            Assert.Equal("required-member", chain.BrokenReason);
        }
        var broken = await HealthAsync(agent.TenantId, job.Id, T0.AddMinutes(12));
        Assert.Equal(BackupHealthState.Degraded, broken.State);
        Assert.InRange(broken.Score, 50, 60);
        Assert.Equal("chain_broken", broken.Factors.Freshness.Reason);

        await CompleteFullAsync(harness, store, agent, job, "rebuilt-anchor", T0.AddMinutes(20));
        Assert.Equal(BackupHealthState.Healthy, (await HealthAsync(agent.TenantId, job.Id, T0.AddMinutes(21))).State);
    }

    [Fact]
    public async Task A_case_different_database_name_still_finds_the_active_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, "database");
        await CompleteFullAsync(harness, store, agent, job, "case-anchor", T0);
        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
            Assert.Equal("Database", chain.DatabaseName);
            chain.Break(BackupChainBreakReason.LogCoverage, T0.AddHours(1));
            await context.SaveChangesAsync();
        }

        var health = await HealthAsync(agent.TenantId, job.Id, T0.AddHours(1));
        Assert.Equal(BackupHealthState.Degraded, health.State);
        Assert.Equal("chain_broken", health.Factors.Freshness.Reason);
    }

    [Fact]
    public async Task An_external_full_refuses_only_the_differential_and_keeps_the_chain_active()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "external-anchor", T0);
        var at = T0.AddHours(1);
        var foreign = Chain(at.AddMinutes(1), type: BackupTypes.Differential) with { DifferentialBaseLsn = ExactLsn - 99 };
        var differential = await StartDifferentialAsync(store, agent, job, "external-diff", at);
        await BackupStoreHarness.CompleteAsync(store, differential, Success(at.AddMinutes(1), foreign), at.AddMinutes(1));
        Assert.Equal(BackupFailureCodes.ChainAnchorMissing, (await store.GetRunAsync(job.TenantId, differential.Run.Id, default))!.TerminalReason);
        await CompleteLogAsync(harness, store, agent, job, "external-log", at.AddMinutes(2),
            Chain(at.AddMinutes(3), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        Assert.Null(chain.BrokenReason);
        Assert.Equal(2, await context.BackupArtifacts.CountAsync(item => item.TenantId == agent.TenantId && item.ChainId == chain.Id));
    }

    [Fact]
    public async Task Completing_physical_deletion_of_the_last_anchor_replica_breaks_the_active_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "deleted-anchor", T0);
        await CompleteLogAsync(harness, store, agent, job, "deleted-log", T0.AddMinutes(10),
            Chain(T0.AddMinutes(11), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var due = T0.AddHours(2);
        Guid replicaId;
        var token = Guid.NewGuid();
        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
            replicaId = await context.BackupReplicas.Where(item => item.ArtifactId == chain.AnchorArtifactId)
                .Select(item => item.Id).SingleAsync();
            var replica = await context.BackupReplicas.SingleAsync(item => item.Id == replicaId);
            replica.RequestDelete(due, BackupDeleteReason.Manual, TimeSpan.Zero, null);
            Assert.True(replica.BeginDelete(token, "test", due, TimeSpan.FromMinutes(10)));
            await context.SaveChangesAsync();
        }

        var retention = new PostgreSqlBackupRetentionPlatformStore(fixture.Options, DelegateProbe.AllStored, clock: CallerRetentionClock.Instance);
        Assert.True(await retention.CompleteDeletionAsync(replicaId, token, due, default));
        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
            Assert.Equal(BackupChainAdmissionState.Broken, chain.AdmissionState);
        }

        var health = await HealthAsync(agent.TenantId, job.Id, due);
        Assert.Equal(BackupHealthState.Degraded, health.State);
        Assert.Equal("chain_broken", health.Factors.Freshness.Reason);
    }
    [Fact]
    public async Task Deleting_a_differential_keeps_the_active_chain_and_accepts_the_next_log()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "diff-delete-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteDifferentialAsync(harness, store, agent, job, "diff-to-delete", at, Chain(at.AddMinutes(1), type: BackupTypes.Differential));
        var due = at.AddHours(1);
        await DeleteArtifactCopiesAsync(await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.Differential), due);

        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
            Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        }
        await CompleteLogAsync(harness, store, agent, job, "diff-delete-log", due.AddMinutes(1),
            Chain(due.AddMinutes(2), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await using var after = fixture.CreatePlatformContext();
        var active = await after.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Active, active.AdmissionState);
    }

    [Fact]
    public async Task Deleting_a_log_with_no_later_differential_breaks_the_active_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "log-delete-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "log-to-delete", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await DeleteArtifactCopiesAsync(await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.TransactionLog), at.AddHours(1));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Broken, chain.AdmissionState);
    }

    [Fact]
    public async Task Deleting_a_log_covered_by_a_later_differential_keeps_the_chain_active_until_that_differential_is_deleted()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "covered-anchor", T0);
        var first = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "covered-log", first,
            Chain(first.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var second = T0.AddHours(2);
        await CompleteDifferentialAsync(harness, store, agent, job, "covering-diff", second,
            Chain(second.AddMinutes(1), type: BackupTypes.Differential, last: ExactLsn + 30));
        await DeleteArtifactCopiesAsync(await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.TransactionLog), second.AddHours(1));
        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
            Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        }
        await DeleteArtifactCopiesAsync(await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.Differential), second.AddHours(2));
        await using var after = fixture.CreatePlatformContext();
        var broken = await after.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Broken, broken.AdmissionState);
    }

    [Fact]
    public async Task Marking_a_differential_replica_missing_keeps_the_chain_active()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "missing-diff-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteDifferentialAsync(harness, store, agent, job, "missing-diff", at, Chain(at.AddMinutes(1), type: BackupTypes.Differential));
        await CompleteLogAsync(harness, store, agent, job, "missing-diff-log", at.AddMinutes(10),
            Chain(at.AddMinutes(11), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        Guid replicaId;
        await using (var context = fixture.CreatePlatformContext())
        {
            var artifact = await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.Differential);
            replicaId = await context.BackupReplicas.Where(item => item.ArtifactId == artifact)
                .Select(item => item.Id).SingleAsync();
        }
        await new PostgreSqlReplicaMissingReporter(fixture.Options).ReportMissingAsync(agent.TenantId, replicaId, default);

        await using var after = fixture.CreatePlatformContext();
        var chain = await after.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
    }
    private async Task<Guid> ArtifactIdAsync(TenantId tenantId, Guid jobId, string backupType)
    {
        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == tenantId && item.JobId == jobId);
        return await context.BackupArtifacts.Where(item => item.TenantId == tenantId && item.ChainId == chain.Id && item.BackupType == backupType)
            .OrderBy(item => item.CreatedAt).Select(item => item.Id).FirstAsync();
    }

    private async Task DeleteArtifactCopiesAsync(Guid artifactId, DateTimeOffset due)
    {
        Guid[] ids;
        var token = Guid.NewGuid();
        await using (var context = fixture.CreatePlatformContext())
        {
            ids = await context.BackupReplicas.Where(item => item.ArtifactId == artifactId && item.Status != BackupReplicaStatus.Deleted)
                .Select(item => item.Id).ToArrayAsync();
            foreach (var replica in await context.BackupReplicas.Where(item => ids.Contains(item.Id)).ToListAsync())
            {
                replica.RequestDelete(due, BackupDeleteReason.Manual, TimeSpan.Zero, null);
                Assert.True(replica.BeginDelete(token, "test", due, TimeSpan.FromMinutes(10)));
            }

            await context.SaveChangesAsync();
        }

        var retention = new PostgreSqlBackupRetentionPlatformStore(fixture.Options, DelegateProbe.AllStored, clock: CallerRetentionClock.Instance);
        foreach (var id in ids) Assert.True(await retention.CompleteDeletionAsync(id, token, due, default));
    }
    [Fact]
    public async Task Deleting_a_newest_differential_keeps_the_active_chain_and_accepts_the_next_log()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "newest-diff-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "newest-diff-log", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var second = T0.AddHours(2);
        await CompleteDifferentialAsync(harness, store, agent, job, "newest-diff", second,
            Chain(second.AddMinutes(1), type: BackupTypes.Differential, first: ExactLsn + 10, last: ExactLsn + 30));
        await DeleteArtifactCopiesAsync(await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.Differential), second.AddHours(1));
        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
            Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        }
        await CompleteLogAsync(harness, store, agent, job, "newest-diff-next-log", second.AddHours(1).AddMinutes(1),
            Chain(second.AddHours(1).AddMinutes(2), type: BackupTypes.TransactionLog, first: ExactLsn + 20, last: ExactLsn + 40));
        await using var after = fixture.CreatePlatformContext();
        var active = await after.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Active, active.AdmissionState);
    }

    [Fact]
    public async Task Marking_a_newest_differential_replica_missing_keeps_the_chain_active()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "missing-newest-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "missing-newest-log", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var second = T0.AddHours(2);
        await CompleteDifferentialAsync(harness, store, agent, job, "missing-newest-diff", second,
            Chain(second.AddMinutes(1), type: BackupTypes.Differential, first: ExactLsn + 10, last: ExactLsn + 30));
        Guid replicaId;
        await using (var context = fixture.CreatePlatformContext())
        {
            var artifact = await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.Differential);
            replicaId = await context.BackupReplicas.Where(item => item.ArtifactId == artifact)
                .Select(item => item.Id).SingleAsync();
        }
        await new PostgreSqlReplicaMissingReporter(fixture.Options).ReportMissingAsync(agent.TenantId, replicaId, default);
        await using var after = fixture.CreatePlatformContext();
        var chain = await after.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
    }

    [Fact]
    public async Task Deleting_the_only_differential_with_no_logs_keeps_the_active_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "diff-only-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteDifferentialAsync(harness, store, agent, job, "diff-only", at,
            Chain(at.AddMinutes(1), type: BackupTypes.Differential, first: ExactLsn + 10, last: ExactLsn + 30));
        await DeleteArtifactCopiesAsync(await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.Differential), at.AddHours(1));
        await using var after = fixture.CreatePlatformContext();
        var chain = await after.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
    }

    [Fact]
    public async Task A_differential_completes_on_a_healthy_anchor_even_when_a_log_copy_is_not_restorable_yet()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "hole-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "hole-log", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await using (var context = fixture.CreatePlatformContext())
        {
            var log = await ArtifactIdAsync(agent.TenantId, job.Id, BackupTypes.TransactionLog);
            var replica = await context.BackupReplicas.SingleAsync(item => item.ArtifactId == log);
            replica.RequestDelete(at.AddMinutes(5), BackupDeleteReason.Manual, TimeSpan.Zero, null);
            await context.SaveChangesAsync();
        }
        await CompleteDifferentialAsync(harness, store, agent, job, "hole-diff", at.AddMinutes(10),
            Chain(at.AddMinutes(11), type: BackupTypes.Differential));
        await using var after = fixture.CreatePlatformContext();
        var chain = await after.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
    }
    [Fact]
    public async Task An_automatic_retention_run_leaves_an_active_chain_with_a_differential_plan_active()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent,
            policy: new BackupRetentionPolicy { Enabled = true, KeepFor = TimeSpan.FromHours(2), DeleteGracePeriod = TimeSpan.FromMinutes(1) });
        await CompleteFullAsync(harness, store, agent, job, "retention-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteDifferentialAsync(harness, store, agent, job, "retention-diff", at, Chain(at.AddMinutes(1), type: BackupTypes.Differential));
        await CompleteLogAsync(harness, store, agent, job, "retention-log", at.AddMinutes(10),
            Chain(at.AddMinutes(11), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var due = T0.AddHours(4);
        var service = new BackupRetentionService(new RetentionStoreFacade(fixture.Options), new TestStorageResolver(), new BackupRetentionOptions(),
            new BackupNodeIdentity("retention"), new MutableClock(due), new OpenWorkspaceGate(), NullLogger<BackupRetentionService>.Instance);
        await service.RunCycleAsync(default);

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
    }
    private async Task<BackupJobHealth> HealthAsync(TenantId tenantId, Guid jobId, DateTimeOffset now)
    {
        var store = new PostgreSqlBackupHealthStore(fixture.Options, new MutableTenantContext(tenantId), new AgentConnectivityOptions());
        return (await new BackupHealthEvaluator(store, new MutableClock(now)).GetJobAsync(tenantId, jobId, default))!;
    }

    [Fact]
    public async Task A_second_conventional_full_opens_a_new_anchor_and_closes_the_previous_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        await CompleteFullAsync(harness, store, agent, job, "chain-first", T0);
        await CompleteFullAsync(harness, store, agent, job, "chain-second", T0.AddHours(1));

        await using var context = fixture.CreatePlatformContext();
        var chains = await context.BackupChains.Where(item => item.TenantId == agent.TenantId).OrderBy(item => item.CreatedAt).ToListAsync();
        Assert.Equal(2, chains.Count);
        Assert.Equal(BackupChainAdmissionState.Closed, chains[0].AdmissionState);
        Assert.Equal(T0.AddHours(1).AddMinutes(1), chains[0].ClosedAt);
        Assert.Equal(BackupChainAdmissionState.Active, chains[1].AdmissionState);
        Assert.Single(chains, item => item.AdmissionState == BackupChainAdmissionState.Active);
        var second = await context.BackupArtifacts.SingleAsync(item => item.ChainId == chains[1].Id);
        Assert.Equal(chains[1].AnchorArtifactId, second.Id);
    }

    [Fact]
    public async Task A_recreated_database_with_the_same_name_opens_a_new_chain_with_a_new_family()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        var otherFamily = Guid.Parse("1d5f2a55-3a08-4b17-9b0e-7c1a5e3f0c21");
        await CompleteFullAsync(harness, store, agent, job, "chain-original", T0);
        await CompleteFullAsync(harness, store, agent, job, "chain-recreated", T0.AddHours(1), Chain(T0.AddHours(1).AddMinutes(1), family: otherFamily));

        await using var context = fixture.CreatePlatformContext();
        var chains = await context.BackupChains.Where(item => item.TenantId == agent.TenantId).OrderBy(item => item.CreatedAt).ToListAsync();
        Assert.Equal(2, chains.Count);
        Assert.Equal(Family, chains[0].DatabaseFamilyId);
        Assert.Equal(otherFamily, chains[1].DatabaseFamilyId);
        Assert.Equal(BackupChainAdmissionState.Closed, chains[0].AdmissionState);
        Assert.Equal(BackupChainAdmissionState.Active, chains[1].AdmissionState);
    }

    [Fact]
    public async Task A_copy_only_full_publishes_no_anchor_and_no_member()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        await CompleteFullAsync(harness, store, agent, job, "chain-copy-only", T0, Chain(T0.AddMinutes(1), copyOnly: true));

        await using var context = fixture.CreatePlatformContext();
        Assert.Empty(await context.BackupChains.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Null((await context.BackupArtifacts.SingleAsync(item => item.TenantId == agent.TenantId)).ChainId);
    }

    [Fact]
    public async Task A_duplicate_completion_creates_no_second_member_and_no_second_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        var run = await harness.StartRunAsync(store, job, "chain-duplicate", T0);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, T0))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, T0);
        var completion = Success(T0.AddMinutes(1), Chain(T0.AddMinutes(1)));
        await BackupStoreHarness.CompleteAsync(store, claim, completion, T0.AddMinutes(1));
        await BackupStoreHarness.CompleteAsync(store, claim, completion, T0.AddMinutes(1));

        await using var context = fixture.CreatePlatformContext();
        Assert.Single(await context.BackupChains.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Single(await context.BackupArtifacts.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Equal(BackupStatus.Succeeded, (await store.GetRunAsync(agent.TenantId, run.Id, default))!.Status);
    }

    [Fact]
    public async Task A_failed_upload_or_verification_publishes_no_member_and_fails_the_run()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        var run = await harness.StartRunAsync(store, job, "chain-failed", T0);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, T0))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, T0);
        await BackupStoreHarness.CompleteAsync(store, claim, new Completion("Failed", "VerificationFailed", null), T0.AddMinutes(1));

        await using var context = fixture.CreatePlatformContext();
        Assert.Empty(await context.BackupChains.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Empty(await context.BackupArtifacts.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Equal(BackupStatus.Failed, (await store.GetRunAsync(agent.TenantId, run.Id, default))!.Status);
    }

    [Fact]
    public async Task An_engine_success_with_a_failed_upload_keeps_the_artifact_out_of_every_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        var run = await harness.StartRunAsync(store, job, "chain-failed-upload", T0);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, T0))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, T0);
        var at = T0.AddMinutes(1);
        var completion = new Completion("Failed", "VerificationFailed", new BackupArtifactResult(100, BackupStoreHarness.SourceHash,
            BackupStoreHarness.ArtifactHash, "sha256", at, "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
            [new BackupReplicaResult("local", "default", "tenant/job/run/attempt/backup.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Failed", "None", at, null)],
            ChainMetadata: Chain(at)));
        await BackupStoreHarness.CompleteAsync(store, claim, completion, at);

        await using var context = fixture.CreatePlatformContext();
        Assert.Empty(await context.BackupChains.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Null((await context.BackupArtifacts.SingleAsync(item => item.TenantId == agent.TenantId)).ChainId);
        Assert.Equal(BackupStatus.Failed, (await store.GetRunAsync(agent.TenantId, run.Id, default))!.Status);
    }

    [Fact]
    public async Task Chain_and_artifact_rows_are_tenant_scoped_and_a_cross_tenant_read_is_denied()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        await CompleteFullAsync(harness, store, agent, job, "chain-tenant", T0);

        Guid chainId;
        await using (var owner = fixture.CreatePlatformContext())
        {
            chainId = (await owner.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId)).Id;
        }

        await using var other = fixture.CreateContext(TenantId.New());
        Assert.Empty(await other.BackupChains.ToListAsync());
        Assert.Null(await other.BackupChains.SingleOrDefaultAsync(item => item.Id == chainId));
        Assert.Empty(await other.BackupArtifacts.ToListAsync());
    }

    [Theory]
    [InlineData(DatabaseEngines.PostgreSql)]
    [InlineData(DatabaseEngines.FileSystem)]
    public async Task A_full_backup_for_a_postgresql_or_file_source_creates_no_chain(string engine)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        if (engine == DatabaseEngines.FileSystem)
        {
            await using var capabilities = fixture.CreatePlatformContext();
            capabilities.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                "file-system.backup.full", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            await capabilities.SaveChangesAsync();
        }
        var connection = await BackupStoreHarness.EnsureConnectionAsync(fixture, agent.TenantId, "local");
        var configuration = new BackupConfiguration(engine, engine == DatabaseEngines.FileSystem ? "documents" : "app",
            "localhost", null, engine != DatabaseEngines.PostgreSql, engine == DatabaseEngines.PostgreSql ? "credential" : null,
            true, false, "default", "", engine == DatabaseEngines.FileSystem, "Preferred", "Preferred")
        {
            Destinations = [new BackupDestination("local", connection.Id, true) { StorageExecutionLocation = BackupStorageExecutionLocation.Backend }],
            Files = engine == DatabaseEngines.FileSystem ? new FileBackupPolicy() : null
        };
        var job = (await store.CreateJobAsync(new BackupJob(Guid.NewGuid(), agent.TenantId, "Source", agent.AgentId, configuration, T0), default))!;
        await CompleteFullAsync(harness, store, agent, job, "chain-engine", T0);

        await using var context = fixture.CreatePlatformContext();
        Assert.Empty(await context.BackupChains.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Single(await context.BackupArtifacts.Where(item => item.TenantId == agent.TenantId).ToListAsync());
    }

    [Fact]
    public async Task An_lsn_round_trips_exactly_and_the_structured_fields_are_queryable_beside_the_source_metadata()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        const string sourceMetadata = "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\",\"Display\":\"Nightly\"}";
        var chain = Chain(T0.AddMinutes(1));
        await CompleteFullAsync(harness, store, agent, job, "chain-lsn", T0, chain, sourceMetadata);

        Assert.NotEqual(ExactLsn, (decimal)(double)ExactLsn);
        Assert.True(9m < 10m);
        Assert.True(string.CompareOrdinal("10", "9") < 0);

        await using var context = fixture.CreatePlatformContext();
        var artifact = await context.BackupArtifacts.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(ExactLsn, artifact.FirstLsn);
        Assert.Equal(ExactLsn + 10, artifact.LastLsn);
        Assert.Equal(ExactLsn - 1, artifact.AnchorBaseLsn);
        Assert.Equal(Family, artifact.DatabaseFamilyId);
        Assert.Equal(Fork, artifact.RecoveryForkId);
        Assert.Equal(sourceMetadata, artifact.SourceMetadataJson);
        Assert.NotNull(await context.BackupArtifacts.SingleOrDefaultAsync(item =>
            item.TenantId == agent.TenantId && item.FirstLsn <= ExactLsn && item.LastLsn >= ExactLsn));
    }

    [Fact]
    public async Task A_break_is_stored_with_its_reason_and_the_earlier_member_stays_restorable()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        await CompleteFullAsync(harness, store, agent, job, "chain-break", T0);

        Guid chainId;
        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
            chain.Break(BackupChainBreakReason.ExternalFull, T0.AddHours(1));
            await context.SaveChangesAsync();
            chainId = chain.Id;
        }

        await using var reloaded = fixture.CreatePlatformContext();
        var broken = await reloaded.BackupChains.SingleAsync(item => item.Id == chainId);
        Assert.Equal(BackupChainAdmissionState.Broken, broken.AdmissionState);
        Assert.Equal("external-full", broken.BrokenReason);
        Assert.Equal(T0.AddHours(1), broken.ClosedAt);
        Assert.Single(await reloaded.BackupArtifacts.Where(item => item.ChainId == chainId).ToListAsync());
    }

    [Fact]
    public async Task A_simple_switch_records_no_break_and_a_closed_chain_accepts_no_member()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await harness.AddJobAsync(agent);
        await CompleteFullAsync(harness, store, agent, job, "chain-simple", T0);

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        var observed = chain.ObserveRecoveryModel("Simple");
        Assert.Equal(BackupChainAdmissionOutcome.Recorded, observed.Outcome);
        Assert.Equal(BackupChainAdmissionEvent.SimpleRecoveryModel, observed.Event);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        Assert.Null(chain.BrokenReason);

        chain.Close(T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() => chain.RecordMember(T0.AddHours(1)));
        await context.SaveChangesAsync();

        var closed = await context.BackupChains.AsNoTracking().SingleAsync(item => item.Id == chain.Id);
        Assert.Equal(BackupChainAdmissionState.Closed, closed.AdmissionState);
        Assert.Null(closed.BrokenReason);
    }

    [Fact]
    public async Task Two_differentials_off_the_same_full_both_join_the_active_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "differential-anchor", T0);
        var first = T0.AddHours(1);
        var second = T0.AddHours(2);
        await CompleteDifferentialAsync(harness, store, agent, job, "differential-one", first, Chain(first.AddMinutes(1), type: BackupTypes.Differential));
        await CompleteDifferentialAsync(harness, store, agent, job, "differential-two", second, Chain(second.AddMinutes(1), type: BackupTypes.Differential));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        var artifacts = await context.BackupArtifacts.Where(item => item.TenantId == agent.TenantId).OrderBy(item => item.CreatedAt).ToListAsync();
        Assert.Equal(3, artifacts.Count);
        Assert.All(artifacts, artifact => Assert.Equal(chain.Id, artifact.ChainId));
        Assert.Equal(chain.AnchorArtifactId, artifacts.Single(artifact => artifact.BackupType == BackupTypes.Full).Id);
        Assert.Equal(2, artifacts.Count(artifact => artifact.BackupType == BackupTypes.Differential));
        Assert.Equal(second.AddMinutes(1), chain.LastMemberAt);
    }

    [Fact]
    public async Task A_duplicate_differential_completion_creates_no_second_member()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "duplicate-anchor", T0);
        var at = T0.AddHours(1);
        var claim = await StartDifferentialAsync(store, agent, job, "duplicate-differential", at);
        var completion = Success(at.AddMinutes(1), Chain(at.AddMinutes(1), type: BackupTypes.Differential));
        await BackupStoreHarness.CompleteAsync(store, claim, completion, at.AddMinutes(1));
        await BackupStoreHarness.CompleteAsync(store, claim, completion, at.AddMinutes(1));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(2, await context.BackupArtifacts.CountAsync(item => item.TenantId == agent.TenantId && item.ChainId == chain.Id));
    }

    [Theory]
    [InlineData("base")]
    [InlineData("family")]
    public async Task A_differential_whose_header_matches_no_conventional_full_is_refused(string mismatch)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "mismatch-anchor", T0);
        var at = T0.AddHours(1);
        var otherFamily = Guid.Parse("1d5f2a55-3a08-4b17-9b0e-7c1a5e3f0c21");
        var chain = Chain(at.AddMinutes(1), type: BackupTypes.Differential) with
        {
            DifferentialBaseLsn = mismatch == "base" ? ExactLsn - 99 : ExactLsn,
            DatabaseFamilyId = mismatch == "family" ? otherFamily : Family
        };
        var claim = await StartDifferentialAsync(store, agent, job, "mismatch", at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain), at.AddMinutes(1));

        var run = await store.GetRunAsync(job.TenantId, claim.Run.Id, default);
        Assert.Equal(BackupStatus.Failed, run!.Status);
        Assert.Equal(BackupFailureCodes.ChainAnchorMissing, run.TerminalReason);
        await using var context = fixture.CreatePlatformContext();
        Assert.Single(await context.BackupArtifacts.Where(item => item.TenantId == agent.TenantId).ToListAsync());
    }

    [Fact]
    public async Task A_differential_is_refused_when_the_anchor_has_no_verified_replica()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "replica-anchor", T0);
        await using (var context = fixture.CreatePlatformContext())
        {
            foreach (var replica in await context.BackupReplicas.Where(item => item.TenantId == agent.TenantId).ToListAsync())
            {
                replica.RequestDelete(T0.AddHours(1), BackupDeleteReason.Manual, TimeSpan.Zero, null);
            }

            await context.SaveChangesAsync();
        }

        var at = T0.AddHours(1);
        var claim = await StartDifferentialAsync(store, agent, job, "replica-gone", at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), Chain(at.AddMinutes(1), type: BackupTypes.Differential)), at.AddMinutes(1));

        var run = await store.GetRunAsync(job.TenantId, claim.Run.Id, default);
        Assert.Equal(BackupStatus.Failed, run!.Status);
        Assert.Equal(BackupFailureCodes.ChainAnchorMissing, run.TerminalReason);
        Assert.StartsWith("The full backup this one builds on", BackupOrchestrator.ToView(run, null).Reason);
        await using var audit = fixture.CreatePlatformContext();
        var completed = await audit.AuditEvents.SingleAsync(item => item.Action == AuditActions.BackupRunCompleted && item.TargetId == run.Id.ToString("D"));
        Assert.Contains(BackupFailureCodes.ChainAnchorMissing, completed.DetailsJson);
    }

    [Fact]
    public async Task A_log_after_a_full_joins_the_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "log-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "log-first", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        var artifacts = await context.BackupArtifacts.Where(item => item.TenantId == agent.TenantId).OrderBy(item => item.CreatedAt).ToListAsync();
        Assert.Equal(2, artifacts.Count);
        Assert.All(artifacts, artifact => Assert.Equal(chain.Id, artifact.ChainId));
        var log = artifacts.Single(artifact => artifact.BackupType == BackupTypes.TransactionLog);
        Assert.Equal(ExactLsn + 10, log.FirstLsn);
        Assert.Equal(ExactLsn + 20, log.LastLsn);
        Assert.Equal(at.AddMinutes(1), log.LastValidRestoreTime);
        Assert.False(log.HasBulkLoggedData);
        var view = BackupOrchestrator.ToView(log, null);
        Assert.Equal(at.AddMinutes(1), view.LastValidRestoreTime);
        Assert.False(view.HasBulkLoggedData);
    }

    [Fact]
    public async Task An_overlapping_log_is_replay_and_still_joins_the_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "replay-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "log-replay", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 5, last: ExactLsn + 20));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        Assert.Equal(2, await context.BackupArtifacts.CountAsync(item => item.TenantId == agent.TenantId && item.ChainId == chain.Id));
    }

    [Fact]
    public async Task A_log_with_a_gap_breaks_the_chain_with_the_log_coverage_reason()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "gap-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "log-gap", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 30, last: ExactLsn + 40));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(BackupChainAdmissionState.Broken, chain.AdmissionState);
        Assert.Equal("log-coverage", chain.BrokenReason);
        var log = await context.BackupArtifacts.SingleAsync(item => item.TenantId == agent.TenantId && item.BackupType == BackupTypes.TransactionLog);
        Assert.Null(log.ChainId);
    }

    [Fact]
    public async Task A_broken_chain_is_returned_on_the_job_detail()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "detail-gap-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "detail-log-gap", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 30, last: ExactLsn + 40));

        var detail = await new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId))
            .GetJobAsync(agent.TenantId, job.Id, at.AddMinutes(2), default);
        Assert.NotNull(detail);
        Assert.NotNull(detail.Chain);
        Assert.Equal("Broken", detail.Chain.AdmissionState);
        Assert.Equal("log-coverage", detail.Chain.BrokenReason);
    }

    [Fact]
    public async Task A_log_from_another_fork_breaks_the_chain_with_the_log_fork_reason()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "fork-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "log-fork", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20,
                fork: Guid.Parse("2b3c4d5e-6f70-4819-a2b3-c4d5e6f70819")));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(BackupChainAdmissionState.Broken, chain.AdmissionState);
        Assert.Equal("log-fork", chain.BrokenReason);
    }

    [Fact]
    public async Task A_log_spanning_a_differential_joins_the_same_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "span-anchor", T0);
        var differentialAt = T0.AddHours(1);
        await CompleteDifferentialAsync(harness, store, agent, job, "span-differential", differentialAt,
            Chain(differentialAt.AddMinutes(1), type: BackupTypes.Differential, last: ExactLsn + 50));
        var logAt = T0.AddHours(2);
        await CompleteLogAsync(harness, store, agent, job, "span-log", logAt,
            Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 40, last: ExactLsn + 60));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        Assert.Equal(3, await context.BackupArtifacts.CountAsync(item => item.TenantId == agent.TenantId && item.ChainId == chain.Id));
    }

    [Fact]
    public async Task A_log_spanning_a_full_joins_the_new_anchor()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "span-full-one", T0);
        var firstLogAt = T0.AddMinutes(30);
        await CompleteLogAsync(harness, store, agent, job, "span-full-log-one", firstLogAt,
            Chain(firstLogAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var secondFullAt = T0.AddHours(1);
        await CompleteFullAsync(harness, store, agent, job, "span-full-two", secondFullAt, Chain(secondFullAt.AddMinutes(1), last: ExactLsn + 100));
        var secondLogAt = T0.AddHours(2);
        await CompleteLogAsync(harness, store, agent, job, "span-full-log-two", secondLogAt,
            Chain(secondLogAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 50, last: ExactLsn + 120));

        await using var context = fixture.CreatePlatformContext();
        var chains = await context.BackupChains.Where(item => item.TenantId == agent.TenantId).OrderBy(item => item.CreatedAt).ToListAsync();
        Assert.Equal(2, chains.Count);
        Assert.Equal(2, await context.BackupArtifacts.CountAsync(item => item.TenantId == agent.TenantId && item.ChainId == chains[0].Id));
        Assert.Equal(2, await context.BackupArtifacts.CountAsync(item => item.TenantId == agent.TenantId && item.ChainId == chains[1].Id));
    }

    [Fact]
    public async Task A_run_view_names_its_chain_and_links_every_member_to_its_run()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "view-anchor", T0);
        var differentialAt = T0.AddHours(1);
        await CompleteDifferentialAsync(harness, store, agent, job, "view-differential", differentialAt,
            Chain(differentialAt.AddMinutes(1), type: BackupTypes.Differential, last: ExactLsn + 50));
        var firstLogAt = T0.AddHours(2);
        await CompleteLogAsync(harness, store, agent, job, "view-log-one", firstLogAt,
            Chain(firstLogAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 40, last: ExactLsn + 60));
        var secondLogAt = T0.AddHours(3);
        await CompleteLogAsync(harness, store, agent, job, "view-log-two", secondLogAt,
            Chain(secondLogAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 60, last: ExactLsn + 80));

        await using var context = fixture.CreatePlatformContext();
        var runs = await context.BackupRuns.Where(item => item.TenantId == agent.TenantId)
            .ToDictionaryAsync(item => item.IdempotencyKey, item => item.Id);
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        var ui = new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId));
        foreach (var key in new[] { "view-anchor", "view-differential", "view-log-one", "view-log-two" })
        {
            var view = await ui.GetRunAsync(agent.TenantId, runs[key], default);
            Assert.NotNull(view);
            Assert.NotNull(view.Chain);
            Assert.Equal(chain.Id, view.Chain.Id);
            Assert.Equal("Active", view.Chain.AdmissionState);
            Assert.Null(view.Chain.BrokenReason);
            Assert.Equal(new[] { BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog, BackupTypes.TransactionLog },
                view.Chain.Members.Select(member => member.BackupType));
            Assert.Equal(
                new[] { runs["view-anchor"], runs["view-differential"], runs["view-log-one"], runs["view-log-two"] },
                view.Chain.Members.Select(member => member.RunId));
            Assert.All(view.Chain.Members, member => Assert.NotNull(member.FirstLsn));
            Assert.Contains(runs[key], view.Chain.Members.Select(member => member.RunId));
        }
    }

    [Fact]
    public async Task The_anchor_run_view_shows_the_broken_chain_reason_and_the_earlier_members()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "broken-anchor", T0);
        var at = T0.AddHours(1);
        await CompleteLogAsync(harness, store, agent, job, "broken-log", at,
            Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 30, last: ExactLsn + 40));

        await using var context = fixture.CreatePlatformContext();
        var runs = await context.BackupRuns.Where(item => item.TenantId == agent.TenantId)
            .ToDictionaryAsync(item => item.IdempotencyKey, item => item.Id);
        var ui = new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId));
        Assert.Null((await ui.GetRunAsync(agent.TenantId, runs["broken-log"], default))!.Chain);
        var anchor = (await ui.GetRunAsync(agent.TenantId, runs["broken-anchor"], default))!;
        Assert.NotNull(anchor.Chain);
        Assert.Equal("Broken", anchor.Chain.AdmissionState);
        Assert.Equal("log-coverage", anchor.Chain.BrokenReason);
        Assert.Equal([runs["broken-anchor"]], anchor.Chain.Members.Select(member => member.RunId));
    }

    [Fact]
    public async Task An_independent_copy_and_a_failed_run_show_no_chain_after_a_chain_exists()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "separate-anchor", T0);
        var copyAt = T0.AddHours(1);
        await CompleteFullAsync(harness, store, agent, job, "separate-copy", copyAt,
            Chain(copyAt.AddMinutes(1), copyOnly: true));
        var failedRun = await store.StartRunAsync(job.TenantId, job.Id, "separate-failed", copyAt.AddHours(1), default, null, BackupTypes.TransactionLog);
        var failedClaim = (await BackupStoreHarness.ClaimAsync(store, agent, copyAt.AddHours(1)))!;
        await BackupStoreHarness.StartAttemptAsync(store, failedClaim, copyAt.AddHours(1));
        await BackupStoreHarness.CompleteAsync(store, failedClaim, new Completion("Failed", "SqlBackupFailed", null), copyAt.AddHours(1).AddMinutes(1));

        await using var context = fixture.CreatePlatformContext();
        var runs = await context.BackupRuns.Where(item => item.TenantId == agent.TenantId)
            .ToDictionaryAsync(item => item.IdempotencyKey, item => item.Id);
        var ui = new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId));
        Assert.Null((await ui.GetRunAsync(agent.TenantId, runs["separate-copy"], default))!.Chain);
        Assert.Null((await ui.GetRunAsync(agent.TenantId, runs["separate-failed"], default))!.Chain);
        Assert.NotNull((await ui.GetRunAsync(agent.TenantId, runs["separate-anchor"], default))!.Chain);
    }

    [Fact]
    public async Task A_log_run_fails_with_the_chain_broken_reason_when_the_chain_breaks_during_the_run()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "reason-anchor", T0);
        var at = T0.AddHours(1);
        var started = await store.StartRunAsync(job.TenantId, job.Id, "reason-log", at, default, null, BackupTypes.TransactionLog);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
            chain.Break(BackupChainBreakReason.LogCoverage, at.AddMinutes(1));
            await context.SaveChangesAsync(default);
        }
        await BackupStoreHarness.CompleteAsync(store, claim,
            Success(at.AddMinutes(1), Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 30, last: ExactLsn + 40)), at.AddMinutes(1));

        var run = (await store.GetRunAsync(job.TenantId, started.Run!.Id, default))!;
        Assert.Equal(BackupStatus.Failed, run.Status);
        Assert.Equal(BackupFailureCodes.ChainBroken, run.TerminalReason);
    }

    [Fact]
    public async Task A_run_view_with_seven_hundred_chain_members_loads_all_members()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "many-anchor", T0);

        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
            var anchorRun = await context.BackupRuns.SingleAsync(item => item.TenantId == agent.TenantId);
            var agentId = anchorRun.AgentId;
            for (var index = 0; index < 700; index++)
            {
                var at = T0.AddMinutes(index + 2);
                var bulkJob = new BackupJob(Guid.NewGuid(), agent.TenantId, $"bulk-{index}", anchorRun.AgentId, anchorRun.Configuration, at);
                var run = new BackupRun(Guid.NewGuid(), agent.TenantId, bulkJob.Id, anchorRun.AgentId, anchorRun.Configuration,
                    $"many-{index}", at, anchorRun.RetryPolicy, anchorRun.OverlapPolicy, backupType: BackupTypes.TransactionLog);
                var attempt = run.QueueFirstAttempt(Guid.NewGuid(), at);
                var artifact = new BackupArtifact(Guid.NewGuid(), agent.TenantId, attempt.Id, 100,
                    BackupStoreHarness.SourceHash, BackupStoreHarness.ArtifactHash, "sha256",
                    at, "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
                    backupType: BackupTypes.TransactionLog);
                artifact.AttachToChain(chain.Id);
                context.BackupJobs.Add(bulkJob);
                context.BackupRuns.Add(run);
                context.BackupArtifacts.Add(artifact);
            }
            await context.SaveChangesAsync(default);
        }

        await using var uiContext = fixture.CreatePlatformContext();
        var runId = await uiContext.BackupRuns.Where(item => item.TenantId == agent.TenantId && item.IdempotencyKey == "many-anchor")
            .Select(item => item.Id).SingleAsync();
        var ui = new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var view = await ui.GetRunAsync(agent.TenantId, runId, default);
        clock.Stop();
        Console.WriteLine($"Measured GetRunAsync with 701 chain members: {clock.ElapsedMilliseconds} ms");
        var warmClock = System.Diagnostics.Stopwatch.StartNew();
        await ui.GetRunAsync(agent.TenantId, runId, default);
        warmClock.Stop();
        Console.WriteLine($"Measured warm GetRunAsync with 701 chain members: {warmClock.ElapsedMilliseconds} ms");
        Assert.Equal(701, view!.Chain!.Members.Count);
    }

    [Fact]
    public async Task A_failed_log_upload_publishes_no_member_and_the_next_log_exposes_the_interval()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "lost-log-anchor", T0);
        var failedAt = T0.AddHours(1);
        var started = await store.StartRunAsync(job.TenantId, job.Id, "lost-log", failedAt, default, null, BackupTypes.TransactionLog);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, failedAt))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, failedAt);
        var failedChain = Chain(failedAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20);
        var failed = new Completion("Failed", "VerificationFailed", new BackupArtifactResult(100, BackupStoreHarness.SourceHash,
            BackupStoreHarness.ArtifactHash, "sha256", failedAt.AddMinutes(1), "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
            [new BackupReplicaResult("local", "default", "tenant/job/run/attempt/backup.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Failed", "None", failedAt.AddMinutes(1), null)],
            ChainMetadata: failedChain));
        await BackupStoreHarness.CompleteAsync(store, claim, failed, failedAt.AddMinutes(1));

        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
            Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
            var lost = await context.BackupArtifacts.SingleAsync(item => item.TenantId == agent.TenantId && item.BackupType == BackupTypes.TransactionLog);
            Assert.Null(lost.ChainId);
            Assert.Equal(BackupStatus.Failed, (await store.GetRunAsync(job.TenantId, started.Run!.Id, default))!.Status);
        }

        var nextAt = T0.AddHours(2);
        await CompleteLogAsync(harness, store, agent, job, "lost-log-next", nextAt,
            Chain(nextAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 30, last: ExactLsn + 40));

        await using var reloaded = fixture.CreatePlatformContext();
        var broken = await reloaded.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId);
        Assert.Equal(BackupChainAdmissionState.Broken, broken.AdmissionState);
        Assert.Equal("log-coverage", broken.BrokenReason);
    }

    private static async Task CompleteFullAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain? chain = null, string sourceMetadata = "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}")
    {
        await harness.StartRunAsync(store, job, key, at);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain ?? Chain(at.AddMinutes(1)), sourceMetadata), at.AddMinutes(1));
    }

    private static async Task CompleteDifferentialAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain chain)
    {
        var claim = await StartDifferentialAsync(store, agent, job, key, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain), at.AddMinutes(1));
    }

    private static async Task CompleteLogAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain chain)
    {
        var started = await store.StartRunAsync(job.TenantId, job.Id, key, at, default, null, BackupTypes.TransactionLog);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain), at.AddMinutes(1));
    }

    private static async Task<BackupClaim> StartDifferentialAsync(RunStoreFacade store, StoreAgent agent, BackupJob job, string key, DateTimeOffset at)
    {
        var started = await store.StartRunAsync(job.TenantId, job.Id, key, at, default, null, BackupTypes.Differential);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        return claim;
    }

    private async Task<BackupJob> AddChainJobAsync(BackupStoreHarness harness, StoreAgent agent, string database = "Database", BackupRetentionPolicy? policy = null)
    {
        var connection = await BackupStoreHarness.EnsureConnectionAsync(fixture, agent.TenantId, "local");
        var configuration = new BackupConfiguration(DatabaseEngines.MsSql, database, "localhost", null, true, null,
            true, false, "default", "", false, "Preferred", "Preferred")
        { Destinations = [new BackupDestination("local", connection.Id, true) { StorageExecutionLocation = BackupStorageExecutionLocation.Backend }] };
        BackupSchedule Schedule() => BackupSchedule.Create(true, "0 * * * *", "UTC", null, T0);
        var plan = new[] { BackupPlanEntry.Create(BackupTypes.Full, Schedule()), BackupPlanEntry.Create(BackupTypes.Differential, Schedule()), BackupPlanEntry.Create(BackupTypes.TransactionLog, Schedule()) };
        await using (var context = fixture.CreatePlatformContext())
        {
            context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                "mssql.backup.differential", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                "mssql.backup.log", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            await context.SaveChangesAsync();
        }

        return (await harness.Store().CreateJobAsync(new BackupJob(Guid.NewGuid(), agent.TenantId, "Chain job", agent.AgentId, configuration, T0, plan: plan, retentionPolicy: policy), default))!;
    }

    private static Completion Success(DateTimeOffset at, WireChain chain, string sourceMetadata = "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}") =>
        new("Succeeded", null, new BackupArtifactResult(100, BackupStoreHarness.SourceHash, BackupStoreHarness.ArtifactHash, "sha256", at, sourceMetadata,
            "{\"CopyOnly\":false}",
            [new BackupReplicaResult("local", "default", "tenant/job/run/attempt/backup.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)],
            ChainMetadata: chain));

    private static WireChain Chain(DateTimeOffset at, bool copyOnly = false, string? sourceMetadata = null, Guid? family = null,
        string type = BackupTypes.Full, decimal? first = null, decimal? last = null, Guid? fork = null) => new()
    {
        SourceUtcOffsetMinutes = 0,
        BackupType = type,
        FirstLsn = first ?? ExactLsn,
        LastLsn = last ?? ExactLsn + 10,
        AnchorBaseLsn = ExactLsn - 1,
        DifferentialBaseLsn = type == BackupTypes.Differential ? ExactLsn : ExactLsn - 2,
        DatabaseFamilyId = family ?? Family,
        RecoveryForkId = fork ?? Fork,
        ForkPointLsn = ExactLsn - 3,
        BackupFinishedAt = at,
        LastValidRestoreTime = at,
        RecoveryModel = "Full",
        HasBulkLoggedData = false,
        IsCopyOnly = copyOnly,
        DatabaseName = "Database"
    };
}

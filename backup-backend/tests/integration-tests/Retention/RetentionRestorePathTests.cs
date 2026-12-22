using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Restores;
using Completion = BackupPlatform.Application.Backups.BackupCompletion;
using WireChain = BackupPlatform.Contracts.Backups.BackupChainMetadata;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class RetentionRestorePathTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly decimal ExactLsn = 123456789012345678901234m;
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task Expiring_a_whole_chain_keeps_its_promised_window_restorable()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, RetentionKit.Policy(keepFor: TimeSpan.FromDays(1), grace: TimeSpan.FromHours(1)));
        await CompleteFullAsync(harness, store, agent, job, "chain-full", T0);
        await CompleteLogAsync(store, agent, job, "chain-log", T0.AddHours(1),
            Chain(T0.AddHours(1).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        var now = T0.AddDays(3);
        var before = await WindowAsync(agent.TenantId, job.Id, now);
        Assert.NotNull(before);

        await new RetentionWorld(fixture).Store().ApplyExpiredRetentionAsync(now, 1000, default);

        var after = await WindowAsync(agent.TenantId, job.Id, now);
        Assert.Equal(before!.EarliestAt, after!.EarliestAt);
        Assert.Equal(before.LatestAt, after.LatestAt);
    }

    [Fact]
    public async Task The_last_usable_replica_is_kept_while_a_redundant_one_is_removed()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, RetentionKit.Policy(keepFor: TimeSpan.FromDays(30), grace: TimeSpan.FromHours(1)));
        var at = T0;
        var run = await harness.StartRunAsync(store, job, "two-replicas", at);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), Chain(at.AddMinutes(1))), at.AddMinutes(1));
        var artifactId = await ArtifactIdAsync(harness, run.Id);

        await using (var seed = fixture.CreatePlatformContext())
        {
            var existing = await seed.BackupReplicas.SingleAsync(replica => replica.ArtifactId == artifactId);
            var connection = new StorageConnection(Guid.NewGuid(), existing.TenantId, "Alternate local", existing.StorageProvider,
                StorageOwnership.TenantManaged, "tenant", new Dictionary<string, string>(), false, at);
            seed.StorageConnections.Add(connection);
            seed.BackupReplicas.Add(new BackupReplica(Guid.NewGuid(), existing.TenantId, artifactId, existing.StorageProvider, "alternate",
                existing.Key + ".alt", existing.SizeBytes, existing.Checksum, existing.ChecksumAlgorithm, "Verified", "ReadBack", at, at,
                BackupStorageExecutionLocation.Backend, null, connection.Id));
            await seed.SaveChangesAsync();
        }
        await CompleteLogAsync(store, agent, job, "covering-log", T0.AddDays(30).AddMinutes(30),
            Chain(T0.AddDays(30).AddMinutes(31), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        await new RetentionWorld(fixture).Store().ApplyExpiredRetentionAsync(T0.AddDays(31), 1000, default);

        await using var context = fixture.CreatePlatformContext();
        var artifact = await context.BackupArtifacts.Include(row => row.Replicas).SingleAsync(row => row.Id == artifactId);
        Assert.Single(artifact.Replicas, replica => replica.Status == BackupReplicaStatus.Available);
        Assert.Single(artifact.Replicas, replica => replica.Status == BackupReplicaStatus.DeletePending);
    }

    [Fact]
    public async Task Manual_deletion_of_a_member_a_viable_path_needs_is_rejected_with_a_reason()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        var fullRun = await CompleteFullAsync(harness, store, agent, job, "needed-full", T0);
        await CompleteLogAsync(store, agent, job, "needed-log", T0.AddHours(1),
            Chain(T0.AddHours(1).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var fullId = await ArtifactIdAsync(harness, fullRun.Id);

        var result = await new RetentionWorld(fixture).Store().RequestDeleteAsync(agent.TenantId, fullId, Guid.NewGuid(), T0.AddHours(2), default);

        Assert.Equal(BackupArtifactDeleteKind.NeededByRestorePath, result.Kind);
        Assert.Equal("restore_path", result.Reason);
    }

    [Fact]
    public async Task The_job_detail_flags_a_window_that_exceeds_keep_for()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, RetentionKit.Policy(keepFor: TimeSpan.FromHours(1)));
        await CompleteFullAsync(harness, store, agent, job, "window-full", T0);
        await CompleteLogAsync(store, agent, job, "window-log", T0.AddHours(2),
            Chain(T0.AddHours(2).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        var detail = await new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId))
            .GetJobAsync(agent.TenantId, job.Id, T0.AddHours(3), default);

        Assert.NotNull(detail!.RestorableWindow);
        Assert.True(detail.RestorableWindow!.ExceedsKeepFor);
    }


    [Fact]
    public async Task A_chain_outside_the_keep_period_is_freed_after_grace()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, RetentionKit.Policy(keepFor: TimeSpan.FromDays(30), grace: TimeSpan.FromHours(1)));
        var oldFull = await CompleteFullAsync(harness, store, agent, job, "old-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var oldLog = await CompleteLogAsync(store, agent, job, "old-log", T0.AddHours(1),
            Chain(T0.AddHours(1).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var freshFull = await CompleteFullAsync(harness, store, agent, job, "fresh-full", T0.AddDays(75), Chain(T0.AddDays(75).AddMinutes(1), first: ExactLsn + 100, last: ExactLsn + 110));
        var now = T0.AddDays(90);

        await new RetentionWorld(fixture).Store().ApplyExpiredRetentionAsync(now, 1000, default);
        await ClaimAndCompleteAsync(agent.TenantId, now.AddHours(2));

        var oldIds = new[] { await ArtifactIdAsync(harness, oldFull.Id), await ArtifactIdAsync(harness, oldLog.Id) };
        var freshId = await ArtifactIdAsync(harness, freshFull.Id);
        await using var context = fixture.CreatePlatformContext();
        var oldStatuses = await context.BackupReplicas.Where(replica => oldIds.Contains(replica.ArtifactId))
            .Select(replica => replica.Status).ToListAsync();
        Assert.All(oldStatuses, status => Assert.Equal(BackupReplicaStatus.Deleted, status));
        var fresh = await context.BackupReplicas.SingleAsync(replica => replica.ArtifactId == freshId);
        Assert.Equal(BackupReplicaStatus.Available, fresh.Status);
    }

    [Fact]
    public async Task A_surplus_replica_of_a_protected_backup_is_claimed_after_grace()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, RetentionKit.Policy(keepFor: TimeSpan.FromDays(30), grace: TimeSpan.FromHours(1)));
        var full = await CompleteFullAsync(harness, store, agent, job, "protected-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var fullId = await ArtifactIdAsync(harness, full.Id);
        await using (var seed = fixture.CreatePlatformContext())
        {
            var existing = await seed.BackupReplicas.SingleAsync(replica => replica.ArtifactId == fullId);
            var connection = new StorageConnection(Guid.NewGuid(), existing.TenantId, "Alternate local", existing.StorageProvider,
                StorageOwnership.TenantManaged, "tenant", new Dictionary<string, string>(), false, T0);
            seed.StorageConnections.Add(connection);
            seed.BackupReplicas.Add(new BackupReplica(Guid.NewGuid(), existing.TenantId, fullId, existing.StorageProvider, "alternate",
                existing.Key + ".alt", existing.SizeBytes, existing.Checksum, existing.ChecksumAlgorithm, "Verified", "ReadBack", T0, T0,
                BackupStorageExecutionLocation.Backend, null, connection.Id));
            await seed.SaveChangesAsync();
        }
        await CompleteLogAsync(store, agent, job, "window-log", T0.AddDays(30).AddMinutes(30),
            Chain(T0.AddDays(30).AddMinutes(31), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var now = T0.AddDays(31);

        await new RetentionWorld(fixture).Store().ApplyExpiredRetentionAsync(now, 1000, default);
        var claims = await ClaimAndCompleteAsync(agent.TenantId, now.AddHours(2));

        Assert.Contains(claims, claim => claim.ArtifactId == fullId);
    }
    private async Task<RestorePointWindowView?> WindowAsync(TenantId tenantId, Guid jobId, DateTimeOffset now)
    {
        var service = new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(tenantId)), new FixedTime(now));
        var resolution = await service.ListAsync(tenantId, new RestorePointQuery(jobId, T0.AddDays(-1), now), default);
        return RestorePointWindow.From(resolution.Paths);
    }

    private static async Task<Guid> ArtifactIdAsync(BackupStoreHarness harness, Guid runId)
    {
        await using var context = harness.Database.CreatePlatformContext();
        return await (from artifact in context.BackupArtifacts
                      join attempt in context.BackupRunAttempts on artifact.AttemptId equals attempt.Id
                      where attempt.RunId == runId
                      select artifact.Id).SingleAsync();
    }

    private static async Task<BackupRun> CompleteFullAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain? chain = null)
    {
        var run = await harness.StartRunAsync(store, job, key, at);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain ?? Chain(at.AddMinutes(1))), at.AddMinutes(1));
        return run;
    }

    private static async Task<BackupRun> CompleteLogAsync(RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain chain)
    {
        var started = await store.StartRunAsync(job.TenantId, job.Id, key, at, default, null, BackupTypes.TransactionLog);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain), at.AddMinutes(1));
        return started.Run!;
    }

    private async Task<IReadOnlyList<RestorePointRange>> RangesAsync(TenantId tenantId, Guid jobId, DateTimeOffset now)
    {
        var service = new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(tenantId)), new FixedTime(now));
        var resolution = await service.ListAsync(tenantId, new RestorePointQuery(jobId, T0.AddDays(-1), now), default);
        return RetentionPathGuard.Merge(resolution.Paths.SelectMany(RestorePointResolver.Segments));
    }

    private async Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimAndCompleteAsync(TenantId tenantId, DateTimeOffset at)
    {
        var store = new RetentionWorld(fixture).Store();
        var claims = await store.ClaimDueDeletionsAsync("test-node", at, TimeSpan.FromMinutes(5), 500, default);
        foreach (var claim in claims)
            Assert.True(await store.CompleteDeletionAsync(claim.ReplicaId, claim.LeaseToken, at, default));
        return claims;
    }

    private async Task<BackupJob> AddChainJobAsync(BackupStoreHarness harness, StoreAgent agent, BackupRetentionPolicy? retention = null)
    {
        var connection = await BackupStoreHarness.EnsureConnectionAsync(fixture, agent.TenantId, "local");
        var configuration = new BackupConfiguration(DatabaseEngines.MsSql, "Database", "localhost", null, true, null,
            true, false, "default", "", false, "Preferred", "Preferred")
        { Destinations = [new BackupDestination("local", connection.Id, true) { StorageExecutionLocation = BackupStorageExecutionLocation.Backend }] };
        BackupSchedule Schedule() => BackupSchedule.Create(true, "0 * * * *", "UTC", null, T0);
        var plan = new[] { BackupPlanEntry.Create(BackupTypes.Full, Schedule()), BackupPlanEntry.Create(BackupTypes.TransactionLog, Schedule()) };
        await using (var context = fixture.CreatePlatformContext())
        {
            context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                "mssql.backup.log", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            await context.SaveChangesAsync();
        }

        return (await harness.Store().CreateJobAsync(new BackupJob(Guid.NewGuid(), agent.TenantId, "Chain job", agent.AgentId, configuration, T0,
            plan: plan, retentionPolicy: retention), default))!;
    }

    private static Completion Success(DateTimeOffset at, WireChain chain, IReadOnlyList<BackupReplicaResult>? replicas = null) =>
        new("Succeeded", null, new BackupArtifactResult(100, BackupStoreHarness.SourceHash, BackupStoreHarness.ArtifactHash, "sha256", at,
            "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
            replicas ?? [new BackupReplicaResult("local", "default", "tenant/job/run/attempt/backup.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)],
            ChainMetadata: chain));

    private static WireChain Chain(DateTimeOffset at, string type = BackupTypes.Full, decimal? first = null, decimal? last = null) => new()
    {
        BackupType = type,
        FirstLsn = first ?? ExactLsn,
        LastLsn = last ?? ExactLsn + 10,
        AnchorBaseLsn = ExactLsn - 1,
        DifferentialBaseLsn = type == BackupTypes.Differential ? ExactLsn : ExactLsn - 2,
        DatabaseFamilyId = Family,
        RecoveryForkId = Fork,
        ForkPointLsn = ExactLsn - 3,
        BackupFinishedAt = at,
        LastValidRestoreTime = at,
        RecoveryModel = "Full",
        HasBulkLoggedData = false,
        IsCopyOnly = false,
        DatabaseName = "Database"
    };
}

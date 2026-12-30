using System.Data.Common;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Restores;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Ftp;
using BackupPlatform.StorageProviders.Sftp;
using BackupPlatform.StorageProviders.Smb;
using Completion = BackupPlatform.Application.Backups.BackupCompletion;
using WireChain = BackupPlatform.Contracts.Backups.BackupChainMetadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_job_detail_flags_a_window_that_exceeds_keep_for_only_while_retention_is_on(bool enabled)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, RetentionKit.Policy(enabled, TimeSpan.FromHours(1)));
        await CompleteFullAsync(harness, store, agent, job, "window-full", T0);
        await CompleteLogAsync(store, agent, job, "window-log", T0.AddHours(2),
            Chain(T0.AddHours(2).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        var detail = await new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId))
            .GetJobAsync(agent.TenantId, job.Id, T0.AddHours(3), default);

        Assert.NotNull(detail!.RestorableWindow);
        Assert.Equal(enabled, detail.RestorableWindow!.ExceedsKeepFor);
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
        var now = T0.AddDays(110);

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

    private static BackupRetentionPolicy Keep(int days, bool enabled = true) => RetentionKit.Policy(enabled, TimeSpan.FromDays(days), TimeSpan.FromHours(1));

    private RetentionStoreFacade Retention(Func<BackupReplica, CancellationToken, Task<bool>>? isStored = null, BackupRetentionOptions? options = null,
        IRetentionClock? clock = null, ILogger<PostgreSqlBackupRetentionPlatformStore>? logger = null) =>
        new(fixture.Options, options, isStored is null ? null : new DelegateProbe(isStored), clock, logger);

    private sealed class AdvancingClock : IRetentionClock
    {
        private int calls;

        public DateTimeOffset Resolve(DateTimeOffset databaseNow, DateTimeOffset callerNow) => callerNow;

        public Task<DateTimeOffset> NowAsync(DateTimeOffset callerNow, CancellationToken cancellationToken) =>
            Task.FromResult(callerNow.AddMinutes(Interlocked.Increment(ref calls)));
    }

    private sealed class Warnings : ILogger<PostgreSqlBackupRetentionPlatformStore>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Messages.Add(formatter(state, exception));
        }
    }

    private sealed record Chains(BackupStoreHarness Harness, StoreAgent Agent, BackupJob Job, Guid OldId, Guid NewId);

    private async Task<Chains> SeedTwoFullsAsync(int keepDays = 1)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(keepDays));
        var old = await CompleteFullAsync(harness, store, agent, job, "old-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var newer = await CompleteFullAsync(harness, store, agent, job, "new-full", T0.AddDays(10),
            Chain(T0.AddDays(10).AddMinutes(1), first: ExactLsn + 100, last: ExactLsn + 110));
        return new Chains(harness, agent, job, await ArtifactIdAsync(harness, old.Id), await ArtifactIdAsync(harness, newer.Id));
    }

    private async Task<BackupReplica> ReplicaOfAsync(Guid artifactId)
    {
        await using var context = fixture.CreatePlatformContext();
        return await context.BackupReplicas.AsNoTracking().SingleAsync(replica => replica.ArtifactId == artifactId);
    }

    private async Task ChangeRetentionAsync(Guid jobId, BackupRetentionPolicy policy)
    {
        await using var context = fixture.CreatePlatformContext();
        (await context.BackupJobs.SingleAsync(job => job.Id == jobId)).ChangeRetention(policy);
        await context.SaveChangesAsync();
    }

    private async Task ScanAsync(DateTimeOffset now, RetentionStoreFacade? store = null) =>
        await (store ?? Retention()).ApplyExpiredRetentionAsync(now, 1000, default);

    [Fact]
    public async Task A_shortened_extended_and_switched_off_policy_is_followed_until_the_delete_starts()
    {
        var seed = await SeedTwoFullsAsync(keepDays: 30);
        var now = T0.AddDays(12);
        var later = now.AddHours(2);

        await ScanAsync(now);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);

        foreach (var withdrawn in new[] { Keep(30), Keep(1, enabled: false) })
        {
            await ChangeRetentionAsync(seed.Job.Id, Keep(1));
            await ScanAsync(now);
            Assert.Equal(BackupReplicaStatus.DeletePending, (await ReplicaOfAsync(seed.OldId)).Status);

            await ChangeRetentionAsync(seed.Job.Id, withdrawn);
            Assert.DoesNotContain(await Retention().ClaimDueDeletionsAsync("test-node", later, TimeSpan.FromMinutes(5), 500, default),
                claim => claim.ArtifactId == seed.OldId);
            Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);
        }

        await ScanAsync(now);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_anchor_that_disappears_after_marking_brings_the_old_backup_back(bool reportedMissing)
    {
        var seed = await SeedTwoFullsAsync();
        var now = T0.AddDays(12);
        await ScanAsync(now);
        var anchor = await ReplicaOfAsync(seed.NewId);
        if (reportedMissing) await new PostgreSqlReplicaMissingReporter(fixture.Options).ReportMissingAsync(seed.Agent.TenantId, anchor.Id, default);

        var claims = await Retention((replica, _) => Task.FromResult(replica.Id != anchor.Id))
            .ClaimDueDeletionsAsync("test-node", now.AddHours(2), TimeSpan.FromMinutes(5), 500, default);

        Assert.DoesNotContain(claims, claim => claim.ArtifactId == seed.OldId);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);
    }

    [Fact]
    public async Task A_marked_copy_reported_missing_is_not_deleted_like_a_never_verified_upload()
    {
        var seed = await SeedTwoFullsAsync();
        var now = T0.AddDays(12);
        await ScanAsync(now);
        var marked = await ReplicaOfAsync(seed.OldId);
        await new PostgreSqlReplicaMissingReporter(fixture.Options).ReportMissingAsync(seed.Agent.TenantId, marked.Id, default);

        var claims = await Retention().ClaimDueDeletionsAsync("test-node", now.AddHours(2), TimeSpan.FromMinutes(5), 500, default);

        Assert.DoesNotContain(claims, claim => claim.ReplicaId == marked.Id);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);
    }

    [Fact]
    public async Task A_probe_that_hangs_deletes_nothing_and_does_not_block_the_cycle()
    {
        var seed = await SeedTwoFullsAsync();
        var now = T0.AddDays(12);
        var hanging = Retention((_, _) => new TaskCompletionSource<bool>().Task,
            new BackupRetentionOptions { DeletionProbeBudget = TimeSpan.FromMilliseconds(200) });

        await ScanAsync(now, hanging);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);

        await ScanAsync(now);
        await hanging.ClaimDueDeletionsAsync("test-node", now.AddHours(2), TimeSpan.FromMinutes(5), 500, default);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);
    }

    [Fact]
    public async Task A_full_with_a_crossing_log_keeps_the_old_one_and_the_next_clean_full_moves_the_cut_without_changing_the_shown_ranges()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(7));
        var first = await CompleteFullAsync(harness, store, agent, job, "full-a", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        await CompleteLogAsync(store, agent, job, "crossing", T0.AddDays(7).AddHours(-1),
            Chain(T0.AddDays(7).AddHours(-1).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 120));
        var crossed = await CompleteFullAsync(harness, store, agent, job, "full-b", T0.AddDays(7),
            Chain(T0.AddDays(7).AddMinutes(1), first: ExactLsn + 100, last: ExactLsn + 110));
        var firstId = await ArtifactIdAsync(harness, first.Id);

        await ScanAsync(T0.AddDays(16));
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(firstId)).Status);

        var clean = await CompleteFullAsync(harness, store, agent, job, "full-c", T0.AddDays(14),
            Chain(T0.AddDays(14).AddMinutes(1), first: ExactLsn + 200, last: ExactLsn + 210));
        await CompleteLogAsync(store, agent, job, "after-c", T0.AddDays(15),
            Chain(T0.AddDays(15).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 210, last: ExactLsn + 300));
        var now = T0.AddDays(22);
        var shown = (await RangesAsync(agent.TenantId, job.Id, now)).Where(range => range.EarliestAt >= T0.AddDays(14)).ToList();

        await ScanAsync(now);
        await ClaimAndCompleteAsync(agent.TenantId, now.AddHours(2));

        Assert.Equal(BackupReplicaStatus.Deleted, (await ReplicaOfAsync(firstId)).Status);
        Assert.Equal(BackupReplicaStatus.Deleted, (await ReplicaOfAsync(await ArtifactIdAsync(harness, crossed.Id))).Status);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(await ArtifactIdAsync(harness, clean.Id))).Status);
        Assert.NotEmpty(shown);
        Assert.Equal(shown, await RangesAsync(agent.TenantId, job.Id, now.AddHours(2)));
    }

    [Fact]
    public async Task A_single_full_and_the_newest_backup_may_be_deleted_by_hand()
    {
        var seed = await SeedTwoFullsAsync(keepDays: 30);
        var now = T0.AddDays(11);

        var newest = await Retention().RequestDeleteAsync(seed.Agent.TenantId, seed.NewId, Guid.NewGuid(), now, default);
        var only = await Retention().RequestDeleteAsync(seed.Agent.TenantId, seed.OldId, Guid.NewGuid(), now, default);

        Assert.Equal((BackupArtifactDeleteKind.Requested, BackupArtifactDeleteKind.Requested), (newest.Kind, only.Kind));
        Assert.Equal(2, (await ClaimAndCompleteAsync(seed.Agent.TenantId, now.AddDays(2))).Count(claim => claim.ArtifactId == seed.OldId || claim.ArtifactId == seed.NewId));
    }

    [Fact]
    public async Task Deletion_check_warns_before_deleting_the_last_complete_backup_when_partial_backups_remain()
    {
        var seed = await SeedTwoFullsAsync(keepDays: 30);
        await using (var context = fixture.CreatePlatformContext())
        {
            var partialRunId = await context.BackupArtifacts.Where(a => a.Id == seed.NewId)
                .Join(context.BackupRunAttempts, a => a.AttemptId, at => at.Id, (_, at) => at.RunId)
                .SingleAsync();
            var partialRun = await context.BackupRuns.SingleAsync(r => r.Id == partialRunId);
            var prop = typeof(BackupRun).GetProperty(nameof(BackupRun.SkippedFiles))!;
            prop.SetValue(partialRun, new BackupPlatform.Domain.Backups.BackupSkippedFiles(1, [new("locked.bin", "Locked")]));
            await context.SaveChangesAsync();
        }
        var retention = Retention();
        var now = T0.AddDays(11);
        var oldResult = await retention.RequestDeleteAsync(seed.Agent.TenantId, seed.OldId, Guid.NewGuid(), now, default, seenWarning: BackupDeleteWarning.None);
        Assert.Equal(BackupArtifactDeleteKind.WarningRequired, oldResult.Kind);
        Assert.Equal(BackupDeleteWarning.LastBackup, oldResult.Check!.Warning);
        var newResult = await retention.RequestDeleteAsync(seed.Agent.TenantId, seed.NewId, Guid.NewGuid(), now, default, seenWarning: BackupDeleteWarning.None);
        Assert.Equal(BackupArtifactDeleteKind.Requested, newResult.Kind);
    }

    [Fact]
    public async Task Work_behind_a_locked_backup_is_still_claimed()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var store = harness.Store();
            var agent = await harness.AddAgentAsync();
            var job = await RetentionKit.AddJobAsync(harness, agent, Keep(1));
            var first = await RetentionKit.SeedAsync(harness, agent, job, T0);
            var second = await RetentionKit.SeedAsync(harness, agent, job, T0.AddHours(1));
            await RetentionKit.SeedAsync(harness, agent, job, T0.AddDays(3));
            var retention = new RetentionWorld(harness.Database).Store();
            await retention.ApplyExpiredRetentionAsync(T0.AddDays(5), 100, default);
            await using var holder = harness.Database.CreatePlatformContext();
            await using var held = await holder.Database.BeginTransactionAsync();
            await holder.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM backup_artifacts WHERE \"Id\" = {first.ArtifactId} FOR UPDATE").ToListAsync();

            var claim = Assert.Single(await retention.ClaimDueDeletionsAsync("test-node", T0.AddDays(6), TimeSpan.FromMinutes(5), 1, default));

            Assert.Equal(second.ArtifactId, claim.ArtifactId);
        });
    }

    [Fact]
    public async Task A_job_whose_database_was_changed_lets_the_old_backups_expire_and_keeps_the_new_one()
    {
        var harness = new BackupStoreHarness(fixture);
        var agent = await harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(harness, agent, Keep(1));
        var old = await RetentionKit.SeedAsync(harness, agent, job, T0);
        await using (var context = fixture.CreatePlatformContext())
        {
            var stored = await context.BackupJobs.SingleAsync(row => row.Id == job.Id);
            stored.Reconfigure(stored.Configuration with { Database = "Orders" });
            await context.SaveChangesAsync();
            job = stored;
        }
        var current = await RetentionKit.SeedAsync(harness, agent, job, T0.AddDays(3));

        await ScanAsync(T0.AddDays(30));

        Assert.Equal(BackupReplicaStatus.DeletePending, (await ReplicaOfAsync(old.ArtifactId)).Status);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(current.ArtifactId)).Status);
    }

    [Fact]
    public async Task A_job_with_a_year_of_daily_backups_keeps_thirty_days_and_the_newest_one()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var agent = await harness.AddAgentAsync();
            var job = await RetentionKit.AddJobAsync(harness, agent, Keep(30));
            var days = new List<SeededBackup>();
            for (var day = 0; day < 365; day++)
                days.Add(await RetentionKit.SeedAsync(harness, agent, job, T0.AddDays(day)));
            var retention = new RetentionWorld(harness.Database).Store();

            await retention.ApplyExpiredRetentionAsync(T0.AddDays(364), 100, default);

            await using var context = harness.Database.CreatePlatformContext();
            var kept = await context.BackupReplicas.Where(replica => replica.Status == BackupReplicaStatus.Available)
                .Select(replica => replica.ArtifactId).ToListAsync();
            Assert.Equal(days.Skip(334).Select(day => day.ArtifactId).Order(), kept.Order());
        });
    }

    [Fact]
    public async Task Jobs_behind_one_with_nothing_to_delete_are_still_scanned()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var agent = await harness.AddAgentAsync();
            for (var index = 0; index < 3; index++)
            {
                var job = await RetentionKit.AddJobAsync(harness, agent, Keep(1));
                await RetentionKit.SeedAsync(harness, agent, job, T0);
                await RetentionKit.SeedAsync(harness, agent, job, T0.AddHours(1));
            }
            var retention = new RetentionWorld(harness.Database).Store();
            var moved = 0;
            Guid? after = null;
            do
            {
                var page = await retention.ApplyExpiredRetentionAsync(T0.AddDays(5), 1, default, after);
                moved += page.ReplicasMoved;
                after = page.Next;
            } while (after is not null);

            Assert.Equal(3, moved);
        });
    }

    [Fact]
    public Task Real_objects_stay_restorable_at_the_cutoff_after_the_old_end_is_deleted() => RetentionServiceWorld.RunAsync(async world =>
    {
        world.Resolver.Add(StorageProviderId.Central, "local", null, world.Storage);
        var harness = world.Harness;
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(10));
        var keys = new Dictionary<string, string>();

        IReadOnlyList<BackupReplicaResult> Object(string name, DateTimeOffset at)
        {
            keys[name] = $"{job.Id:N}/{name}.bak";
            world.Place(keys[name], content: new byte[100]);
            return [new BackupReplicaResult("central", "local", keys[name], 100, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)];
        }

        async Task Full(string name, int day, decimal first)
        {
            var at = T0.AddDays(day);
            var run = await harness.StartRunAsync(store, job, name, at);
            var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
            await BackupStoreHarness.StartAttemptAsync(store, claim, at);
            await BackupStoreHarness.CompleteWithCentralAsync(store, claim,
                Success(at.AddMinutes(1), Chain(at.AddMinutes(1), first: first, last: first + 10), Object(name, at.AddMinutes(1))), at.AddMinutes(1));
        }

        async Task Log(string name, int day, decimal first, decimal last)
        {
            var at = T0.AddDays(day);
            await CompleteLogAsync(store, agent, job, name, at,
                Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: first, last: last), Object(name, at.AddMinutes(1)));
        }

        await Full("full-a", 0, ExactLsn);
        await Log("log-a", 1, ExactLsn + 10, ExactLsn + 100);
        await Full("full-b", 2, ExactLsn + 100);
        await Log("log-b", 15, ExactLsn + 110, ExactLsn + 200);
        var now = T0.AddDays(20);
        var cutoff = now - TimeSpan.FromDays(10);
        var probe = new StorageObjectProbe(world.Resolver, NullLogger<StorageObjectProbe>.Instance);
        var clock = new MutableClock(now);
        var service = world.Service("node-a", clock, new RetentionStoreFacade(world.DbOptions(), null, probe));

        await service.RunCycleAsync(default);
        RetentionServiceWorld.SetClock(clock, now.AddHours(2));
        var cycle = await service.RunCycleAsync(default);

        Assert.Equal(2, cycle.Deleted);
        Assert.False(world.Exists(keys["full-a"]));
        Assert.False(world.Exists(keys["log-a"]));
        var members = await new PostgreSqlRestorePointStore(world.DbOptions(), new MutableTenantContext(agent.TenantId))
            .ListMembersAsync(agent.TenantId, job.Id, now, default);
        var target = RestorePointResolver.Resolve(members, cutoff, now).Target!;
        Assert.True(target.IsCovered);
        await using var context = harness.Database.CreatePlatformContext();
        var ids = target.Members.Select(member => member.ArtifactId).ToList();
        var restore = await context.BackupReplicas.Where(replica => ids.Contains(replica.ArtifactId)).Select(replica => replica.Key).ToListAsync();
        Assert.Equal([keys["full-b"], keys["log-b"]], restore.Order());
        Assert.All(restore, key => Assert.True(world.Exists(key)));
    });

    [Fact]
    public Task Two_lost_newest_objects_never_cost_the_newest_one_that_is_left() => RetentionServiceWorld.RunAsync(async world =>
    {
        var seeded = await world.SeedAsync(Keep(1), T0);
        var second = await world.SeedMoreAsync(seeded, T0.AddDays(1));
        var third = await world.SeedMoreAsync(seeded, T0.AddDays(2), writeFile: false);
        var fourth = await world.SeedMoreAsync(seeded, T0.AddDays(3), writeFile: false);
        foreach (var backup in new[] { seeded.Backup, second }) world.Place(backup.Key, content: new byte[100]);
        var store = new RetentionStoreFacade(world.DbOptions(), null, new StorageObjectProbe(world.Resolver, NullLogger<StorageObjectProbe>.Instance));

        await store.ApplyExpiredRetentionAsync(T0.AddDays(30), 100, default);

        Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(seeded.Backup.ReplicaId)).Status);
        foreach (var kept in new[] { second, third, fourth })
            Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(kept.ReplicaId)).Status);
    });

    [Theory]
    [InlineData("sftp")]
    [InlineData("smb")]
    public Task Private_network_backups_expire_with_the_agent_online_even_when_the_server_cannot_reach_the_target(string provider) => RetentionServiceWorld.RunAsync(async world =>
    {
        var harness = world.Harness;
        var agent = await harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(harness, agent, RetentionKit.Policy(enabled: true, keepFor: TimeSpan.FromDays(30), grace: TimeSpan.FromHours(1)));
        var now = T0.AddDays(61);
        var oldest = await RetentionKit.SeedAsync(harness, agent, job, now.AddDays(-60), storageProvider: provider, storageTarget: "nas");
        var middle = await RetentionKit.SeedAsync(harness, agent, job, now.AddDays(-40), storageProvider: provider, storageTarget: "nas");
        var newest = await RetentionKit.SeedAsync(harness, agent, job, now.AddDays(-1), storageProvider: provider, storageTarget: "nas");
        IStorageProvider storage = provider == "smb"
            ? new SmbStorageProvider(new SmbStorageOptions("192.168.50.1", "backups", null, agent.TenantId.Value, Guid.NewGuid()),
                _ => ValueTask.FromResult(new SmbCredential("backup", "secret")), new SmbNetworkOptions())
            : new SftpStorageProvider(new SftpStorageOptions("192.168.50.1", 22, "backup", "password", "/backups", Convert.ToBase64String(new byte[32]),
                agent.TenantId.Value, Guid.NewGuid()), _ => ValueTask.FromResult(new SftpCredential("secret", null, null)), new SftpNetworkOptions());
        world.Resolver.Add(new StorageProviderId(provider), "nas", null, storage);
        var store = new RetentionStoreFacade(world.DbOptions(), null, new StorageObjectProbe(world.Resolver, NullLogger<StorageObjectProbe>.Instance));

        await store.ApplyExpiredRetentionAsync(now, 100, default);

        Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(oldest.ReplicaId)).Status);
        Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(middle.ReplicaId)).Status);
        Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(newest.ReplicaId)).Status);

        await SeenAsync(harness, agent, now);
        await store.ApplyExpiredRetentionAsync(now, 100, default);

        Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(oldest.ReplicaId)).Status);
        Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(middle.ReplicaId)).Status);
        Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(newest.ReplicaId)).Status);
    });

    [Fact]
    public Task Ftp_backups_expire_with_the_agent_online_even_when_the_server_cannot_reach_the_ftp_server() => RetentionServiceWorld.RunAsync(async world =>
    {
        var harness = world.Harness;
        var agent = await harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(harness, agent, RetentionKit.Policy(enabled: true, keepFor: TimeSpan.FromDays(30), grace: TimeSpan.FromHours(1)));
        var now = T0.AddDays(61);
        var oldest = await RetentionKit.SeedAsync(harness, agent, job, now.AddDays(-60), storageProvider: "ftp", storageTarget: "ftp-nas");
        var middle = await RetentionKit.SeedAsync(harness, agent, job, now.AddDays(-40), storageProvider: "ftp", storageTarget: "ftp-nas");
        var newest = await RetentionKit.SeedAsync(harness, agent, job, now.AddDays(-1), storageProvider: "ftp", storageTarget: "ftp-nas");
        world.Resolver.Add(new StorageProviderId("ftp"), "ftp-nas", null,
            new FtpStorageProvider(new FtpStorageOptions("192.168.50.1", 21, "backup", null, FtpEncryptionModes.Ftps, null, agent.TenantId.Value, Guid.NewGuid()),
                _ => ValueTask.FromResult(new FtpCredential("secret")), new FtpNetworkOptions()));
        await SeenAsync(harness, agent, now);
        var store = new RetentionStoreFacade(world.DbOptions(), null, new StorageObjectProbe(world.Resolver, NullLogger<StorageObjectProbe>.Instance));

        await store.ApplyExpiredRetentionAsync(now, 100, default);

        Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(oldest.ReplicaId)).Status);
        Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(middle.ReplicaId)).Status);
        Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(newest.ReplicaId)).Status);
    });

    [Fact]
    public Task An_anchor_reported_missing_before_the_agent_picks_up_keeps_the_old_agent_copy() => RetentionServiceWorld.RunAsync(async world =>
    {
        var harness = world.Harness;
        var agent = await harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(harness, agent, Keep(1), BackupStorageExecutionLocation.Agent);
        var old = await RetentionKit.SeedAsync(harness, agent, job, T0);
        var newer = await RetentionKit.SeedAsync(harness, agent, job, T0.AddDays(3));
        var now = T0.AddDays(5);
        var retention = world.Store();
        await SeenAsync(harness, agent, now);
        await retention.ApplyExpiredRetentionAsync(now, 100, default);
        Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(old.ReplicaId)).Status);
        var later = now.AddHours(2);
        await SeenAsync(harness, agent, later);
        await retention.ClaimDueDeletionsAsync("test-node", later, TimeSpan.FromMinutes(5), 100, default);
        Assert.Equal(BackupReplicaStatus.Deleting, (await world.ReplicaAsync(old.ReplicaId)).Status);

        await new PostgreSqlReplicaMissingReporter(world.DbOptions()).ReportMissingAsync(agent.TenantId, newer.ReplicaId, default);
        var task = await AgentReplicaDeletionTestKit.Service(world, new MutableClock(later)).ClaimAsync(
            AgentReplicaDeletionTestKit.Identity(agent), default);

        Assert.Null(task);
        Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(old.ReplicaId)).Status);
    });

    [Fact]
    public Task An_anchor_whose_object_is_shorter_than_recorded_is_not_confirmed() => RetentionServiceWorld.RunAsync(async world =>
    {
        var seeded = await world.SeedAsync(Keep(1), T0);
        var newer = await world.SeedMoreAsync(seeded, T0.AddDays(1));
        var store = new RetentionStoreFacade(world.DbOptions(), null, new StorageObjectProbe(world.Resolver, NullLogger<StorageObjectProbe>.Instance));
        world.Place(seeded.Backup.Key, content: new byte[100]);
        world.Place(newer.Key, content: new byte[99]);

        await store.ApplyExpiredRetentionAsync(T0.AddDays(30), 100, default);
        Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(seeded.Backup.ReplicaId)).Status);

        world.Place(newer.Key, content: new byte[100]);
        await store.ApplyExpiredRetentionAsync(T0.AddDays(30), 100, default);
        Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(seeded.Backup.ReplicaId)).Status);
    });

    [Fact]
    public Task An_anchor_that_can_be_seen_but_not_read_is_not_confirmed() => RetentionServiceWorld.RunAsync(async world =>
    {
        if (OperatingSystem.IsWindows()) return;
        var seeded = await world.SeedAsync(Keep(1), T0);
        var newer = await world.SeedMoreAsync(seeded, T0.AddDays(1));
        var store = new RetentionStoreFacade(world.DbOptions(), null, new StorageObjectProbe(world.Resolver, NullLogger<StorageObjectProbe>.Instance));
        foreach (var backup in new[] { seeded.Backup, newer }) world.Place(backup.Key, content: new byte[100]);
        File.SetUnixFileMode(world.PathOf(newer.Key), UnixFileMode.UserWrite);

        await store.ApplyExpiredRetentionAsync(T0.AddDays(30), 100, default);

        Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(seeded.Backup.ReplicaId)).Status);
    });

    [Fact]
    public async Task The_cutoff_comes_from_the_database_clock_and_not_from_the_node()
    {
        var harness = new BackupStoreHarness(fixture);
        var agent = await harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(harness, agent, Keep(3000));
        var old = await RetentionKit.SeedAsync(harness, agent, job, T0);
        await RetentionKit.SeedAsync(harness, agent, job, T0.AddDays(1));
        var store = new PostgreSqlBackupRetentionPlatformStore(fixture.Options, DelegateProbe.AllStored);

        await store.ApplyExpiredRetentionAsync(T0.AddDays(5000), 1000, default);

        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(old.ArtifactId)).Status);
    }

    [Fact]
    public async Task A_missing_report_waits_for_the_running_retention_decision()
    {
        var seed = await SeedTwoFullsAsync();
        var replica = await ReplicaOfAsync(seed.NewId);
        await using var holder = fixture.CreatePlatformContext();
        await using var held = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({seed.Agent.TenantId.Value.ToString()}, 4778394325016135426))");

        var report = new PostgreSqlReplicaMissingReporter(fixture.Options).ReportMissingAsync(seed.Agent.TenantId, replica.Id, default);

        Assert.NotSame(report, await Task.WhenAny(report, Task.Delay(TimeSpan.FromSeconds(1))));
        await held.RollbackAsync();
        await report;
    }

    [Fact]
    public async Task A_delete_that_was_attempted_and_then_withheld_makes_the_copy_restorable_again()
    {
        var seed = await SeedTwoFullsAsync();
        var now = T0.AddDays(12);
        await ScanAsync(now);
        var claim = Assert.Single(await Retention().ClaimDueDeletionsAsync("node-a", now.AddHours(2), TimeSpan.FromMinutes(5), 500, default),
            claimed => claimed.ArtifactId == seed.OldId);
        await new PostgreSqlReplicaMissingReporter(fixture.Options).ReportMissingAsync(seed.Agent.TenantId, (await ReplicaOfAsync(seed.NewId)).Id, default);
        Assert.NotNull(await Retention().RemainingDeletionLeaseAsync(claim.ReplicaId, claim.LeaseToken, now.AddHours(2), default));

        var soon = now.AddHours(2).AddMinutes(19);
        await Retention().ClaimDueDeletionsAsync("node-b", soon, TimeSpan.FromMinutes(5), 500, default);
        Assert.Equal(BackupReplicaStatus.DeleteFailed, (await ReplicaOfAsync(seed.OldId)).Status);
        for (var check = 1; check <= 10; check++)
            await Retention((replica, _) => Task.FromResult(false)).ClaimDueDeletionsAsync("node-b", now.AddDays(check), TimeSpan.FromMinutes(5), 500, default);
        var waiting = await ReplicaOfAsync(seed.OldId);
        Assert.Equal((BackupReplicaStatus.DeleteFailed, 1), (waiting.Status, waiting.DeleteAttempts));
        Assert.NotNull(waiting.DeleteNextAttemptAt);

        var longerLease = Retention(options: new BackupRetentionOptions { DeleteLeaseDuration = TimeSpan.FromDays(300) });
        var again = await longerLease.ClaimDueDeletionsAsync("node-b", now.AddDays(12), TimeSpan.FromMinutes(5), 500, default);

        Assert.DoesNotContain(again, claimed => claimed.ReplicaId == claim.ReplicaId);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);
        Assert.Null(await Retention().RemainingDeletionLeaseAsync(claim.ReplicaId, claim.LeaseToken, now.AddDays(12), default));
    }

    [Fact]
    public async Task A_hanging_witness_does_not_starve_the_probe_of_the_withheld_copy()
    {
        var seed = await SeedTwoFullsAsync();
        var now = T0.AddDays(12);
        await ScanAsync(now);
        var claim = Assert.Single(await Retention().ClaimDueDeletionsAsync("node-a", now.AddHours(2), TimeSpan.FromMinutes(5), 500, default),
            claimed => claimed.ArtifactId == seed.OldId);
        var hanging = Retention((replica, _) => replica.Id == claim.ReplicaId ? Task.FromResult(true) : new TaskCompletionSource<bool>().Task,
            new BackupRetentionOptions { DeletionProbeBudget = TimeSpan.FromMilliseconds(500) });

        await hanging.ClaimDueDeletionsAsync("node-b", now.AddDays(1), TimeSpan.FromMinutes(5), 500, default);

        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.OldId)).Status);
    }

    [Fact]
    public async Task A_revoked_agent_does_not_stop_backend_copies_from_expiring()
    {
        var seed = await SeedTwoFullsAsync();
        await using (var context = fixture.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE agents SET \"Status\" = {(int)BackupPlatform.Domain.Agents.AgentStatus.Revoked} WHERE \"Id\" = {seed.Agent.AgentId.Value}");

        await ScanAsync(T0.AddDays(12));

        Assert.Equal(BackupReplicaStatus.DeletePending, (await ReplicaOfAsync(seed.OldId)).Status);
    }

    private static async Task SeenAsync(BackupStoreHarness harness, StoreAgent agent, DateTimeOffset at)
    {
        await using var context = harness.Database.CreatePlatformContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO agent_connectivity ("AgentId", "TenantId", "LastSeenAt") VALUES ({agent.AgentId.Value}, {agent.TenantId.Value}, {at})
            ON CONFLICT ("AgentId") DO UPDATE SET "LastSeenAt" = EXCLUDED."LastSeenAt"
            """);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_retired_group_stays_unavailable_while_one_cleanup_fails_and_the_retry_finishes_it(int failing)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(7), differentials: true);
        var full = await CompleteFullAsync(harness, store, agent, job, "old-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var log = await CompleteLogAsync(store, agent, job, "old-log", T0.AddHours(1),
            Chain(T0.AddHours(1).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        var differential = await CompleteLogAsync(store, agent, job, "old-diff", T0.AddHours(2),
            Chain(T0.AddHours(2).AddMinutes(1), type: BackupTypes.Differential, first: ExactLsn + 20, last: ExactLsn + 30));
        await CompleteFullAsync(harness, store, agent, job, "new-full", T0.AddDays(8),
            Chain(T0.AddDays(8).AddMinutes(1), first: ExactLsn + 100, last: ExactLsn + 110));
        await CompleteLogAsync(store, agent, job, "new-log", T0.AddDays(10),
            Chain(T0.AddDays(10).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 110, last: ExactLsn + 120));
        var group = new[] { await ArtifactIdAsync(harness, full.Id), await ArtifactIdAsync(harness, log.Id), await ArtifactIdAsync(harness, differential.Id) };
        var now = T0.AddDays(16);
        var due = now.AddHours(2);
        var before = await RangesAsync(agent.TenantId, job.Id, now);
        var promised = before.Where(range => range.EarliestAt >= T0.AddDays(8)).ToList();
        Assert.NotEmpty(promised);
        Assert.NotEqual(before, promised);
        var retention = new RetentionWorld(fixture).Store();

        await retention.ApplyExpiredRetentionAsync(now, 1000, default);
        Assert.Equal(promised, await RangesAsync(agent.TenantId, job.Id, due));

        var claims = (await retention.ClaimDueDeletionsAsync("test-node", due, TimeSpan.FromMinutes(5), 500, default))
            .Where(claim => group.Contains(claim.ArtifactId)).OrderBy(claim => Array.IndexOf(group, claim.ArtifactId)).ToList();
        Assert.Equal(3, claims.Count);
        var broken = claims[failing];
        Assert.True(await retention.FailDeletionAsync(broken.ReplicaId, broken.LeaseToken, due, BackupDeleteFailureCodes.IoError, due.AddMinutes(1), default));
        Assert.Equal(promised, await RangesAsync(agent.TenantId, job.Id, due));
        foreach (var claim in claims.Where(claim => claim != broken))
        {
            Assert.True(await retention.CompleteDeletionAsync(claim.ReplicaId, claim.LeaseToken, due, default));
            Assert.Equal(promised, await RangesAsync(agent.TenantId, job.Id, due));
        }

        var retryAt = due.AddMinutes(2);
        var retry = Assert.Single(await retention.ClaimDueDeletionsAsync("test-node", retryAt, TimeSpan.FromMinutes(5), 500, default),
            claim => group.Contains(claim.ArtifactId));
        Assert.Equal(broken.ReplicaId, retry.ReplicaId);
        Assert.True(await retention.CompleteDeletionAsync(retry.ReplicaId, retry.LeaseToken, retryAt, default));
        Assert.False(await retention.CompleteDeletionAsync(retry.ReplicaId, retry.LeaseToken, retryAt, default));
        foreach (var artifactId in group) Assert.Equal(BackupReplicaStatus.Deleted, (await ReplicaOfAsync(artifactId)).Status);
        Assert.Equal(promised, await RangesAsync(agent.TenantId, job.Id, retryAt));
    }

    private sealed record OldChains(StoreAgent Agent, BackupJob Job, Guid[] OldArtifactIds);

    private async Task<OldChains> SeedThreeChainsAsync()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(7));
        var runs = new List<BackupRun>();
        foreach (var (name, day, lsn) in new[] { ("first", 0, 0), ("second", 2, 100), ("kept", 8, 200) })
        {
            var at = T0.AddDays(day);
            runs.Add(await CompleteFullAsync(harness, store, agent, job, $"{name}-full", at, Chain(at.AddMinutes(1), first: ExactLsn + lsn, last: ExactLsn + lsn + 10)));
            var logAt = at.AddDays(1);
            runs.Add(await CompleteLogAsync(store, agent, job, $"{name}-log", logAt,
                Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + lsn + 10, last: ExactLsn + lsn + 20)));
        }
        var old = new List<Guid>();
        foreach (var run in runs.Take(4)) old.Add(await ArtifactIdAsync(harness, run.Id));
        return new OldChains(agent, job, [.. old]);
    }

    private async Task<BackupReplicaStatus[]> StatusesAsync(Guid[] artifactIds)
    {
        var statuses = new List<BackupReplicaStatus>();
        foreach (var artifactId in artifactIds) statuses.Add((await ReplicaOfAsync(artifactId)).Status);
        return [.. statuses];
    }

    [Fact]
    public async Task Marking_that_stops_after_a_piece_leaves_every_older_backup_a_complete_chain()
    {
        var seed = await SeedThreeChainsAsync();
        var now = T0.AddDays(16);
        var due = now.AddHours(2);
        var before = await RangesAsync(seed.Agent.TenantId, seed.Job.Id, now);
        var whole = before.Where(range => range.EarliestAt < T0.AddDays(2) || range.EarliestAt >= T0.AddDays(8)).ToList();
        Assert.NotEqual(before, whole);
        using var crash = new CancellationTokenSource();
        var interrupted = Retention(async (_, _) =>
        {
            await using var context = fixture.CreatePlatformContext();
            if (await context.BackupReplicas.AnyAsync(replica => replica.TenantId == seed.Agent.TenantId && replica.Status == BackupReplicaStatus.DeletePending))
                await crash.CancelAsync();
            return true;
        }, new BackupRetentionOptions { DeletionMarkPieceSize = 2 });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted.ApplyExpiredRetentionAsync(now, 1000, crash.Token));

        BackupReplicaStatus available = BackupReplicaStatus.Available, pending = BackupReplicaStatus.DeletePending;
        Assert.Equal([available, available, pending, pending], await StatusesAsync(seed.OldArtifactIds));
        Assert.Equal(whole, await RangesAsync(seed.Agent.TenantId, seed.Job.Id, due));

        await ScanAsync(now, Retention(options: new BackupRetentionOptions { DeletionMarkPieceSize = 1 }, clock: new AdvancingClock()));

        Assert.Equal([pending, pending, pending, pending], await StatusesAsync(seed.OldArtifactIds));
        var resumed = new[] { await ReplicaOfAsync(seed.OldArtifactIds[0]), await ReplicaOfAsync(seed.OldArtifactIds[1]) };
        Assert.Single(resumed.Select(replica => replica.DeleteAfter).Distinct());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Marking_stops_at_a_locked_backup_says_so_and_retires_nothing_older(int lockedIndex)
    {
        var seed = await SeedThreeChainsAsync();
        var now = T0.AddDays(16);
        BackupReplicaStatus available = BackupReplicaStatus.Available, pending = BackupReplicaStatus.DeletePending;
        var warnings = new Warnings();
        var locked = seed.OldArtifactIds[lockedIndex];
        await using (var holder = fixture.CreatePlatformContext())
        {
            await using var held = await holder.Database.BeginTransactionAsync();
            await holder.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM backup_artifacts WHERE \"Id\" = {locked} FOR UPDATE").ToListAsync();

            await ScanAsync(now, Retention(logger: warnings));

            Assert.Equal([available, available, available, lockedIndex == 2 ? pending : available], await StatusesAsync(seed.OldArtifactIds));
        }
        var warning = Assert.Single(warnings.Messages, message => message.Contains(seed.Job.Id.ToString()));
        Assert.Contains(locked.ToString(), warning);

        await ScanAsync(now);

        Assert.Equal([pending, pending, pending, pending], await StatusesAsync(seed.OldArtifactIds));
    }

    [Theory]
    [InlineData(BackupTypes.TransactionLog)]
    [InlineData(BackupTypes.Differential)]
    public async Task A_piece_that_ends_between_equal_finish_times_takes_the_dependent_before_its_full(string dependentType)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(7), differentials: true);
        var finished = T0.AddMinutes(1);
        var full = await CompleteFullAsync(harness, store, agent, job, "tied-full", T0, Chain(finished, first: ExactLsn + 5, last: ExactLsn + 10));
        var dependent = await CompleteLogAsync(store, agent, job, "tied-dependent", T0,
            Chain(finished, type: dependentType, first: ExactLsn, last: ExactLsn + 20) with { DifferentialBaseLsn = ExactLsn + 5 });
        await CompleteFullAsync(harness, store, agent, job, "kept-full", T0.AddDays(8),
            Chain(T0.AddDays(8).AddMinutes(1), first: ExactLsn + 100, last: ExactLsn + 110));
        var tied = new[] { await ArtifactIdAsync(harness, full.Id), await ArtifactIdAsync(harness, dependent.Id) };
        using var crash = new CancellationTokenSource();
        var interrupted = Retention(async (_, _) =>
        {
            await using var context = fixture.CreatePlatformContext();
            if (await context.BackupReplicas.AnyAsync(replica => replica.TenantId == agent.TenantId && replica.Status == BackupReplicaStatus.DeletePending))
                await crash.CancelAsync();
            return true;
        }, new BackupRetentionOptions { DeletionMarkPieceSize = 1 });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted.ApplyExpiredRetentionAsync(T0.AddDays(16), 1000, crash.Token));

        Assert.Equal([BackupReplicaStatus.Available, BackupReplicaStatus.DeletePending], await StatusesAsync(tied));
    }

    [Fact]
    public async Task What_retention_keeps_can_be_repaired_and_what_it_retires_cannot()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await new Quota.QuotaWorld(fixture).AgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(10), missingProvider: "sftp");
        var retired = await CompleteFullAsync(harness, store, agent, job, "retired-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var needed = await CompleteFullAsync(harness, store, agent, job, "needed-full", T0.AddDays(1),
            Chain(T0.AddDays(1).AddMinutes(1), first: ExactLsn + 100, last: ExactLsn + 110));
        await CompleteLogAsync(store, agent, job, "newer-log", T0.AddDays(20),
            Chain(T0.AddDays(20).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 110, last: ExactLsn + 120));
        var neededId = await ArtifactIdAsync(harness, needed.Id);
        var retiredId = await ArtifactIdAsync(harness, retired.Id);
        var sftp = job.Configuration.Destinations.Single(destination => destination.StorageProvider == "sftp").StorageConnectionId!.Value;
        var repair = new ReplicaRepairStoreFacade(fixture.Options);
        var now = T0.AddDays(25);

        var kept = await repair.AdmitRepairAsync(agent.TenantId, neededId, sftp, null, now, default);
        var expired = await repair.AdmitRepairAsync(agent.TenantId, retiredId, sftp, null, now, default);
        var discovered = await repair.DiscoverEligibleRepairsAsync(now, 50, default, agent.TenantId);

        Assert.True(kept.Allowed, kept.DenialCode);
        Assert.Equal(ReplicaRepairFailureCodes.ArtifactExpired, expired.DenialCode);
        Assert.Contains(discovered, operation => operation.ArtifactId == neededId);
        Assert.DoesNotContain(discovered, operation => operation.ArtifactId == retiredId);
        await using var context = fixture.CreatePlatformContext();
        Assert.False(await context.ReplicaRepairRefusals.AnyAsync(refusal => refusal.ArtifactId == retiredId));
        Assert.False(await context.AuditEvents.AnyAsync(audit => audit.TenantId == agent.TenantId && audit.TargetId == retiredId.ToString("D")
            && audit.Action.Contains("repair")));
    }

    [Fact]
    public async Task ExtendingThePeriodAllowsRepairOfABackupExpiredOnlyUnderTheOldPeriod()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await new Quota.QuotaWorld(fixture).AgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(10), missingProvider: "sftp");
        var old = await CompleteFullAsync(harness, store, agent, job, "retired-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        await CompleteFullAsync(harness, store, agent, job, "needed-full", T0.AddDays(1),
            Chain(T0.AddDays(1).AddMinutes(1), first: ExactLsn + 100, last: ExactLsn + 110));
        await CompleteLogAsync(store, agent, job, "newer-log", T0.AddDays(20),
            Chain(T0.AddDays(20).AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 110, last: ExactLsn + 120));
        var oldId = await ArtifactIdAsync(harness, old.Id);
        var sftp = job.Configuration.Destinations.Single(destination => destination.StorageProvider == "sftp").StorageConnectionId!.Value;
        var repair = new ReplicaRepairStoreFacade(fixture.Options);
        var now = T0.AddDays(25);

        Assert.Equal(ReplicaRepairFailureCodes.ArtifactExpired, (await repair.AdmitRepairAsync(agent.TenantId, oldId, sftp, null, now, default)).DenialCode);

        await ChangeRetentionAsync(job.Id, Keep(365));

        var admitted = await repair.AdmitRepairAsync(agent.TenantId, oldId, sftp, null, now, default);
        Assert.True(admitted.Allowed, admitted.DenialCode);
    }

    private sealed class DecisionCounter : DbCommandInterceptor
    {
        public int Count;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM backup_jobs", StringComparison.Ordinal) && command.CommandText.Contains("FOR SHARE", StringComparison.Ordinal))
                Interlocked.Increment(ref Count);
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public async Task Repair_discovery_decides_once_per_job_however_many_backups_have_expired(int expired)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await new Quota.QuotaWorld(fixture).AgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(10), missingProvider: "sftp");
        await CompleteFullAsync(harness, store, agent, job, "decided-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        for (var index = 1; index <= expired; index++)
        {
            var at = index < expired ? T0.AddMinutes(index * 5) : T0.AddDays(20);
            await CompleteLogAsync(store, agent, job, $"decided-log-{index}", at,
                Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + index * 10, last: ExactLsn + index * 10 + 10));
        }
        var counter = new DecisionCounter();
        var repair = new ReplicaRepairStoreFacade(new DbContextOptionsBuilder<PlatformDbContext>(fixture.Options).AddInterceptors(counter).Options);

        var discovered = await repair.DiscoverEligibleRepairsAsync(T0.AddDays(25), 50, default, agent.TenantId);

        Assert.Equal(expired + 1, discovered.Count);
        Assert.Equal(1, counter.Count);
    }

    private sealed record KeptLog(StoreAgent Agent, BackupJob Job, Guid Full, Guid EarlyLog, Guid Kept, Guid LaterLog, Guid NewFull);

    private async Task<KeptLog> SeedKeptLogAsync()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, Keep(1));
        var full = await CompleteFullAsync(harness, store, agent, job, "kept-base", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var runs = new List<BackupRun> { full };
        foreach (var (name, hour, lsn) in new[] { ("early-log", 1, 10), ("kept-log", 2, 20), ("later-log", 3, 30) })
        {
            var at = T0.AddHours(hour);
            runs.Add(await CompleteLogAsync(store, agent, job, name, at,
                Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + lsn, last: ExactLsn + lsn + 10)));
        }
        runs.Add(await CompleteFullAsync(harness, store, agent, job, "next-full", T0.AddDays(2),
            Chain(T0.AddDays(2).AddMinutes(1), first: ExactLsn + 100, last: ExactLsn + 110)));
        var ids = new List<Guid>();
        foreach (var run in runs) ids.Add(await ArtifactIdAsync(harness, run.Id));
        return new KeptLog(agent, job, ids[0], ids[1], ids[2], ids[3], ids[4]);
    }

    [Fact]
    public async Task A_backup_kept_between_marking_and_the_delete_brings_its_full_back()
    {
        var seed = await SeedKeptLogAsync();
        var now = T0.AddDays(10);
        var due = now.AddHours(2);
        await ScanAsync(now);
        Assert.Equal([BackupReplicaStatus.DeletePending, BackupReplicaStatus.DeletePending], await StatusesAsync([seed.Full, seed.Kept]));

        var kept = await Retention().CancelDeleteAsync(seed.Agent.TenantId, seed.Kept, now.AddMinutes(10), default, Guid.NewGuid());
        await ClaimAndCompleteAsync(seed.Agent.TenantId, due);
        await ScanAsync(due);
        await ClaimAndCompleteAsync(seed.Agent.TenantId, due.AddHours(2));

        Assert.Equal(BackupArtifactCancelKind.Restored, kept.Kind);
        Assert.Equal(
            [BackupReplicaStatus.Available, BackupReplicaStatus.Available, BackupReplicaStatus.Available, BackupReplicaStatus.Deleted, BackupReplicaStatus.Available],
            await StatusesAsync([seed.Full, seed.EarlyLog, seed.Kept, seed.LaterLog, seed.NewFull]));
        Assert.Contains(await RangesAsync(seed.Agent.TenantId, seed.Job.Id, due), range => range.LatestAt == T0.AddHours(2).AddMinutes(1));
    }

    [Fact]
    public async Task Once_a_kept_backup_is_deleted_by_hand_the_rest_expires_as_usual()
    {
        var seed = await SeedKeptLogAsync();
        var now = T0.AddDays(10);
        await ScanAsync(now);
        await Retention().CancelDeleteAsync(seed.Agent.TenantId, seed.Kept, now, default, Guid.NewGuid());
        await ClaimAndCompleteAsync(seed.Agent.TenantId, now.AddHours(2));
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaOfAsync(seed.Full)).Status);

        var deleted = await Retention().RequestDeleteAsync(seed.Agent.TenantId, seed.Kept, Guid.NewGuid(), now.AddHours(3), default);
        await ScanAsync(now.AddHours(4));
        await ClaimAndCompleteAsync(seed.Agent.TenantId, now.AddDays(2));

        Assert.Equal(BackupArtifactDeleteKind.Requested, deleted.Kind);
        Assert.Equal([BackupReplicaStatus.Deleted, BackupReplicaStatus.Deleted, BackupReplicaStatus.Deleted, BackupReplicaStatus.Available],
            await StatusesAsync([seed.Full, seed.EarlyLog, seed.Kept, seed.NewFull]));
    }

    [Fact]
    public async Task The_job_detail_says_older_backups_are_kept_for_a_kept_backup_past_the_keep_time()
    {
        var seed = await SeedKeptLogAsync();
        var now = T0.AddDays(10);
        var store = new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(seed.Agent.TenantId));
        await ScanAsync(now);
        await ClaimAndCompleteAsync(seed.Agent.TenantId, now.AddHours(2));
        Assert.False((await store.GetJobAsync(seed.Agent.TenantId, seed.Job.Id, now.AddHours(3), default))!.OlderBackupsKept);

        var other = await SeedKeptLogAsync();
        await ScanAsync(now);
        await Retention().CancelDeleteAsync(other.Agent.TenantId, other.Kept, now, default, Guid.NewGuid());

        var detail = await new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(other.Agent.TenantId))
            .GetJobAsync(other.Agent.TenantId, other.Job.Id, now.AddHours(3), default);

        Assert.True(detail!.OlderBackupsKept);
    }

    private sealed class SelectCounter : DbCommandInterceptor
    {
        public int Count;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("SELECT", StringComparison.Ordinal)) Interlocked.Increment(ref Count);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Marking_a_job_with_a_kept_log_asks_no_query_per_backup()
    {
        var counts = new List<int>();
        foreach (var logs in new[] { 3, 30 })
        {
            await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
            {
                var store = harness.Store();
                var agent = await harness.AddAgentAsync();
                var job = await AddChainJobAsync(harness, agent, Keep(1));
                await CompleteFullAsync(harness, store, agent, job, "counted-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
                BackupRun? last = null;
                for (var index = 1; index <= logs; index++)
                {
                    var at = T0.AddMinutes(index * 5);
                    last = await CompleteLogAsync(store, agent, job, $"counted-log-{index}", at,
                        Chain(at.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + index * 10, last: ExactLsn + index * 10 + 10));
                }
                var newest = await ArtifactIdAsync(harness, last!.Id);
                await using (var context = harness.Database.CreatePlatformContext())
                {
                    await context.BackupArtifacts.Where(artifact => artifact.Id == newest)
                        .ExecuteUpdateAsync(update => update.SetProperty(artifact => artifact.RetentionPinnedAt, T0.AddDays(1)));
                }
                var counter = new SelectCounter();
                var options = new DbContextOptionsBuilder<PlatformDbContext>(harness.Database.Options).AddInterceptors(counter).Options;

                var marked = await new RetentionStoreFacade(options).ApplyExpiredRetentionAsync(T0.AddDays(10), 1000, default);

                Assert.Equal(0, marked.ReplicasMoved);
                counts.Add(counter.Count);
            });
        }

        Assert.Equal(counts[0], counts[1]);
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

    internal static async Task<BackupRun> CompleteFullAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain? chain = null)
    {
        var run = await harness.StartRunAsync(store, job, key, at);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteWithCentralAsync(store, claim, Success(at.AddMinutes(1), chain ?? Chain(at.AddMinutes(1))), at.AddMinutes(1));
        return run;
    }

    internal static async Task<BackupRun> CompleteLogAsync(RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain chain, IReadOnlyList<BackupReplicaResult>? replicas = null)
    {
        var started = await store.StartRunAsync(job.TenantId, job.Id, key, at, default, null, chain.BackupType);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteWithCentralAsync(store, claim, Success(at.AddMinutes(1), chain, replicas), at.AddMinutes(1));
        return started.Run!;
    }

    private async Task<IReadOnlyList<RestorePointRange>> RangesAsync(TenantId tenantId, Guid jobId, DateTimeOffset now)
    {
        var service = new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(tenantId)), new FixedTime(now));
        var resolution = await service.ListAsync(tenantId, new RestorePointQuery(jobId, T0.AddDays(-1), now), default);
        return [.. resolution.Paths.SelectMany(RestorePointResolver.Segments).Distinct().OrderBy(range => range.EarliestAt)];
    }

    private async Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimAndCompleteAsync(TenantId tenantId, DateTimeOffset at)
    {
        var store = new RetentionWorld(fixture).Store();
        var claims = await store.ClaimDueDeletionsAsync("test-node", at, TimeSpan.FromMinutes(5), 500, default);
        foreach (var claim in claims)
            Assert.True(await store.CompleteDeletionAsync(claim.ReplicaId, claim.LeaseToken, at, default));
        return claims;
    }

    internal static async Task<BackupJob> AddChainJobAsync(BackupStoreHarness harness, StoreAgent agent, BackupRetentionPolicy? retention = null,
        bool differentials = false, string provider = "central", string? missingProvider = null)
    {
        var connection = await BackupStoreHarness.EnsureConnectionAsync(harness.Database, agent.TenantId, provider);
        var configuration = new BackupConfiguration(DatabaseEngines.MsSql, "Database", "localhost", null, true, null,
            true, false, "default", "", false, "Preferred", "Preferred")
        { Destinations = [new BackupDestination(provider, connection.Id, true) { StorageExecutionLocation = BackupStorageExecutionLocation.Backend }] };
        if (missingProvider is not null)
        {
            var missing = new StorageConnection(Guid.NewGuid(), agent.TenantId, $"Missing {missingProvider}", missingProvider,
                StorageOwnership.TenantManaged, new Dictionary<string, string>(), false, T0);
            await using var seeding = harness.Database.CreatePlatformContext();
            seeding.StorageConnections.Add(missing);
            await seeding.SaveChangesAsync();
            configuration = configuration with
            {
                Destinations = [.. configuration.Destinations, new BackupDestination(missingProvider, missing.Id) { StorageExecutionLocation = BackupStorageExecutionLocation.Backend }]
            };
        }
        BackupSchedule Schedule() => BackupSchedule.Create(true, "0 * * * *", "UTC", null, T0);
        var plan = new[] { BackupPlanEntry.Create(BackupTypes.Full, Schedule()), BackupPlanEntry.Create(BackupTypes.TransactionLog, Schedule()) };
        if (differentials) plan = [.. plan, BackupPlanEntry.Create(BackupTypes.Differential, Schedule())];
        await using (var context = harness.Database.CreatePlatformContext())
        {
            foreach (var identifier in differentials ? new[] { "mssql.backup.log", "mssql.backup.differential" } : ["mssql.backup.log"])
            {
                if (!await context.AgentCapabilities.AnyAsync(capability => capability.AgentId == agent.AgentId && capability.Identifier == identifier))
                    context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                        identifier, BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            }
            await context.SaveChangesAsync();
        }

        return (await harness.Store().CreateJobAsync(new BackupJob(Guid.NewGuid(), agent.TenantId, $"Chain job {Guid.NewGuid():N}", agent.AgentId, configuration, T0,
            plan: plan, retentionPolicy: retention), default))!;
    }

    private static Completion Success(DateTimeOffset at, WireChain chain, IReadOnlyList<BackupReplicaResult>? replicas = null) =>
        new("Succeeded", null, new BackupArtifactResult(replicas?[0].SizeBytes ?? 100, BackupStoreHarness.SourceHash, BackupStoreHarness.ArtifactHash, "sha256", at,
            "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
            replicas ?? [new BackupReplicaResult("central", "default", "tenant/job/run/attempt/backup.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)],
            ChainMetadata: chain));

    internal static WireChain Chain(DateTimeOffset at, string type = BackupTypes.Full, decimal? first = null, decimal? last = null) => new()
    {
        SourceUtcOffsetMinutes = 0,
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

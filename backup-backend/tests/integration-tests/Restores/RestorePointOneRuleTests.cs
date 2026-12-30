using System.Data.Common;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WireChain = BackupPlatform.Contracts.Backups.BackupChainMetadata;

namespace BackupPlatform.IntegrationTests;

public sealed class RestorePointOneRuleTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly decimal Lsn = 123456789012345678901234m;
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    private sealed record World(BackupStoreHarness Harness, RunStoreFacade Store, StoreAgent Agent, BackupJob Job);

    [Fact]
    public async Task A_point_behind_several_logs_before_the_requested_range_is_listed()
    {
        var world = await WorldAsync();
        await FullAsync(world, "full", T0, Lsn);
        await LogAsync(world, "log-1", T0.AddHours(1), Lsn + 10, Lsn + 20);
        await LogAsync(world, "log-2", T0.AddHours(2), Lsn + 20, Lsn + 30);
        await LogAsync(world, "log-3", T0.AddHours(3), Lsn + 30, Lsn + 40);
        var now = T0.AddHours(4);
        var at = T0.AddHours(2).AddMinutes(30);

        var listing = await ListAsync(world, now, T0.AddHours(2).AddMinutes(10), now, at);

        Assert.True(listing.Target!.IsCovered);
        Assert.Equal(4, listing.Target.Members.Count);
    }

    [Fact]
    public async Task A_log_that_finishes_after_the_requested_range_covers_its_end()
    {
        var world = await WorldAsync();
        await FullAsync(world, "full", T0, Lsn);
        await LogAsync(world, "log-1", T0.AddHours(2), Lsn + 10, Lsn + 20);
        var now = T0.AddHours(4);

        var listing = await ListAsync(world, now, T0, T0.AddHours(1), T0.AddHours(1));

        Assert.True(listing.Target!.IsCovered);
    }

    [Fact]
    public async Task A_log_stamped_ahead_of_the_server_clock_is_the_latest_point()
    {
        var world = await WorldAsync();
        await FullAsync(world, "full", T0, Lsn);
        await LogAsync(world, "log-1", T0.AddHours(1), Lsn + 10, Lsn + 20);
        await LogAsync(world, "log-2", T0.AddHours(2), Lsn + 20, Lsn + 30);
        var now = T0.AddHours(2).AddSeconds(30);

        var listing = await new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(world.Agent.TenantId)), new FixedTime(now))
            .ListAsync(world.Agent.TenantId, new RestorePointQuery(world.Job.Id, T0, now, Latest: true), default);

        Assert.True(listing.Target!.IsCovered);
        Assert.Equal(T0.AddHours(2).AddMinutes(1), listing.Target.EffectiveAt);
    }

    [Fact]
    public async Task A_backup_that_waits_in_grace_is_offered_until_the_grace_time_ends()
    {
        var world = await WorldAsync();
        await FullAsync(world, "full", T0, Lsn);
        var log = await LogAsync(world, "log-1", T0.AddHours(1), Lsn + 10, Lsn + 20);
        var now = T0.AddHours(2);
        var deleted = await new RetentionWorld(fixture).Store().RequestDeleteAsync(world.Agent.TenantId, log, Guid.NewGuid(), now, default);
        Assert.Equal(BackupArtifactDeleteKind.Requested, deleted.Kind);

        var offered = await ListAsync(world, now, T0.AddDays(-1), now, T0.AddHours(1).AddMinutes(1));
        Assert.True(offered.Target!.IsCovered);
        await using var db = fixture.CreatePlatformContext();
        var deleteAfter = (await db.BackupReplicas.AsNoTracking().Where(replica => replica.ArtifactId == log)
            .Select(replica => replica.DeleteAfter).ToListAsync()).First()!.Value;
        await AssertNotOfferedAsync(world, deleteAfter, T0.AddHours(1).AddMinutes(1), T0.AddMinutes(1));
    }

    [Fact]
    public async Task A_point_whose_only_copy_can_be_downloaded_but_not_restored_is_not_offered()
    {
        var world = await WorldAsync("local");
        await FullAsync(world, "full", T0, Lsn);

        await AssertNotOfferedAsync(world, T0.AddHours(1), T0.AddMinutes(1), null);
    }

    [Fact]
    public async Task The_times_shown_from_the_cutoff_on_are_the_same_before_and_after_a_deletion()
    {
        var world = await WorldAsync(retention: RetentionKit.Policy(keepFor: TimeSpan.FromDays(10), grace: TimeSpan.FromHours(1)));
        var old = await FullAsync(world, "full-a", T0, Lsn);
        await LogAsync(world, "log-a", T0.AddDays(1), Lsn + 10, Lsn + 100);
        await FullAsync(world, "full-b", T0.AddDays(2), Lsn + 100);
        await LogAsync(world, "log-b", T0.AddDays(15), Lsn + 110, Lsn + 200);
        var now = T0.AddDays(20);
        var cutoff = now.AddDays(-10);
        var before = await ShownAsync(world, now, cutoff);

        await new RetentionWorld(fixture).Store().ApplyExpiredRetentionAsync(now, 1000, default);

        Assert.NotEmpty(before);
        Assert.Equal(before, await ShownAsync(world, now, cutoff));
        var afterGrace = now.AddHours(2);
        var listing = await ListAsync(world, afterGrace, T0, afterGrace, T0.AddMinutes(1));
        Assert.False(listing.Target!.IsCovered);
        Assert.DoesNotContain(listing.Paths, path => path.AnchorArtifactId == old);
    }

    [Fact]
    public async Task The_number_of_queries_for_the_list_does_not_grow_with_the_chains()
    {
        var world = await WorldAsync();
        await FullAsync(world, "full-1", T0, Lsn);
        var one = await CountAsync(world, T0.AddDays(1));
        await FullAsync(world, "full-2", T0.AddDays(1), Lsn + 100);
        await FullAsync(world, "full-3", T0.AddDays(2), Lsn + 200);
        await LogAsync(world, "log", T0.AddDays(3), Lsn + 210, Lsn + 220);

        Assert.Equal(one, await CountAsync(world, T0.AddDays(4)));
    }

    [Theory]
    [InlineData(BackupStorageExecutionLocation.Backend, true)]
    [InlineData(BackupStorageExecutionLocation.Agent, false)]
    public async Task A_job_without_a_chain_says_when_its_backups_can_only_be_downloaded(BackupStorageExecutionLocation location, bool onlyByDownload)
    {
        var harness = new BackupStoreHarness(fixture);
        var agent = await harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(harness, agent, executionLocation: location);
        await RetentionKit.SeedAsync(harness, agent, job, T0);

        var detail = await new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(agent.TenantId))
            .GetJobAsync(agent.TenantId, job.Id, T0.AddHours(1), default);

        Assert.Equal(onlyByDownload, detail!.RestoreOnlyByDownload);
    }

    private async Task<int> CountAsync(World world, DateTimeOffset now)
    {
        var counter = new CommandCounter();
        var options = new DbContextOptionsBuilder<PlatformDbContext>(fixture.Options).AddInterceptors(counter).Options;
        var store = new PostgreSqlRestorePointStore(options, new MutableTenantContext(world.Agent.TenantId));
        await new RestorePointService(store, new FixedTime(now))
            .ListAsync(world.Agent.TenantId, new RestorePointQuery(world.Job.Id, now.AddDays(-1), now), default);
        return counter.Count;
    }

    private async Task AssertNotOfferedAsync(World world, DateTimeOffset now, DateTimeOffset at, DateTimeOffset? stillOffered)
    {
        var listing = await ListAsync(world, now, T0.AddDays(-1), now, at);
        Assert.False(listing.Target!.IsCovered);
        var precheck = await new RestorePlanPrecheckService(
                new PostgreSqlRestorePlanPrecheckStore(fixture.Options, new MutableTenantContext(world.Agent.TenantId)), new FixedTime(now))
            .PrecheckAsync(world.Agent.TenantId, world.Job.Id, new RestorePlanPrecheckRequest(at), default);
        Assert.Equal(RestorePlanCheckOutcome.Invalid, precheck.Outcome);
        var detail = await new PostgreSqlBackupUiStore(fixture.Options, new MutableTenantContext(world.Agent.TenantId))
            .GetJobAsync(world.Agent.TenantId, world.Job.Id, now, default);
        Assert.Equal(stillOffered is null, detail!.RestoreOnlyByDownload);
        Assert.Equal(stillOffered is null, listing.RestoreOnlyByDownload);
        if (stillOffered is null) Assert.Null(detail.RestorableWindow);
        else Assert.Equal(stillOffered, detail!.RestorableWindow!.LatestAt);
    }

    private Task<RestorePointResolution> ListAsync(World world, DateTimeOffset now, DateTimeOffset from, DateTimeOffset to, DateTimeOffset? at = null) =>
        new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(world.Agent.TenantId)), new FixedTime(now))
            .ListAsync(world.Agent.TenantId, new RestorePointQuery(world.Job.Id, from, to, at), default);

    private async Task<List<RestorePointRange>> ShownAsync(World world, DateTimeOffset now, DateTimeOffset cutoff)
    {
        var listing = await ListAsync(world, now, T0, now);
        return [.. listing.Paths.SelectMany(RestorePointResolver.Segments).Where(range => range.LatestAt >= cutoff)
            .Select(range => range.EarliestAt < cutoff ? range with { EarliestAt = cutoff } : range)
            .Distinct().OrderBy(range => range.EarliestAt).ThenBy(range => range.LatestAt)];
    }

    private async Task<World> WorldAsync(string provider = StorageProviderTypes.Central, BackupRetentionPolicy? retention = null)
    {
        var harness = new BackupStoreHarness(fixture);
        var agent = await harness.AddAgentAsync();
        var job = await RetentionRestorePathTests.AddChainJobAsync(harness, agent, retention, provider: provider);
        return new(harness, harness.Store(), agent, job);
    }

    private static async Task<Guid> FullAsync(World world, string key, DateTimeOffset at, decimal first)
    {
        var run = await world.Harness.StartRunAsync(world.Store, world.Job, key, at);
        return await CompleteAsync(world, run.Id, at, Chain(at.AddMinutes(1), BackupTypes.Full, first, first + 10), key);
    }

    private static async Task<Guid> LogAsync(World world, string key, DateTimeOffset at, decimal first, decimal last)
    {
        var started = await world.Store.StartRunAsync(world.Job.TenantId, world.Job.Id, key, at, default, null, BackupTypes.TransactionLog);
        return await CompleteAsync(world, started.Run!.Id, at, Chain(at.AddMinutes(1), BackupTypes.TransactionLog, first, last), key);
    }

    private static async Task<Guid> CompleteAsync(World world, Guid runId, DateTimeOffset at, WireChain chain, string key)
    {
        var claim = (await BackupStoreHarness.ClaimAsync(world.Store, world.Agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(world.Store, claim, at);
        var done = at.AddMinutes(1);
        var provider = world.Job.Configuration.Destinations[0].StorageProvider;
        await BackupStoreHarness.CompleteWithCentralAsync(world.Store, claim, new BackupPlatform.Application.Backups.BackupCompletion("Succeeded", null,
            new BackupArtifactResult(100, BackupStoreHarness.SourceHash, BackupStoreHarness.ArtifactHash, "sha256", done,
                "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
                [new BackupReplicaResult(provider, "default", $"{world.Job.Id:N}/{key}.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", done, done)],
                ChainMetadata: chain)), done);
        await using var context = world.Harness.Database.CreatePlatformContext();
        return await (from artifact in context.BackupArtifacts
                      join attempt in context.BackupRunAttempts on artifact.AttemptId equals attempt.Id
                      where attempt.RunId == runId
                      select artifact.Id).SingleAsync();
    }

    private static WireChain Chain(DateTimeOffset at, string type, decimal first, decimal last) => new()
    {
        BackupType = type,
        FirstLsn = first,
        LastLsn = last,
        AnchorBaseLsn = Lsn - 1,
        DifferentialBaseLsn = Lsn - 2,
        DatabaseFamilyId = Family,
        RecoveryForkId = Fork,
        ForkPointLsn = Lsn - 3,
        BackupFinishedAt = at,
        LastValidRestoreTime = at,
        RecoveryModel = "Full",
        HasBulkLoggedData = false,
        IsCopyOnly = false,
        DatabaseName = "Database"
    };
}

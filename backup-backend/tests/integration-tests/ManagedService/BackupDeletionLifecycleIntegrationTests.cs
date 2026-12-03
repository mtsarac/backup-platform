using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.ManagedService.Administration;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests.ManagedService;

/// <summary>The post-expiry lifecycle against real PostgreSQL, driven with explicit clocks: warnings, deletion through the normal delete path, records, pause and reassignment.</summary>
public sealed class BackupDeletionLifecycleIntegrationTests
{
    private sealed record Setup(PostgreSqlFixture Db, QuotaWorld World, StoreAgent Agent, BackupJob Job, Guid ArtifactId, UserId Actor, PlanId Plan, UserId Member, DateTimeOffset End,
        PostgreSqlManagedServiceStore Store, PostgreSqlBackupDeletionService Service) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await Db.DisposeAsync();
    }

    // Each test owns a database: the service and the delete workers scan every tenant, so tenants of other tests must not exist.
    private static async Task<Setup> ArrangeAsync(TimeSpan grace)
    {
        var fixture = new PostgreSqlFixture();
        await fixture.InitializeAsync();
        var world = new QuotaWorld(fixture);
        var agent = await world.AgentAsync(subscribe: false);
        var job = await world.JobAsync(agent);
        var (_, artifactId) = await world.PublishAsync(world.RunStore(), agent, job, 1_000_000_000, [ReplicaSpec.Central], QuotaWorld.T0);
        var actor = await world.ActorAsync();
        var plan = await world.PlanAsync(5 * QuotaWorld.Gb);
        await using var seed = await AgentWorld.CreateAsync(fixture);
        var member = (await seed.SeedUserAsync()).UserId;
        await using (var context = fixture.CreatePlatformContext())
        {
            context.TenantMemberships.Add(new TenantMembership(agent.TenantId, member));
            await context.SaveChangesAsync();
        }
        var options = new BackupDeletionOptions(grace);
        var store = new PostgreSqlManagedServiceStore(world.Options(), world.Usage(), TimeProvider.System, options);
        var now = DateTimeOffset.UtcNow;
        var end = now.AddHours(1);
        Assert.Equal(ManagedServiceOutcome.Changed, (await store.AssignPlanAsync(agent.TenantId, plan, StorageLimitOverride.None, end, actor, now, default)).Outcome);
        return new Setup(fixture, world, agent, job, artifactId, actor, plan, member, end, store, new PostgreSqlBackupDeletionService(world.Options(), options));
    }

    private static async Task<BackupReplica> ReplicaAsync(Setup s)
    {
        await using var context = s.Db.CreatePlatformContext();
        return await context.BackupReplicas.AsNoTracking().SingleAsync(replica => replica.ArtifactId == s.ArtifactId);
    }

    private static async Task<List<(string Type, string DedupKey, string Days)>> WarningsAsync(Setup s)
    {
        await using var context = s.Db.CreatePlatformContext();
        var events = await context.NotificationEvents.AsNoTracking().Where(e => e.TenantId == s.Agent.TenantId && e.Type == "backup_deletion_warning").OrderBy(e => e.OccurredAt).ToListAsync();
        return [.. events.Select(e => (e.Type, e.DedupKey, e.Facts["daysLeft"]))];
    }

    [Fact]
    public async Task WarningsGoOutOnceAtThirtyAndSevenDaysThenBackupsAreDeletedThroughTheNormalPathAndRecorded()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var deadline = s.End.AddDays(90);

        Assert.Equal(new BackupDeletionReport(0, 0, 0), await s.Service.RunOnceAsync(s.End.AddDays(59), default));
        Assert.Equal(1, (await s.Service.RunOnceAsync(s.End.AddDays(61), default)).Warnings);
        Assert.Equal(0, (await s.Service.RunOnceAsync(s.End.AddDays(62), default)).Warnings);
        Assert.Equal(1, (await s.Service.RunOnceAsync(s.End.AddDays(84), default)).Warnings);
        Assert.Equal(0, (await s.Service.RunOnceAsync(s.End.AddDays(85), default)).Warnings);
        Assert.Equal(["29", "6"], (await WarningsAsync(s)).Select(w => w.Days).ToArray());
        await using (var context = s.Db.CreatePlatformContext())
        {
            // The tenant's administrators see both warnings in the app.
            Assert.Equal(2, await context.UserNotifications.AsNoTracking().CountAsync(n => n.UserId == s.Member));
        }

        Assert.Equal(0, (await s.Service.RunOnceAsync(deadline.AddMinutes(-1), default)).ArtifactsRequested);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaAsync(s)).Status);
        Assert.Equal(1, (await s.Service.RunOnceAsync(deadline, default)).ArtifactsRequested);
        var pending = await ReplicaAsync(s);
        Assert.Equal((BackupReplicaStatus.DeletePending, BackupDeleteReason.PlanExpired), (pending.Status, pending.DeleteReason));

        var retention = new PostgreSqlBackupRetentionPlatformStore(s.World.Options());
        var early = await retention.ClaimDueDeletionsAsync("test", deadline.AddMinutes(1), TimeSpan.FromMinutes(5), 10, default);
        Assert.Empty(early);
        var due = pending.DeleteAfter!.Value.AddMinutes(1);
        var claim = Assert.Single(await retention.ClaimDueDeletionsAsync("test", due, TimeSpan.FromMinutes(5), 10, default));
        Assert.True(await retention.CompleteDeletionAsync(claim.ReplicaId, claim.LeaseToken, due, default));

        Assert.Equal(1, (await s.Service.RunOnceAsync(due, default)).Recorded);
        Assert.Equal(0, (await s.Service.RunOnceAsync(due.AddMinutes(1), default)).Recorded);
        await using var read = s.Db.CreatePlatformContext();
        var record = await read.BackupDeletionRecords.AsNoTracking().SingleAsync(r => r.ArtifactId == s.ArtifactId);
        Assert.Equal((s.Agent.TenantId.Value, s.Job.Id, 1_000_000_000L, "subscription_expired"), (record.TenantId, record.JobId, record.SizeBytes, record.Reason));
        Assert.Equal(due.UtcDateTime, record.DeletedAt.UtcDateTime, TimeSpan.FromMilliseconds(1));
        Assert.True(record.CreatedAt > DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task TenantDeletionRequestsPhysicalRemovalOnlyAfterTheArtifactGracePeriod()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var now = DateTimeOffset.UtcNow;
        await using (var context = s.Db.CreatePlatformContext())
        {
            (await context.Tenants.SingleAsync(t => t.Id == s.Agent.TenantId)).RequestDeletion(now);
            await context.SaveChangesAsync();
        }

        Assert.Equal(1, (await s.Service.RunOnceAsync(now, default)).ArtifactsRequested);
        var replica = await ReplicaAsync(s);
        Assert.Equal(BackupReplicaStatus.DeletePending, replica.Status);
        var retention = new PostgreSqlBackupRetentionPlatformStore(s.World.Options());
        Assert.Empty(await retention.ClaimDueDeletionsAsync("test", replica.DeleteAfter!.Value.AddTicks(-1), TimeSpan.FromMinutes(5), 10, default));
        Assert.Single(await retention.ClaimDueDeletionsAsync("test", replica.DeleteAfter.Value.AddSeconds(1), TimeSpan.FromMinutes(5), 10, default));
    }

    [Fact]
    public async Task TheDeadlineCanBeShortenedInATestEnvironmentAndWarningsScaleWithIt()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromHours(9));

        Assert.Equal(0, (await s.Service.RunOnceAsync(s.End.AddHours(5), default)).Warnings);
        Assert.Equal(1, (await s.Service.RunOnceAsync(s.End.AddHours(6.5), default)).Warnings);
        Assert.Equal(1, (await s.Service.RunOnceAsync(s.End.AddHours(8.5), default)).Warnings);
        Assert.Equal(1, (await s.Service.RunOnceAsync(s.End.AddHours(9), default)).ArtifactsRequested);
    }

    [Fact]
    public async Task AssigningAPackageBeforeAnyDeletionBeginsClearsTheDeadlineAndTakesPendingDeletionsBack()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var deadline = s.End.AddDays(90);
        Assert.Equal(1, (await s.Service.RunOnceAsync(deadline, default)).ArtifactsRequested);
        Assert.Equal(BackupReplicaStatus.DeletePending, (await ReplicaAsync(s)).Status);

        var reassigned = await s.Store.AssignPlanAsync(s.Agent.TenantId, s.Plan, StorageLimitOverride.None, null, s.Actor, deadline.AddMinutes(1), default);

        Assert.Equal(ManagedServiceOutcome.Changed, reassigned.Outcome);
        var replica = await ReplicaAsync(s);
        Assert.Equal((BackupReplicaStatus.Available, null), (replica.Status, replica.DeleteReason));
        Assert.Null((await s.Store.GetBackupDeletionStateAsync(s.Agent.TenantId, deadline.AddDays(1), default))!.Deadline);
        Assert.Equal(new BackupDeletionReport(0, 0, 0), await s.Service.RunOnceAsync(deadline.AddDays(400), default));
    }

    [Fact]
    public async Task APausedTenantIsNeverDeletedAndResumingLetsTheDeletionProceed()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var deadline = s.End.AddDays(90);

        await s.Store.SetBackupDeletionPausedAsync(s.Agent.TenantId, true, s.Actor, deadline.AddDays(-1), default);
        Assert.Equal(new BackupDeletionReport(0, 0, 0), await s.Service.RunOnceAsync(deadline.AddDays(10), default));
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaAsync(s)).Status);

        await s.Store.SetBackupDeletionPausedAsync(s.Agent.TenantId, false, s.Actor, deadline.AddDays(11), default);
        Assert.Equal(1, (await s.Service.RunOnceAsync(deadline.AddDays(11), default)).ArtifactsRequested);
        Assert.Equal(BackupReplicaStatus.DeletePending, (await ReplicaAsync(s)).Status);

        // Pausing while the grace period is still running takes the pending deletion back.
        await s.Store.SetBackupDeletionPausedAsync(s.Agent.TenantId, true, s.Actor, deadline.AddDays(11).AddMinutes(1), default);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaAsync(s)).Status);
        var retention = new PostgreSqlBackupRetentionPlatformStore(s.World.Options());
        Assert.Empty(await retention.ClaimDueDeletionsAsync("test", deadline.AddDays(30), TimeSpan.FromMinutes(5), 10, default));
    }
}

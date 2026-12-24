#pragma warning disable EF1002
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Infrastructure.Platform;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.ManagedService.Administration;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests.ManagedService;

public sealed class BackupDeletionLifecycleIntegrationTests
{
    private sealed record Setup(PostgreSqlFixture Db, QuotaWorld World, StoreAgent Agent, BackupJob Job, Guid ArtifactId, UserId Actor, PlanId Plan, UserId Member, DateTimeOffset End,
        PostgreSqlManagedServiceStore Store, PostgreSqlBackupDeletionService Service) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await Db.DisposeAsync();
    }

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
            Assert.Equal(2, await context.UserNotifications.AsNoTracking().CountAsync(n => n.UserId == s.Member));
        }

        Assert.Equal(0, (await s.Service.RunOnceAsync(deadline.AddMinutes(-1), default)).ArtifactsRequested);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaAsync(s)).Status);
        Assert.Equal(1, (await s.Service.RunOnceAsync(deadline, default)).ArtifactsRequested);
        var pending = await ReplicaAsync(s);
        Assert.Equal((BackupReplicaStatus.DeletePending, BackupDeleteReason.PlanExpired), (pending.Status, pending.DeleteReason));

        var retention = new PostgreSqlBackupRetentionPlatformStore(s.World.Options(), DelegateProbe.AllStored, clock: CallerRetentionClock.Instance);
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
        var retention = new PostgreSqlBackupRetentionPlatformStore(s.World.Options(), DelegateProbe.AllStored, clock: CallerRetentionClock.Instance);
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
    public async Task AssigningASmallerPackageRestoresOnlyTheNewestBackupsThatFitAndLeavesTheRestPending()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var newest = new List<Guid>();
        var older = new List<Guid> { s.ArtifactId };
        foreach (var day in new[] { 1, 2, 3 })
        {
            var (_, id) = await s.World.PublishAsync(s.World.RunStore(), s.Agent, s.Job, 2 * QuotaWorld.Gb, [ReplicaSpec.Central], QuotaWorld.T0.AddDays(day));
            (day >= 2 ? newest : older).Add(id);
        }
        var deadline = s.End.AddDays(90);
        Assert.Equal(4, (await s.Service.RunOnceAsync(deadline, default)).ArtifactsRequested);

        var reassigned = await s.Store.AssignPlanAsync(s.Agent.TenantId, s.Plan, StorageLimitOverride.None, null, s.Actor, deadline.AddMinutes(1), default);

        Assert.Equal(ManagedServiceOutcome.Changed, reassigned.Outcome);
        await using var read = s.Db.CreatePlatformContext();
        var statuses = await read.BackupReplicas.AsNoTracking().ToDictionaryAsync(replica => replica.ArtifactId, replica => replica.Status);
        Assert.All(newest, id => Assert.Equal(BackupReplicaStatus.Available, statuses[id]));
        Assert.All(older, id => Assert.Equal(BackupReplicaStatus.DeletePending, statuses[id]));
        await s.World.AssertUsedAsync(s.Agent.TenantId, 4 * QuotaWorld.Gb);
        await s.World.AssertNoDriftAsync(s.Agent.TenantId);
    }

    [Fact]
    public async Task PausingDeletionRestoresOnlyTheNewestBackupsThatFitThePackageAndLeavesTheRestPending()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var newest = new List<Guid>();
        var older = new List<Guid> { s.ArtifactId };
        foreach (var day in new[] { 1, 2, 3 })
        {
            var (_, id) = await s.World.PublishAsync(s.World.RunStore(), s.Agent, s.Job, 2 * QuotaWorld.Gb, [ReplicaSpec.Central], QuotaWorld.T0.AddDays(day));
            (day >= 2 ? newest : older).Add(id);
        }
        var deadline = s.End.AddDays(90);
        Assert.Equal(4, (await s.Service.RunOnceAsync(deadline, default)).ArtifactsRequested);

        await s.Store.SetBackupDeletionPausedAsync(s.Agent.TenantId, true, s.Actor, deadline.AddMinutes(1), default);

        await using var read = s.Db.CreatePlatformContext();
        var statuses = await read.BackupReplicas.AsNoTracking().ToDictionaryAsync(replica => replica.ArtifactId, replica => replica.Status);
        Assert.All(newest, id => Assert.Equal(BackupReplicaStatus.Available, statuses[id]));
        Assert.All(older, id => Assert.Equal(BackupReplicaStatus.DeletePending, statuses[id]));
        await s.World.AssertUsedAsync(s.Agent.TenantId, 4 * QuotaWorld.Gb);
        await s.World.AssertNoDriftAsync(s.Agent.TenantId);
    }

    [Fact]
    public async Task PausingDeletionAfterThePackageWasRemovedRestoresNothing()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var removedAt = s.End.AddMinutes(-30);
        Assert.Equal(ManagedServiceOutcome.Changed, (await s.Store.RemoveAsync(s.Agent.TenantId, s.Actor, removedAt, default)).Outcome);
        var deadline = removedAt.AddDays(90);
        Assert.Equal(1, (await s.Service.RunOnceAsync(deadline, default)).ArtifactsRequested);

        await s.Store.SetBackupDeletionPausedAsync(s.Agent.TenantId, true, s.Actor, deadline.AddMinutes(1), default);

        Assert.Equal(BackupReplicaStatus.DeletePending, (await ReplicaAsync(s)).Status);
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

        await s.Store.SetBackupDeletionPausedAsync(s.Agent.TenantId, true, s.Actor, deadline.AddDays(11).AddMinutes(1), default);
        Assert.Equal(BackupReplicaStatus.Available, (await ReplicaAsync(s)).Status);
        var retention = new PostgreSqlBackupRetentionPlatformStore(s.World.Options(), DelegateProbe.AllStored, clock: CallerRetentionClock.Instance);
        Assert.Empty(await retention.ClaimDueDeletionsAsync("test", deadline.AddDays(30), TimeSpan.FromMinutes(5), 10, default));
    }

    private sealed class MemorySecrets : ISecretStore, ISecretCiphertextRepository
    {
        public Dictionary<string, string> Values { get; } = [];
        public Dictionary<string, string> Recoverable { get; } = [];
        public bool FailListing { get; set; }
        public ValueTask<SecretValue> ResolveAsync(SecretReference reference, CancellationToken cancellationToken) => ValueTask.FromResult(new SecretValue(Values[reference.Name]));
        public Task SetAsync(SecretReference reference, SecretValue value, CancellationToken cancellationToken) { Values[reference.Name] = value.Reveal(); return Task.CompletedTask; }
        public Task<bool> DeleteAsync(SecretReference reference, CancellationToken cancellationToken) => DeleteAsync(reference.Name, cancellationToken);
        public Task<bool> DestroyAsync(SecretReference reference, CancellationToken cancellationToken) => DestroyAsync(reference.Name, cancellationToken);
        public Task<bool> ExistsAsync(SecretReference reference, CancellationToken cancellationToken) => Task.FromResult(Values.ContainsKey(reference.Name));
        public Task<string?> GetAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Values.GetValueOrDefault(name));
        public Task SetAsync(string name, string ciphertext, CancellationToken cancellationToken) { Values[name] = ciphertext; return Task.CompletedTask; }
        public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken)
        {
            if (Values.Remove(name, out var value)) Recoverable[name] = value;
            return Task.FromResult(value is not null);
        }
        public Task<bool> DestroyAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Values.Remove(name) | Recoverable.Remove(name));
        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken) =>
            FailListing ? throw new SecretUnavailableException() : Task.FromResult<IReadOnlyList<string>>(Values.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public async Task ABackendReplicaWhoseDeleteStoppedRetryingIsShownAndCanBeForceFinished()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var secrets = new MemorySecrets();
        var platform = new PostgreSqlPlatformAdministrationStore(s.World.Options());
        var purge = new PostgreSqlTenantPurgeService(s.World.Options(), secrets, secrets);
        string name;
        await using (var context = s.Db.CreatePlatformContext())
        {
            var tenant = await context.Tenants.SingleAsync(t => t.Id == s.Agent.TenantId);
            name = tenant.Name;
            tenant.RequestDeletion(DateTimeOffset.UtcNow);
            await context.SaveChangesAsync();
        }
        Assert.Equal(1, (await s.Service.RunOnceAsync(DateTimeOffset.UtcNow, default)).ArtifactsRequested);
        var retention = new PostgreSqlBackupRetentionPlatformStore(s.World.Options(), DelegateProbe.AllStored, clock: CallerRetentionClock.Instance);
        var due = (await ReplicaAsync(s)).DeleteAfter!.Value.AddMinutes(1);
        var first = Assert.Single(await retention.ClaimDueDeletionsAsync("test", due, TimeSpan.FromMinutes(5), 10, default));
        Assert.True(await retention.FailDeletionAsync(first.ReplicaId, first.LeaseToken, due, BackupDeleteFailureCodes.AccessDenied, due.AddHours(1), default));
        Assert.Equal(PlatformChangeOutcome.DeletionNotReady, await platform.ForceFinishTenantDeletionAsync(s.Agent.TenantId, name, s.Actor, due, default));

        var stoppedAt = due.AddHours(1);
        var last = Assert.Single(await retention.ClaimDueDeletionsAsync("test", stoppedAt, TimeSpan.FromMinutes(5), 10, default));
        Assert.True(await retention.FailDeletionAsync(last.ReplicaId, last.LeaseToken, stoppedAt, BackupDeleteFailureCodes.AccessDenied, null, default));

        var status = await platform.GetTenantDeletionAsync(s.Agent.TenantId, default);
        Assert.Equal((0, 0, 1, 1, 0), (status!.Deleted, status.Waiting, status.Stopped, status.Retryable, status.Unverified));
        var stopped = Assert.Single((await platform.ListTenantDeletionReplicasAsync(s.Agent.TenantId, new ListQuery(), TenantDeletionReplicaStates.Stopped, default)).Value!.Items);
        Assert.Equal((first.ReplicaId, true, BackupDeleteFailureCodes.AccessDenied), (stopped.ReplicaId, stopped.CanRetry, stopped.FailureCode));
        Assert.Empty((await platform.ListTenantDeletionReplicasAsync(s.Agent.TenantId, new ListQuery(), TenantDeletionReplicaStates.Waiting, default)).Value!.Items);
        Assert.Empty((await platform.ListTenantDeletionReplicasAsync(s.Agent.TenantId, new ListQuery(Search: "no-such-file"), null, default)).Value!.Items);

        Assert.Equal(PlatformChangeOutcome.ReplicaNotFound, await platform.RetryTenantDeletionReplicaAsync(s.Agent.TenantId, Guid.NewGuid(), s.Actor, stoppedAt, default));
        Assert.Equal(PlatformChangeOutcome.Changed, await platform.RetryTenantDeletionReplicaAsync(s.Agent.TenantId, first.ReplicaId, s.Actor, stoppedAt, default));
        Assert.Equal(PlatformChangeOutcome.ReplicaNotRetryable, await platform.RetryTenantDeletionReplicaAsync(s.Agent.TenantId, first.ReplicaId, s.Actor, stoppedAt, default));
        Assert.Equal(1, (await platform.GetTenantDeletionAsync(s.Agent.TenantId, default))!.Waiting);
        await using (var context = s.Db.CreatePlatformContext())
        {
            var audit = await context.AuditEvents.SingleAsync(entry => entry.TenantId == s.Agent.TenantId && entry.Action == AuditActions.BackupReplicaDeleteRetryRequested);
            Assert.Equal((s.Actor, AuditActorKind.PlatformAdmin, first.ReplicaId.ToString("D")), (audit.ActorUserId, audit.ActorKind, audit.TargetId));
        }
        var again = Assert.Single(await retention.ClaimDueDeletionsAsync("test", stoppedAt, TimeSpan.FromMinutes(5), 10, default));
        Assert.True(await retention.FailDeletionAsync(again.ReplicaId, again.LeaseToken, stoppedAt, BackupDeleteFailureCodes.AccessDenied, null, default));
        Assert.Equal(1, (await platform.RetryStoppedTenantDeletionAsync(s.Agent.TenantId, s.Actor, stoppedAt, default)).Value!.Retried);
        await using (var context = s.Db.CreatePlatformContext())
        {
            var audit = await context.AuditEvents.SingleAsync(entry => entry.TenantId == s.Agent.TenantId && entry.Action == AuditActions.TenantDeletionRetryRequested);
            Assert.Equal((s.Actor, "{\"replicas\":1}"), (audit.ActorUserId, audit.DetailsJson.Replace(" ", "")));
        }
        var last2 = Assert.Single(await retention.ClaimDueDeletionsAsync("test", stoppedAt, TimeSpan.FromMinutes(5), 10, default));
        Assert.True(await retention.FailDeletionAsync(last2.ReplicaId, last2.LeaseToken, stoppedAt, BackupDeleteFailureCodes.AccessDenied, null, default));

        Assert.Equal(PlatformChangeOutcome.Changed, await platform.ForceFinishTenantDeletionAsync(s.Agent.TenantId, name, s.Actor, stoppedAt, default));
        Assert.NotNull((await ReplicaAsync(s)).DeleteAbandonedAt);
        Assert.Equal(TenantPurgeOutcome.Completed, await purge.CompleteAsync(s.Agent.TenantId, name, true, s.Actor, stoppedAt, default));
    }

    [Theory]
    [InlineData("pending", true)]
    [InlineData("failed", true)]
    [InlineData("stopped", true)]
    [InlineData("expired_lease", true)]
    [InlineData("live_lease", false)]
    [InlineData("quarantined", true)]
    public async Task TenantDeletionTakesOverEveryCopyThatIsNotDeletedYet(string state, bool takenOver)
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var now = DateTimeOffset.UtcNow;
        var later = now.AddDays(10);
        await using (var context = s.Db.CreatePlatformContext())
        {
            var artifact = await context.BackupArtifacts.Include(a => a.Replicas).SingleAsync(a => a.Id == s.ArtifactId);
            var replica = artifact.Replicas.Single();
            if (state == "quarantined")
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE backup_replicas SET "Status" = 'Quarantined', "VerificationState" = 'Unverified', "VerifiedAt" = NULL WHERE "Id" = {replica.Id}
                    """);
            else
            {
                artifact.RequestDelete(now, null);
                var due = replica.DeleteAfter!.Value;
                if (state != "pending")
                {
                    Assert.True(replica.BeginDelete(Guid.NewGuid(), "node", state == "live_lease" ? later : due,
                        state == "live_lease" ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(5)));
                    if (state is "failed" or "stopped")
                        Assert.True(replica.FailDelete(replica.DeleteLeaseToken!.Value, due, BackupDeleteFailureCodes.AccessDenied,
                            state == "failed" ? due.AddDays(30) : null));
                }
                await context.SaveChangesAsync();
            }
            (await context.Tenants.SingleAsync(t => t.Id == s.Agent.TenantId)).RequestDeletion(now);
            await context.SaveChangesAsync();
        }

        await s.Service.RunOnceAsync(later, default);
        var taken = await ReplicaAsync(s);
        await s.Service.RunOnceAsync(later.AddMinutes(1), default);

        Assert.Equal(takenOver ? BackupDeleteReason.TenantDeleted : BackupDeleteReason.Manual, taken.DeleteReason);
        Assert.Equal(takenOver ? BackupReplicaStatus.DeletePending : BackupReplicaStatus.Deleting, taken.Status);
        Assert.Equal(taken.DeleteAfter, (await ReplicaAsync(s)).DeleteAfter);
    }

    private static async Task<string> RequestAndDeleteReplicasAsync(Setup s)
    {
        var now = DateTimeOffset.UtcNow;
        string name;
        await using (var context = s.Db.CreatePlatformContext())
        {
            var tenant = await context.Tenants.SingleAsync(t => t.Id == s.Agent.TenantId);
            name = tenant.Name;
            tenant.RequestDeletion(now);
            await context.SaveChangesAsync();
        }
        Assert.Equal(1, (await s.Service.RunOnceAsync(now, default)).ArtifactsRequested);
        var retention = new PostgreSqlBackupRetentionPlatformStore(s.World.Options(), DelegateProbe.AllStored, clock: CallerRetentionClock.Instance);
        var due = (await ReplicaAsync(s)).DeleteAfter!.Value.AddMinutes(1);
        var claim = Assert.Single(await retention.ClaimDueDeletionsAsync("test", due, TimeSpan.FromMinutes(5), 10, default));
        Assert.True(await retention.CompleteDeletionAsync(claim.ReplicaId, claim.LeaseToken, due, default));
        return name;
    }

    [Fact]
    public async Task CompletingTenantDeletionDestroysWrapKeysIrreversiblyAndOnlySoftDeletesOtherSecrets()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var secrets = new MemorySecrets();
        await new TenantWrapKeyStoreFacade(s.World.Options(), secrets, TimeProvider.System).EnsureActiveAsync(s.Agent.TenantId, default);
        var wrapKeyReference = Assert.Single(secrets.Values.Keys);
        var agentSecret = $"dbc-{s.Agent.AgentId.Value:N}-aaaaaaaaaaaa";
        secrets.Values[agentSecret] = "x";
        var purge = new PostgreSqlTenantPurgeService(s.World.Options(), secrets, secrets);
        var name = await RequestAndDeleteReplicasAsync(s);

        Assert.Equal(TenantPurgeOutcome.Completed, await purge.CompleteAsync(s.Agent.TenantId, name, false, s.Actor, DateTimeOffset.UtcNow, default));

        Assert.DoesNotContain(wrapKeyReference, secrets.Values.Keys);
        Assert.DoesNotContain(wrapKeyReference, secrets.Recoverable.Keys);
        Assert.Contains(agentSecret, secrets.Recoverable.Keys);
    }

    [Fact]
    public async Task CompletingTenantDeletionLeavesNoTenantRowsOrSecretsAndKeepsSharedAccountsAndAudit()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var secrets = new MemorySecrets();
        var purge = new PostgreSqlTenantPurgeService(s.World.Options(), secrets, secrets);
        var agentSecret = $"dbc-{s.Agent.AgentId.Value:N}-aaaaaaaaaaaa";
        var foreignSecret = $"dbc-{Guid.NewGuid():N}-bbbbbbbbbbbb";
        secrets.Values[agentSecret] = "x";
        secrets.Values[foreignSecret] = "y";
        secrets.Values["connection-secret"] = "z";
        await s.Db.ExecuteAsync($"UPDATE storage_connections SET \"SecretReference\" = 'connection-secret', \"SecretUpdatedAt\" = now() WHERE \"TenantId\" = '{s.Agent.TenantId.Value}'");
        await using var seed = await AgentWorld.CreateAsync(s.Db);
        var shared = (await seed.SeedUserAsync()).UserId;
        var referenced = (await seed.SeedUserAsync()).UserId;
        var other = await seed.AddTenantAsync();
        await using (var context = s.Db.CreatePlatformContext())
        {
            context.TenantMemberships.AddRange(new TenantMembership(s.Agent.TenantId, shared), new TenantMembership(other.Id, shared), new TenantMembership(s.Agent.TenantId, referenced));
            await context.SaveChangesAsync();
        }
        await s.Db.ExecuteAsync($"""
            INSERT INTO tenant_subscriptions ("Id", "TenantId", "PlanId", "Status", "StartsAt", "EndsAt", "StorageLimitOverrideKind", "StorageLimitOverrideBytes", "AssignedByUserId", "CreatedAt", "UpdatedAt")
            VALUES (gen_random_uuid(), '{other.Id.Value}', '{s.Plan.Value}', 1, now(), NULL, 0, NULL, '{referenced.Value}', now(), now())
            """);
        var name = await RequestAndDeleteReplicasAsync(s);

        Assert.Equal(TenantPurgeOutcome.Completed, await purge.CompleteAsync(s.Agent.TenantId, name, false, s.Actor, DateTimeOffset.UtcNow, default));

        await using var read = s.Db.CreatePlatformContext();
        var tables = await read.Database.SqlQueryRaw<string>(
            "SELECT DISTINCT table_name AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND column_name = 'TenantId'").ToListAsync();
        Assert.Contains("backup_artifacts", tables);
        Assert.Contains("agents", tables);
        foreach (var table in tables.Where(table => table is not ("audit_events" or "tenants")))
            Assert.Equal(0, await read.Database.SqlQueryRaw<long>($"SELECT count(*) AS \"Value\" FROM \"{table}\" WHERE \"TenantId\" = {{0}}", s.Agent.TenantId.Value).SingleAsync());
        Assert.False(await read.Tenants.AnyAsync(t => t.Id == s.Agent.TenantId));
        Assert.False(await read.Users.AnyAsync(u => u.Id == s.Member));
        Assert.True(await read.Users.AnyAsync(u => u.Id == shared));
        Assert.Equal(1, await read.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM tenant_memberships WHERE \"UserId\" = {0}", shared.Value).SingleAsync());
        var tombstone = await read.Users.SingleAsync(u => u.Id == referenced);
        Assert.Equal(("Deleted account", true), (tombstone.DisplayName, tombstone.IsManuallyDisabled));
        Assert.Equal(0, await read.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM password_credentials WHERE \"UserId\" = {0}", referenced.Value).SingleAsync());
        Assert.Contains(foreignSecret, secrets.Values.Keys);
        Assert.DoesNotContain(agentSecret, secrets.Values.Keys);
        Assert.DoesNotContain("connection-secret", secrets.Values.Keys);
        Assert.Single(await read.AuditEvents.Where(e => e.TenantId == s.Agent.TenantId && e.Action == "tenant.deleted").ToListAsync());
        Assert.True(await read.AuditEvents.AnyAsync(e => e.TenantId == s.Agent.TenantId && e.Action == "backup_deletion.requested"));
    }

    [Fact]
    public async Task CompletingTenantDeletionRemovesRepairRefusalsWithTheTenant()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        await using (var context = s.Db.CreatePlatformContext())
        {
            context.ReplicaRepairRefusals.Add(new ReplicaRepairRefusal(Guid.NewGuid(), s.Agent.TenantId, s.ArtifactId, Guid.Empty,
                "google-drive", "quota_exceeded", DateTimeOffset.UtcNow));
            await context.SaveChangesAsync();
        }

        var secrets = new MemorySecrets();
        var purge = new PostgreSqlTenantPurgeService(s.World.Options(), secrets, secrets);
        var name = await RequestAndDeleteReplicasAsync(s);

        Assert.Equal(TenantPurgeOutcome.Completed, await purge.CompleteAsync(s.Agent.TenantId, name, false, s.Actor, DateTimeOffset.UtcNow, default));

        await using var read = s.Db.CreatePlatformContext();
        Assert.Equal(0, await read.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM replica_repair_refusals WHERE \"TenantId\" = {0}", s.Agent.TenantId.Value).SingleAsync());
        Assert.False(await read.Tenants.AnyAsync(t => t.Id == s.Agent.TenantId));
    }

    [Fact]
    public async Task UnverifiableDatabaseCredentialsBlockEvenAForcedCompletion()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var secrets = new MemorySecrets { FailListing = true };
        var agentSecret = $"dbc-{s.Agent.AgentId.Value:N}-aaaaaaaaaaaa";
        secrets.Values[agentSecret] = "x";
        var purge = new PostgreSqlTenantPurgeService(s.World.Options(), secrets, secrets);
        var name = await RequestAndDeleteReplicasAsync(s);

        Assert.Equal(TenantPurgeOutcome.ConfirmationMismatch, await purge.CompleteAsync(s.Agent.TenantId, "wrong", false, s.Actor, DateTimeOffset.UtcNow, default));
        Assert.Equal(TenantPurgeOutcome.SecretsUnverifiable, await purge.CompleteAsync(s.Agent.TenantId, name, false, s.Actor, DateTimeOffset.UtcNow, default));
        Assert.Equal(TenantPurgeOutcome.SecretsUnverifiable, await purge.CompleteAsync(s.Agent.TenantId, name, true, s.Actor, DateTimeOffset.UtcNow, default));
        await using (var still = s.Db.CreatePlatformContext())
        {
            Assert.True(await still.Tenants.AnyAsync(t => t.Id == s.Agent.TenantId));
            Assert.True(await still.Agents.AnyAsync(a => a.TenantId == s.Agent.TenantId));
        }
        Assert.Contains(agentSecret, secrets.Values.Keys);

        secrets.FailListing = false;
        Assert.Equal(TenantPurgeOutcome.Completed, await purge.CompleteAsync(s.Agent.TenantId, name, true, s.Actor, DateTimeOffset.UtcNow, default));
        Assert.DoesNotContain(agentSecret, secrets.Values.Keys);
    }

    [Fact]
    public async Task CompletionWaitsForReplicasToBeDeleted()
    {
        await using var s = await ArrangeAsync(TimeSpan.FromDays(90));
        var secrets = new MemorySecrets();
        var purge = new PostgreSqlTenantPurgeService(s.World.Options(), secrets, secrets);
        string name;
        await using (var context = s.Db.CreatePlatformContext())
        {
            var tenant = await context.Tenants.SingleAsync(t => t.Id == s.Agent.TenantId);
            name = tenant.Name;
            tenant.RequestDeletion(DateTimeOffset.UtcNow);
            await context.SaveChangesAsync();
        }
        Assert.Equal(TenantPurgeOutcome.ReplicasPending, await purge.CompleteAsync(s.Agent.TenantId, name, false, s.Actor, DateTimeOffset.UtcNow, default));
    }
}

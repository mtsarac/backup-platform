using BackupPlatform.Application.Lists;
using System.Text.Json;
using BackupPlatform.Domain.Audit;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Platform;
using static BackupPlatform.IntegrationTests.AgentReplicaDeletionTestKit;

namespace BackupPlatform.IntegrationTests;

public sealed class AgentReplicaDeletionServiceTests
{
    [Fact]
    public async Task ForceFinishRecordsTheOfflineReplicaWithoutClaimingTheBytesAreGone()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            var actor = new UserId(Guid.NewGuid());
            var platform = new PostgreSqlPlatformAdministrationStore(world.DbOptions());
            string name;
            await using (var context = world.Harness.Database.CreatePlatformContext())
            {
                var tenant = await context.Tenants.SingleAsync(t => t.Id == seed.Backup.TenantId);
                name = tenant.Name;
                tenant.RequestDeletion(clock.GetUtcNow());
                await context.SaveChangesAsync();
            }
            await RequestAsync(world, seed);
            Assert.Equal(PlatformChangeOutcome.DeletionNotReady, await platform.ForceFinishTenantDeletionAsync(seed.Backup.TenantId, name, actor, Due.AddSeconds(-1), default));
            await DispatchAsync(world, clock);
            var status = await platform.GetTenantDeletionAsync(seed.Backup.TenantId, default);
            Assert.Equal(1, status!.Waiting);
            Assert.Equal(seed.Backup.ReplicaId, Assert.Single((await platform.ListTenantDeletionReplicasAsync(seed.Backup.TenantId, new ListQuery(), null, default)).Value!.Items).ReplicaId);
            Assert.Equal(PlatformChangeOutcome.Changed, await platform.ForceFinishTenantDeletionAsync(seed.Backup.TenantId, name, actor, Due, default));
            var replica = await world.ReplicaAsync(seed.Backup.ReplicaId);
            Assert.NotNull(replica.DeleteAbandonedAt);
            Assert.Null(replica.DeletedAt);
            Assert.True(world.Exists(seed.Backup.Key));
            await using var read = world.Harness.Database.CreatePlatformContext();
            var audit = Assert.Single(await read.AuditEvents.Where(e => e.Action == "tenant.deletion_replica_abandoned").ToListAsync());
            Assert.Contains(seed.Backup.Key, audit.DetailsJson);
        });
    }

    [Fact]
    public async Task TheDeletionCopyListPagesWithStoppedCopiesFirst()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await world.SeedAsync();
            var second = await world.SeedMoreAsync(seed, RetentionServiceWorld.Accepted.AddSeconds(1));
            var third = await world.SeedMoreAsync(seed, RetentionServiceWorld.Accepted.AddSeconds(2));
            await using (var context = world.Harness.Database.CreatePlatformContext())
            {
                foreach (var id in new[] { second.ReplicaId, third.ReplicaId })
                {
                    var replica = await context.BackupReplicas.SingleAsync(item => item.Id == id);
                    var token = Guid.NewGuid();
                    Assert.True(replica.TakeForTeardown(Due, BackupDeleteReason.Manual, TimeSpan.Zero));
                    Assert.True(replica.BeginDelete(token, "test", Due, TimeSpan.FromMinutes(5)));
                    Assert.True(replica.FailDelete(token, Due, BackupDeleteFailureCodes.AccessDenied, null));
                    if (id == second.ReplicaId) Assert.True(replica.AbandonDelete(Due));
                }
                (await context.Tenants.SingleAsync(tenant => tenant.Id == seed.Agent.TenantId)).RequestDeletion(Due);
                await context.SaveChangesAsync();
            }
            var platform = new PostgreSqlPlatformAdministrationStore(world.DbOptions());

            var status = await platform.GetTenantDeletionAsync(seed.Agent.TenantId, default);
            Assert.Equal((0, 1, 1, 1, 1), (status!.Deleted, status.Waiting, status.Stopped, status.Retryable, status.Unverified));
            var all = (await platform.ListTenantDeletionReplicasAsync(seed.Agent.TenantId, new ListQuery(SortField: "fileName"), null, default)).Value!.Items;
            var names = new[] { seed.Backup.Key, second.Key, third.Key }.Select(key => key[(key.LastIndexOf('/') + 1)..]).ToList();
            Assert.Equal(names.Order(StringComparer.Ordinal), all.Select(item => item.FileName).Order(StringComparer.Ordinal));
            var folder = seed.Backup.Key[..seed.Backup.Key.IndexOf('/')];
            Assert.DoesNotContain(names, name => name.Contains(folder, StringComparison.OrdinalIgnoreCase));
            Assert.Empty((await platform.ListTenantDeletionReplicasAsync(seed.Agent.TenantId, new ListQuery(Search: folder + "/"), null, default)).Value!.Items);
            Assert.NotEmpty((await platform.ListTenantDeletionReplicasAsync(seed.Agent.TenantId, new ListQuery(Search: names[0]), null, default)).Value!.Items);

            var first = await platform.ListTenantDeletionReplicasAsync(seed.Agent.TenantId, new ListQuery(PageSize: 2), null, default);
            var last = await platform.ListTenantDeletionReplicasAsync(seed.Agent.TenantId, new ListQuery(Page: 2, PageSize: 2), null, default);

            Assert.Equal(3, first.Value!.TotalCount);
            Assert.Equal([third.ReplicaId, seed.Backup.ReplicaId], first.Value!.Items.Select(item => item.ReplicaId));
            Assert.Equal(second.ReplicaId, Assert.Single(last.Value!.Items).ReplicaId);
        });
    }

    [Fact]
    public async Task ForceFinishRefusesAnActiveAgentDeletionLease()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            string name;
            await using (var context = world.Harness.Database.CreatePlatformContext())
            {
                var tenant = await context.Tenants.SingleAsync(t => t.Id == seed.Backup.TenantId);
                name = tenant.Name;
                tenant.RequestDeletion(clock.GetUtcNow());
                await context.SaveChangesAsync();
            }
            await ClaimAsync(world, seed, clock);
            var platform = new PostgreSqlPlatformAdministrationStore(world.DbOptions());
            Assert.Equal(PlatformChangeOutcome.DeletionNotReady, await platform.ForceFinishTenantDeletionAsync(seed.Backup.TenantId, name, new UserId(Guid.NewGuid()), Due, default));
            Assert.Null((await world.ReplicaAsync(seed.Backup.ReplicaId)).DeleteAbandonedAt);
        });
    }

    [Fact]
    public async Task RevokedOwnerStopsDispatchWithoutClaimingDeletionOrReleasingStorage()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            await RequestAsync(world, seed);
            await using (var context = world.Harness.Database.CreatePlatformContext())
            {
                var agent = await context.Agents.SingleAsync(entity => entity.Id == seed.Agent.AgentId);
                agent.Revoke();
                await context.SaveChangesAsync();
            }
            await DispatchAsync(world, clock);
            var failed = await world.ReplicaAsync(seed.Backup.ReplicaId);
            Assert.Equal(BackupReplicaStatus.DeleteFailed, failed.Status);
            Assert.Equal(BackupDeleteFailureCodes.AgentRevoked, failed.DeleteFailureCode);
            Assert.Null(failed.DeleteNextAttemptAt);
            Assert.Null(failed.DeletedAt);
            Assert.Equal(0, failed.DeleteAttempts);
            Assert.True(BackupReplicaStorage.Occupies(failed.Status));
            Assert.True(world.Exists(seed.Backup.Key));
            Assert.Contains(seed.Backup.Key, await world.Store().FindReferencedKeysAsync("local", [seed.Backup.Key], default));
            var actor = Guid.NewGuid();
            Assert.Equal(BackupReplicaAbandonKind.Abandoned,
                (await world.Store().AbandonDeleteAsync(seed.Backup.TenantId, seed.Backup.ArtifactId, failed.Id, actor, clock.GetUtcNow(), default)).Kind);
            Assert.Equal(clock.GetUtcNow(), (await world.ReplicaAsync(failed.Id)).DeleteAbandonedAt);
            Assert.Equal(BackupReplicaAbandonKind.NotEligible,
                (await world.Store().AbandonDeleteAsync(seed.Backup.TenantId, seed.Backup.ArtifactId, failed.Id, actor, clock.GetUtcNow(), default)).Kind);
            clock.Advance(TimeSpan.FromDays(3));
            await DispatchAsync(world, clock);
            await using var verify = world.Harness.Database.CreatePlatformContext();
            Assert.Single(await verify.AuditEvents.Where(entry => entry.TargetId == failed.Id.ToString("D") && entry.Action == AuditActions.BackupReplicaPhysicalDeleteFailed).ToListAsync());
        });
    }

    [Fact]
    public async Task AbandonRejectsActiveLeaseAndStopsNetworkDeniedRetriesWithoutReleasingStorage()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            var task = await ClaimAsync(world, seed, clock);
            var actor = Guid.NewGuid();
            var store = world.Store(Options);
            Assert.Equal(BackupReplicaAbandonKind.NotEligible,
                (await store.AbandonDeleteAsync(seed.Backup.TenantId, seed.Backup.ArtifactId, task.ReplicaId, actor, clock.GetUtcNow(), default)).Kind);
            Assert.Equal(BackupMutationResult.Accepted,
                await Service(world, clock).CompleteAsync(AgentReplicaDeletionTestKit.Identity(seed.Agent), task.ReplicaId, Failure(task, DeleteReplicaFailureCodes.NetworkDenied), default));
            Assert.Equal(BackupReplicaAbandonKind.Abandoned,
                (await store.AbandonDeleteAsync(seed.Backup.TenantId, seed.Backup.ArtifactId, task.ReplicaId, actor, clock.GetUtcNow(), default)).Kind);
            Assert.Equal(BackupReplicaAbandonKind.NotEligible,
                (await store.AbandonDeleteAsync(seed.Backup.TenantId, seed.Backup.ArtifactId, task.ReplicaId, actor, clock.GetUtcNow(), default)).Kind);
            var failed = await world.ReplicaAsync(task.ReplicaId);
            Assert.Equal(BackupReplicaStatus.DeleteFailed, failed.Status);
            Assert.Equal(DeleteReplicaFailureCodes.NetworkDenied, failed.DeleteFailureCode);
            Assert.Null(failed.DeleteNextAttemptAt);
            Assert.Equal(clock.GetUtcNow(), failed.DeleteAbandonedAt);
            Assert.Null(failed.DeletedAt);
            Assert.True(BackupReplicaStorage.Occupies(failed.Status));
            Assert.True(world.Exists(seed.Backup.Key));
            Assert.Contains(seed.Backup.Key, await store.FindReferencedKeysAsync("local", [seed.Backup.Key], default));
            clock.Advance(TimeSpan.FromDays(3));
            await DispatchAsync(world, clock);
            Assert.Null(await Service(world, clock).ClaimAsync(AgentReplicaDeletionTestKit.Identity(seed.Agent), default));
            await using var context = world.Harness.Database.CreatePlatformContext();
            var audit = Assert.Single(await context.AuditEvents.Where(entry => entry.TargetId == task.ReplicaId.ToString("D") && entry.Action == AuditActions.BackupReplicaDeleteAbandoned).ToListAsync());
            Assert.Equal(actor, audit.ActorUserId.Value);
            using var details = JsonDocument.Parse(audit.DetailsJson);
            Assert.False(details.RootElement.GetProperty("absenceVerified").GetBoolean());
            Assert.Equal(DeleteReplicaFailureCodes.NetworkDenied, details.RootElement.GetProperty("failureCode").GetString());
        });
    }

    [Fact]
    public async Task OfflineDispatchIsDurableVisibleAndNeverPerformsBackendPhysicalIo()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world, policy: RetentionKit.Policy(keepFor: TimeSpan.FromMinutes(59) - TimeSpan.FromSeconds(1), grace: TimeSpan.FromMinutes(1)));
            var newer = await RetentionKit.SeedAsync(world.Harness, seed.Agent, seed.Job, RetentionServiceWorld.Accepted.AddSeconds(1));
            world.Place(newer.Key);
            var clock = new MutableClock(Due.AddMinutes(-1));
            await using (var online = world.Harness.Database.CreatePlatformContext())
                await online.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO agent_connectivity ("AgentId", "TenantId", "LastSeenAt") VALUES ({seed.Agent.AgentId.Value}, {seed.Agent.TenantId.Value}, {Due})
                    """);
            var marked = await world.Service("expiry", clock, options: Options).RunCycleAsync(default);
            Assert.Equal(1, marked.ReplicasMarkedForDeletion);
            var pending = await world.ReplicaAsync(seed.Backup.ReplicaId);
            Assert.Equal(BackupReplicaStatus.DeletePending, pending.Status);
            Assert.Equal(BackupDeleteReason.RetentionExpired, pending.DeleteReason);
            Assert.Equal(Due, pending.DeleteAfter);
            RetentionServiceWorld.SetClock(clock, Due);
            Assert.Null(await Service(world, clock).ClaimAsync(AgentReplicaDeletionTestKit.Identity(seed.Agent), default));
            await DispatchAsync(world, clock);
            var replica = await world.ReplicaAsync(seed.Backup.ReplicaId);
            Assert.Equal(BackupStorageExecutionLocation.Agent, replica.ExecutionLocation);
            Assert.Equal(seed.Agent.AgentId.Value, replica.OwningAgentId);
            Assert.Equal(BackupReplicaStatus.Deleting, replica.Status);
            Assert.True(replica.WaitingForAgent);
            Assert.Equal(DeleteReplicaFailureCodes.AgentUnavailable, replica.DeleteFailureCode);
            Assert.Equal(Due + Options.DeleteRetryInitialDelay, replica.DeleteNextAttemptAt);
            Assert.NotNull(replica.DeleteOperationId);
            Assert.Null(replica.DeleteLeaseToken);
            Assert.Equal(0, replica.DeleteAttempts);
            Assert.True(world.Exists(seed.Backup.Key));
            var visible = await world.Artifacts(clock).GetAsync(seed.Backup.TenantId, seed.Backup.ArtifactId, default);
            Assert.NotNull(visible);
            var view = Assert.Single(visible.Replicas);
            Assert.Equal("Deleting", view.Status);
            Assert.Equal("Agent", view.DeletionExecutor);
            Assert.True(view.WaitingForAgent);
            Assert.Equal(DeleteReplicaFailureCodes.AgentUnavailable, view.DeleteFailureCode);
            Assert.Empty(await world.Store(Options).ClaimDueDeletionsAsync("other-backend", Due, Options.DeleteLeaseDuration, 100, default));
            for (var cycle = 0; cycle < 3; cycle++)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                await DispatchAsync(world, clock);
                var unchanged = await world.ReplicaAsync(seed.Backup.ReplicaId);
                Assert.Equal(replica.DeleteOperationId, unchanged.DeleteOperationId);
                Assert.Equal(replica.DeleteNextAttemptAt, unchanged.DeleteNextAttemptAt);
                Assert.Equal(0, unchanged.DeleteAttempts);
            }
            RetentionServiceWorld.SetClock(clock, replica.DeleteNextAttemptAt!.Value);
            await DispatchAsync(world, clock);
            var rechecked = await world.ReplicaAsync(seed.Backup.ReplicaId);
            Assert.True(rechecked.WaitingForAgent);
            Assert.Equal(replica.DeleteOperationId, rechecked.DeleteOperationId);
            Assert.InRange(rechecked.DeleteNextAttemptAt!.Value - clock.GetUtcNow(), Options.DeleteRetryInitialDelay, Options.DeleteRetryMaxDelay);
            Assert.Equal(0, world.Storage.TotalDeleteCalls);
            Assert.True(world.Exists(seed.Backup.Key));
        });
    }

    [Fact]
    public async Task AgentPollClaimsPromptlyAndSnapshotUsesPersistedRunOwnershipAndUnexpandedBasePrefix()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            await RequestAsync(world, seed);
            await DispatchAsync(world, clock);
            var dispatchedOperation = (await world.ReplicaAsync(seed.Backup.ReplicaId)).DeleteOperationId;
            await using (var context = world.Harness.Database.CreatePlatformContext())
            {
                var job = await context.BackupJobs.FindAsync(seed.Job.Id);
                job!.Reconfigure(BackupStoreHarness.Configuration("local", BackupStorageExecutionLocation.Backend) with { StoragePrefix = "changed" });
                await context.SaveChangesAsync();
            }
            clock.Advance(TimeSpan.FromSeconds(1));
            var service = Service(world, clock);
            var task = await service.ClaimAsync(AgentReplicaDeletionTestKit.Identity(seed.Agent), default);
            Assert.NotNull(task);
            Assert.Equal(dispatchedOperation, task.OperationId);
            Assert.Equal(seed.Backup.ReplicaId, task.ReplicaId);
            Assert.Equal(seed.Agent.TenantId.Value, task.TenantId);
            Assert.Equal(seed.Agent.AgentId.Value, task.AgentId);
            Assert.Equal(seed.Backup.JobId, task.JobId);
            Assert.Equal(seed.Backup.RunId, task.RunId);
            Assert.Equal(seed.Backup.AttemptId, task.AttemptId);
            Assert.Equal("local", task.StorageProvider);
            Assert.Equal("local", task.StorageTarget);
            Assert.Equal(seed.Backup.Key, task.StorageKey);
            Assert.Equal("managed/base", task.StoragePrefix);
            Assert.Equal(clock.GetUtcNow() + Options.DeleteLeaseDuration, task.LeaseExpiresAt);
            Assert.NotEqual(Guid.Empty, task.OperationId);
            Assert.NotEqual(Guid.Empty, task.LeaseToken);
            Assert.Null(await Service(world, clock).ClaimAsync(AgentReplicaDeletionTestKit.Identity(seed.Agent), default));
            var claimed = await world.ReplicaAsync(task.ReplicaId);
            Assert.False(claimed.WaitingForAgent);
            Assert.Null(claimed.DeleteFailureCode);
            Assert.Null(claimed.DeleteNextAttemptAt);
            Assert.Equal(task.OperationId, claimed.DeleteOperationId);
            Assert.Equal(task.LeaseToken, claimed.DeleteLeaseToken);
            Assert.Equal(1, claimed.DeleteAttempts);
        });
    }

    [Theory]
    [InlineData("vol2", true)]
    [InlineData("local", true)]
    [InlineData("Not A Volume", false)]
    public async Task OnlyDefaultOrNamedLocalVolumeTargetsAreClaimable(string target, bool claimable)
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            await using (var context = world.Harness.Database.CreatePlatformContext())
                await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.ExecuteSqlInterpolatedAsync(context.Database,
                    $"UPDATE backup_replicas SET \"StorageTarget\" = {target} WHERE \"Id\" = {seed.Backup.ReplicaId}");
            var clock = new MutableClock(Due);
            await RequestAsync(world, seed);
            await DispatchAsync(world, clock);
            var claim = await Service(world, clock).ClaimAsync(AgentReplicaDeletionTestKit.Identity(seed.Agent), default);
            if (!claimable) { Assert.Null(claim); return; }
            Assert.NotNull(claim);
            Assert.Equal(target, claim.StorageTarget);
        });
    }

    [Fact]
    public async Task RenewalExtendsBackendClockLeaseAndFencesWrongOperationTokenAndExpiredHolder()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            var task = await ClaimAsync(world, seed, clock);
            var identity = AgentReplicaDeletionTestKit.Identity(seed.Agent);
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.Null(await Service(world, clock).RenewAsync(identity, task.ReplicaId, Lease(task) with { OperationId = Guid.NewGuid() }, default));
            Assert.Null(await Service(world, clock).RenewAsync(identity, task.ReplicaId, Lease(task) with { LeaseToken = Guid.NewGuid() }, default));
            Assert.Equal(task.LeaseExpiresAt, (await world.ReplicaAsync(task.ReplicaId)).DeleteLeaseExpiresAt);
            var renewed = await Service(world, clock).RenewAsync(identity, task.ReplicaId, Lease(task), default);
            Assert.NotNull(renewed);
            Assert.Equal(clock.GetUtcNow() + Options.DeleteLeaseDuration, renewed.LeaseExpiresAt);
            RetentionServiceWorld.SetClock(clock, task.LeaseExpiresAt);
            Assert.Null(await Service(world, clock).ClaimAsync(identity, default));
            RetentionServiceWorld.SetClock(clock, renewed.LeaseExpiresAt);
            Assert.Null(await Service(world, clock).RenewAsync(identity, task.ReplicaId, Lease(task), default));
            Assert.Equal(BackupMutationResult.Conflict, await Service(world, clock).CompleteAsync(identity, task.ReplicaId, Success(task), default));
        });
    }

    [Fact]
    public async Task CrashedClaimIsRedeliveredWithStableOperationAndFreshTokenAndAlreadyAbsentSuccessFencesStaleCompletion()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            var first = await ClaimAsync(world, seed, clock);
            File.Delete(world.PathOf(seed.Backup.Key));
            Assert.False(world.Exists(seed.Backup.Key));
            RetentionServiceWorld.SetClock(clock, first.LeaseExpiresAt);
            var identity = AgentReplicaDeletionTestKit.Identity(seed.Agent);
            var second = await Service(world, clock).ClaimAsync(identity, default);
            Assert.NotNull(second);
            Assert.Equal(first.ReplicaId, second.ReplicaId);
            Assert.Equal(first.OperationId, second.OperationId);
            Assert.NotEqual(first.LeaseToken, second.LeaseToken);
            Assert.Null(await Service(world, clock).RenewAsync(identity, first.ReplicaId, Lease(first), default));
            Assert.Equal(BackupMutationResult.Conflict, await Service(world, clock).CompleteAsync(identity, first.ReplicaId, Success(first), default));
            Assert.Equal(BackupMutationResult.Accepted, await Service(world, clock).CompleteAsync(identity, second.ReplicaId, Success(second), default));
            var deleted = await world.ReplicaAsync(second.ReplicaId);
            Assert.Equal(BackupReplicaStatus.Deleted, deleted.Status);
            Assert.Equal(clock.GetUtcNow(), deleted.DeletedAt);
            Assert.Equal(2, deleted.DeleteAttempts);
            Assert.Equal(BackupArtifactState.Deleted, (await world.ArtifactAsync(seed.Backup.ArtifactId)).State);
            Assert.Equal(BackupMutationResult.Conflict, await Service(world, clock).CompleteAsync(identity, first.ReplicaId, Success(first), default));
            Assert.Equal(0, world.Storage.TotalDeleteCalls);
        });
    }

    [Fact]
    public async Task WrongTenantAgentReplicaOperationOrTokenCannotRenewOrCompleteAnOwnedClaim()
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            var task = await ClaimAsync(world, seed, clock);
            var identity = AgentReplicaDeletionTestKit.Identity(seed.Agent);
            var otherTenant = await world.Harness.AddAgentAsync();
            var otherAgent = await world.Harness.AddAgentToAsync(seed.Agent.TenantId);
            var strangers = new[] { AgentReplicaDeletionTestKit.Identity(otherTenant), identity with { AgentId = otherAgent }, identity with { TenantId = otherTenant.TenantId } };
            foreach (var stranger in strangers)
            {
                Assert.Null(await Service(world, clock).ClaimAsync(stranger, default));
                Assert.Null(await Service(world, clock).RenewAsync(stranger, task.ReplicaId, Lease(task), default));
                Assert.Equal(BackupMutationResult.NotFound, await Service(world, clock).CompleteAsync(stranger, task.ReplicaId, Success(task), default));
            }
            foreach (var invalid in new[] { Success(task) with { OperationId = Guid.NewGuid() }, Success(task) with { LeaseToken = Guid.NewGuid() } })
                Assert.Equal(BackupMutationResult.Conflict, await Service(world, clock).CompleteAsync(identity, task.ReplicaId, invalid, default));
            Assert.Equal(BackupMutationResult.NotFound, await Service(world, clock).CompleteAsync(identity, Guid.NewGuid(), Success(task), default));
            var unchanged = await world.ReplicaAsync(task.ReplicaId);
            Assert.Equal(BackupReplicaStatus.Deleting, unchanged.Status);
            Assert.Equal(task.OperationId, unchanged.DeleteOperationId);
            Assert.Equal(task.LeaseToken, unchanged.DeleteLeaseToken);
            Assert.Null(unchanged.DeletedAt);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DeleteReplicaFailureCodes.AccessDenied)]
    [InlineData(DeleteReplicaFailureCodes.IoError)]
    public async Task ExactDuplicateSuccessAndFailureReceiptsAreAcceptedButChangedOutcomesConflict(string? code)
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            var task = await ClaimAsync(world, seed, clock);
            var identity = AgentReplicaDeletionTestKit.Identity(seed.Agent);
            var completion = code is null ? Success(task) : Failure(task, code);
            Assert.Equal(BackupMutationResult.Accepted, await Service(world, clock).CompleteAsync(identity, task.ReplicaId, completion, default));
            var first = await world.ReplicaAsync(task.ReplicaId);
            clock.Advance(TimeSpan.FromDays(1));
            Assert.Equal(BackupMutationResult.Accepted, await Service(world, clock).CompleteAsync(identity, task.ReplicaId, completion, default));
            var changed = code is null ? Failure(task, DeleteReplicaFailureCodes.IoError) : Success(task);
            Assert.Equal(BackupMutationResult.Conflict, await Service(world, clock).CompleteAsync(identity, task.ReplicaId, changed, default));
            if (code is not null)
                Assert.Equal(BackupMutationResult.Conflict, await Service(world, clock).CompleteAsync(identity, task.ReplicaId, Failure(task, DeleteReplicaFailureCodes.Unexpected), default));
            var duplicate = await world.ReplicaAsync(task.ReplicaId);
            Assert.Equal(first.Status, duplicate.Status);
            Assert.Equal(first.DeletedAt, duplicate.DeletedAt);
            Assert.Equal(first.DeleteFailureCode, duplicate.DeleteFailureCode);
            Assert.Equal(first.DeleteNextAttemptAt, duplicate.DeleteNextAttemptAt);
            Assert.Equal(1, duplicate.DeleteAttempts);
        });
    }

    [Theory]
    [InlineData(DeleteReplicaFailureCodes.AccessDenied)]
    [InlineData(DeleteReplicaFailureCodes.InvalidLocation)]
    [InlineData(DeleteReplicaFailureCodes.StorageTargetUnknown)]
    public async Task NonretryableFailureStaysFailedWithoutAnyAutomaticDispatch(string code)
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            var task = await ClaimAsync(world, seed, clock);
            Assert.Equal(BackupMutationResult.Accepted, await Service(world, clock).CompleteAsync(AgentReplicaDeletionTestKit.Identity(seed.Agent), task.ReplicaId, Failure(task, code), default));
            var failed = await world.ReplicaAsync(task.ReplicaId);
            Assert.Equal(BackupReplicaStatus.DeleteFailed, failed.Status);
            Assert.Null(failed.DeleteNextAttemptAt);
            clock.Advance(TimeSpan.FromDays(365));
            await DispatchAsync(world, clock);
            Assert.Null(await Service(world, clock).ClaimAsync(AgentReplicaDeletionTestKit.Identity(seed.Agent), default));
            var terminal = await world.ReplicaAsync(task.ReplicaId);
            Assert.Equal(BackupReplicaStatus.DeleteFailed, terminal.Status);
            Assert.Equal(code, terminal.DeleteFailureCode);
            Assert.Equal(task.OperationId, terminal.DeleteOperationId);
            Assert.Equal(1, terminal.DeleteAttempts);
        });
    }

    [Theory]
    [InlineData(DeleteReplicaFailureCodes.IoError)]
    [InlineData(DeleteReplicaFailureCodes.NetworkDenied)]
    public async Task RetryableFailureWaitsForConfiguredBackoffThenRedispatchesWithFreshFencing(string code)
    {
        await RetentionServiceWorld.RunAsync(async world =>
        {
            var seed = await SeedAsync(world);
            var clock = new MutableClock(Due);
            var task = await ClaimAsync(world, seed, clock);
            var identity = AgentReplicaDeletionTestKit.Identity(seed.Agent);
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                Assert.Equal(BackupMutationResult.Accepted, await Service(world, clock).CompleteAsync(identity, task.ReplicaId, Failure(task, code), default));
                var failed = await world.ReplicaAsync(task.ReplicaId);
                Assert.Equal(BackupReplicaStatus.DeleteFailed, failed.Status);
                Assert.Equal(code, failed.DeleteFailureCode);
                await using (var context = world.Harness.Database.CreatePlatformContext())
                {
                    var events = await context.AuditEvents.Where(e => e.TargetId == task.ReplicaId.ToString("D") && e.Action == AuditActions.BackupReplicaPhysicalDeleteFailed).ToListAsync();
                    Assert.Equal(attempt, events.Count);
                    Assert.All(events, entry =>
                    {
                        using var details = JsonDocument.Parse(entry.DetailsJson);
                        Assert.Equal(code, details.RootElement.GetProperty("failureCode").GetString());
                        Assert.Equal("retry_scheduled", details.RootElement.GetProperty("result").GetString());
                    });
                }
                var expectedDelay = TimeSpan.FromSeconds(Math.Min(40, 10 * Math.Pow(2, attempt - 1)));
                Assert.Equal(clock.GetUtcNow() + expectedDelay, failed.DeleteNextAttemptAt);
                RetentionServiceWorld.SetClock(clock, failed.DeleteNextAttemptAt!.Value.AddMilliseconds(-1));
                await DispatchAsync(world, clock);
                Assert.Null(await Service(world, clock).ClaimAsync(identity, default));
                RetentionServiceWorld.SetClock(clock, failed.DeleteNextAttemptAt.Value);
                await DispatchAsync(world, clock);
                var next = await Service(world, clock).ClaimAsync(identity, default);
                Assert.NotNull(next);
                Assert.Equal(task.OperationId, next.OperationId);
                Assert.NotEqual(task.LeaseToken, next.LeaseToken);
                Assert.Equal(BackupMutationResult.Conflict, await Service(world, clock).CompleteAsync(identity, task.ReplicaId, Failure(task, code), default));
                task = next;
            }
            Assert.Equal(5, (await world.ReplicaAsync(task.ReplicaId)).DeleteAttempts);
            Assert.Equal(0, world.Storage.TotalDeleteCalls);
        });
    }
}

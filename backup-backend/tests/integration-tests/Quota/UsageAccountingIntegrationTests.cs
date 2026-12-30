using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.ManagedService.Administration;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Quota;

namespace BackupPlatform.IntegrationTests.Quota;

public sealed class UsageAccountingIntegrationTests(PostgreSqlFixture database) : IClassFixture<PostgreSqlFixture>
{
    private const long Gb = QuotaWorld.Gb;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    private static readonly DateTimeOffset Due = QuotaWorld.T0.AddDays(2);
    private readonly QuotaWorld _world = new(database);

    [Fact]
    public async Task OneArtifactOnThreeProvidersCountsOnceLogicallyAndThreeTimesPhysically()
    {
        var agent = await _world.AgentAsync(10 * Gb);
        var job = await _world.JobAsync(agent);
        await _world.PublishCopiesAsync(agent, job, 2 * Gb, UsageTestKit.AllThree);

        await _world.AssertUsedAsync(agent.TenantId, 2 * Gb);
        await _world.AssertOracleAsync(agent.TenantId, 2 * Gb, 6 * Gb);

        var physical = await _world.CreatePolicyAsync(QuotaAccountingMode.PhysicalReplicaBytes);
        await _world.AssignAsync(agent.TenantId, await _world.PlanAsync(10 * Gb, physical.Key));

        var stored = await _world.StoredUsageAsync(agent.TenantId);
        Assert.NotNull(stored);
        Assert.Equal(6 * Gb, stored.UsedBytes);
        Assert.Equal(physical.Id, stored.PolicyId);
        Assert.Equal(QuotaAccountingMode.PhysicalReplicaBytes, stored.AccountingMode);
        await _world.AssertUsedAsync(agent.TenantId, 6 * Gb);
        await _world.AssertOracleAsync(agent.TenantId, 2 * Gb, 6 * Gb);

        await _world.AssignAsync(agent.TenantId, await _world.PlanAsync(10 * Gb));
        await _world.AssertUsedAsync(agent.TenantId, 2 * Gb);
        Assert.Equal(QuotaPolicy.DefaultId, (await _world.StoredUsageAsync(agent.TenantId))!.PolicyId);
    }

    [Fact]
    public async Task ChangingThePolicyOfAPlanRecomputesItsTenantsWithoutAnyCodeChange()
    {
        var (agent, policy) = await _world.TenantOnPolicyAsync(QuotaAccountingMode.LogicalArtifactBytes, null);
        var job = await _world.JobAsync(agent);
        await _world.PublishCopiesAsync(agent, job, 2 * Gb, UsageTestKit.AllThree);
        await _world.PublishCopiesAsync(agent, job, Gb, ReplicaSpec.SftpLike);
        await _world.AssertUsedAsync(agent.TenantId, 3 * Gb);
        var actor = await _world.ActorAsync();

        var change = await _world.PolicyStore().UpdateAsync(policy.Id, new QuotaPolicyValues(
            $"Usage policy {policy.Key}", QuotaAccountingMode.PhysicalReplicaBytes, 80, 90, true), actor, DateTimeOffset.UtcNow, default);

        Assert.Equal(ManagedServiceOutcome.Changed, change.Outcome);
        Assert.Equal(2, change.Value!.Policy.Version);
        Assert.Equal(1, change.Value.TenantsRecalculated);
        var stored = await _world.StoredUsageAsync(agent.TenantId);
        Assert.Equal(2, stored!.PolicyVersion);
        Assert.Equal(7 * Gb, stored.UsedBytes);

        var rebuilt = await _world.Usage().RebuildAsync(agent.TenantId, actor, DateTimeOffset.UtcNow, default);
        Assert.Equal(7 * Gb, rebuilt!.UsedBytes);
        Assert.Equal(2, rebuilt.PolicyVersion);
        await _world.AssertUsedAsync(agent.TenantId, 7 * Gb);
        await _world.AssertOracleAsync(agent.TenantId, 2 * Gb, 2 * Gb, "central");
        await _world.AssertOracleAsync(agent.TenantId, 3 * Gb, 7 * Gb);

        var audit = Assert.Single(await _world.AuditAsync("quota_policy.changed", policy.Id.Value.ToString("D")));
        var details = UsageTestKit.DetailsOf(audit);
        Assert.Equal(1, details.GetProperty("previousVersion").GetInt32());
        Assert.Equal(2, details.GetProperty("version").GetInt32());
        Assert.Equal("LogicalArtifactBytes", details.GetProperty("previousAccountingMode").GetString());
        Assert.Equal("PhysicalReplicaBytes", details.GetProperty("accountingMode").GetString());
        Assert.Empty(await _world.AuditOfTenantUsageAsync("tenant_storage_usage.reconcile_corrected", agent.TenantId));
    }

    [Fact]
    public async Task ChangingThePolicyReferenceOfAPlanRecomputesTheTenantsSubscribedToIt()
    {
        var logical = await _world.CreatePolicyAsync(QuotaAccountingMode.LogicalArtifactBytes);
        var physical = await _world.CreatePolicyAsync(QuotaAccountingMode.PhysicalReplicaBytes);
        var plan = new Plan(
            PlanId.New(), $"Reference plan {Guid.NewGuid():N}", 10 * Gb, logical.Key, true, DateTimeOffset.UtcNow);
        var actor = await _world.ActorAsync();
        Assert.Equal(ManagedServiceOutcome.Changed, (await _world.ManagedStore().CreatePlanAsync(plan, actor, DateTimeOffset.UtcNow, default)).Outcome);
        var agent = await _world.AgentAsync(null, null, subscribe: false);
        await _world.AssignAsync(agent.TenantId, plan.Id);
        var job = await _world.JobAsync(agent);
        await _world.PublishCopiesAsync(agent, job, 2 * Gb, UsageTestKit.AllThree);
        await _world.AssertUsedAsync(agent.TenantId, 2 * Gb);

        var update = await _world.ManagedStore().UpdatePlanAsync(plan.Id, plan.Name, 10 * Gb, physical.Key, actor, DateTimeOffset.UtcNow, default);

        Assert.Equal(ManagedServiceOutcome.Changed, update.Outcome);
        var stored = await _world.StoredUsageAsync(agent.TenantId);
        Assert.Equal(physical.Id, stored!.PolicyId);
        Assert.Equal(6 * Gb, stored.UsedBytes);
        await _world.AssertOracleAsync(agent.TenantId, 2 * Gb, 6 * Gb);
    }

    [Theory]
    [InlineData(QuotaAccountingMode.LogicalArtifactBytes)]
    [InlineData(QuotaAccountingMode.PhysicalReplicaBytes)]
    public async Task ASoftDeleteReleasesAtOnceAndAPhysicalDeleteCountsUntilItsAbsenceIsVerified(QuotaAccountingMode mode)
    {
        var (agent, _) = await _world.TenantOnPolicyAsync(mode);
        var tenant = agent.TenantId;
        var job = await _world.JobAsync(agent);
        var (_, artifactId) = await _world.PublishCopiesAsync(agent, job, 2 * Gb, UsageTestKit.AllThree);

        async Task ExpectAsync(long logicalGb, long physicalGb)
        {
            await _world.AssertUsedAsync(tenant, (mode == QuotaAccountingMode.LogicalArtifactBytes ? logicalGb : physicalGb) * Gb);
            await _world.AssertOracleAsync(tenant, logicalGb * Gb, physicalGb * Gb);
            await _world.AssertNoDriftAsync(tenant);
        }

        await ExpectAsync(2, 6);

        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.Equal(BackupArtifactDeleteOutcome.Requested, artifact.RequestDelete(QuotaWorld.T0, null)));
        await ExpectAsync(0, 0);
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.Equal(BackupArtifactDeleteOutcome.AlreadyInProgress, artifact.RequestDelete(QuotaWorld.T0, null)));
        await ExpectAsync(0, 0);

        var first = Guid.NewGuid();
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, "central").BeginDelete(first, "node-a", Due, Lease)));
        await ExpectAsync(2, 2);
        await _world.ChangeArtifactAsync(artifactId, artifact =>
            Assert.True(UsageTestKit.ReplicaOf(artifact, "central").FailDelete(first, Due, BackupDeleteFailureCodes.IoError, Due.AddMinutes(1))));
        await ExpectAsync(2, 2);

        var second = Guid.NewGuid();
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, "central").BeginDelete(second, "node-a", Due.AddMinutes(1), Lease)));
        await ExpectAsync(2, 2);
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, "central").CompleteDelete(second, Due.AddMinutes(1))));
        await ExpectAsync(0, 0);

        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.False(UsageTestKit.ReplicaOf(artifact, "central").CompleteDelete(second, Due.AddMinutes(2))));
        await ExpectAsync(0, 0);

        foreach (var provider in new[] { "googledrive", "sftp" })
        {
            var token = Guid.NewGuid();
            await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, provider).BeginDelete(token, "node-a", Due, Lease)));
            await ExpectAsync(2, 2);
            await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, provider).CompleteDelete(token, Due)));
            await ExpectAsync(0, 0);
        }

        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.Equal(BackupArtifactDeleteOutcome.AlreadyDeleted, artifact.RequestDelete(QuotaWorld.T0, null)));
        await ExpectAsync(0, 0);
    }

    [Fact]
    public async Task CancellingASoftDeleteCountsTheBytesAgainAndAReplicaAlreadyBeingDeletedIsNotRestored()
    {
        var (agent, _) = await _world.TenantOnPolicyAsync(QuotaAccountingMode.PhysicalReplicaBytes);
        var job = await _world.JobAsync(agent);
        var (_, artifactId) = await _world.PublishCopiesAsync(agent, job, 2 * Gb, ReplicaSpec.Central, ReplicaSpec.SftpLike);

        await _world.ChangeArtifactAsync(artifactId, artifact => artifact.RequestDelete(QuotaWorld.T0, null));
        await _world.AssertUsedAsync(agent.TenantId, 0);
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.Equal(2, artifact.CancelDelete(QuotaWorld.T0, null)));
        await _world.AssertUsedAsync(agent.TenantId, 4 * Gb);
        await _world.AssertOracleAsync(agent.TenantId, 2 * Gb, 4 * Gb);

        await _world.ChangeArtifactAsync(artifactId, artifact =>
        {
            artifact.RequestDelete(QuotaWorld.T0, null);
            Assert.True(UsageTestKit.ReplicaOf(artifact, "central").BeginDelete(Guid.NewGuid(), "node-a", Due, Lease));
        });
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.Equal(1, artifact.CancelDelete(Due, null)));

        await _world.AssertUsedAsync(agent.TenantId, 4 * Gb);
        await _world.AssertOracleAsync(agent.TenantId, 2 * Gb, 4 * Gb);
        await _world.AssertNoDriftAsync(agent.TenantId);
    }

    [Fact]
    public async Task AnAgentLocalReplicaBeingDeletedCountsUntilTheAgentVerifiesAbsence()
    {
        var (agent, _) = await _world.TenantOnPolicyAsync(QuotaAccountingMode.LogicalArtifactBytes);
        var tenant = agent.TenantId;
        var job = await _world.JobAsync(agent, location: BackupStorageExecutionLocation.Agent);
        var (_, artifactId) = await _world.PublishCopiesAsync(agent, job, Gb, UsageTestKit.AgentLocal);

        async Task ExpectAsync(long bytes)
        {
            await _world.AssertUsedAsync(tenant, bytes);
            await _world.AssertOracleAsync(tenant, bytes, bytes, "local");
            await _world.AssertNoDriftAsync(tenant);
        }

        await ExpectAsync(Gb);
        await _world.ChangeArtifactAsync(artifactId, artifact => artifact.RequestDelete(QuotaWorld.T0, null));
        await ExpectAsync(0);

        var operation = Guid.NewGuid();
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, "local").DispatchAgentDeletion(operation, Due, Due.AddMinutes(1))));
        await ExpectAsync(Gb);

        var firstToken = Guid.NewGuid();
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, "local").ClaimAgentDeletion(operation, firstToken, Due, Lease)));
        await ExpectAsync(Gb);
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(
            UsageTestKit.ReplicaOf(artifact, "local").CompleteAgentDeletion(operation, firstToken, Due, false, BackupDeleteFailureCodes.IoError, Due.AddMinutes(1))));
        await ExpectAsync(Gb);

        var retryAt = Due.AddMinutes(1);
        var secondToken = Guid.NewGuid();
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, "local").DispatchAgentDeletion(Guid.NewGuid(), retryAt, retryAt.AddMinutes(1))));
        await ExpectAsync(Gb);
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(UsageTestKit.ReplicaOf(artifact, "local").ClaimAgentDeletion(operation, secondToken, retryAt, Lease)));
        await ExpectAsync(Gb);
        await _world.ChangeArtifactAsync(artifactId, artifact => Assert.True(
            UsageTestKit.ReplicaOf(artifact, "local").CompleteAgentDeletion(operation, secondToken, retryAt, true, null, null)));

        await ExpectAsync(0);
    }

    [Fact]
    public async Task APublishedArtifactIsInTheProjectionTheMomentItsCompletionIsAccepted()
    {
        var agent = await _world.AgentAsync(null);
        var job = await _world.JobAsync(agent);
        Assert.Equal(0, (await _world.StoredUsageAsync(agent.TenantId))!.UsedBytes);

        await _world.PublishCopiesAsync(agent, job, 2 * Gb, UsageTestKit.AllThree);
        var stored = await _world.StoredUsageAsync(agent.TenantId);
        Assert.NotNull(stored);
        Assert.Equal(2 * Gb, stored.UsedBytes);
        Assert.Equal(0, stored.ReservedBytes);

        await _world.PublishCopiesAsync(agent, job, 3 * Gb, ReplicaSpec.Central);
        Assert.Equal(5 * Gb, (await _world.StoredUsageAsync(agent.TenantId))!.UsedBytes);
        await _world.AssertOracleAsync(agent.TenantId, 5 * Gb, 9 * Gb);
        await _world.AssertNoDriftAsync(agent.TenantId);
    }

    [Fact]
    public async Task ADuplicateCompletionCallbackNeverCountsTheArtifactTwice()
    {
        var agent = await _world.AgentAsync(10 * Gb);
        var job = await _world.JobAsync(agent);
        var store = _world.RunStore(AdmitAllBackupAdmission.Instance);
        var started = await store.StartRunAsync(agent.TenantId, job.Id, $"dup-{Guid.NewGuid():N}", QuotaWorld.T0, default);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        await _world.Harness.SnapshotDestinationsAsync(started.Run!.Id, [.. UsageTestKit.AllThree.Select(replica => replica.Provider)]);
        var claim = await BackupStoreHarness.ClaimAsync(store, agent, QuotaWorld.T0);
        await BackupStoreHarness.StartAttemptAsync(store, claim!, QuotaWorld.T0);
        var completion = QuotaWorld.Success(2 * Gb, UsageTestKit.AllThree, QuotaWorld.T0);
        var command = BackupStoreHarness.Command(claim!, QuotaWorld.T0);
        await BackupStoreHarness.PublishCentralAsync(store, claim!, completion, QuotaWorld.T0);

        Assert.Equal(BackupMutationResult.Accepted, await store.CompleteAttemptAsync(command, completion, default));
        await _world.AssertUsedAsync(agent.TenantId, 2 * Gb);

        Assert.Equal(BackupMutationResult.Accepted, await store.CompleteAttemptAsync(command, completion, default));
        await _world.AssertUsedAsync(agent.TenantId, 2 * Gb);
        Assert.Equal(1, await _world.Harness.CountArtifactsAsync(started.Run!.Id));

        Assert.Equal(BackupMutationResult.Conflict,
            await store.CompleteAttemptAsync(command, QuotaWorld.Success(5 * Gb, UsageTestKit.AllThree, QuotaWorld.T0), default));
        await _world.AssertUsedAsync(agent.TenantId, 2 * Gb);
        await _world.AssertOracleAsync(agent.TenantId, 2 * Gb, 6 * Gb);
    }

    [Fact]
    public async Task OneTenantsPublishesAndDeletesNeverChangeAnotherTenantsUsage()
    {
        var first = await _world.AgentAsync(10 * Gb);
        var second = await _world.AgentAsync(10 * Gb);
        var firstJob = await _world.JobAsync(first);
        var secondJob = await _world.JobAsync(second);

        var (_, firstArtifact) = await _world.PublishCopiesAsync(first, firstJob, 2 * Gb, UsageTestKit.AllThree);
        await _world.AssertUsedAsync(first.TenantId, 2 * Gb);
        Assert.Equal(0, (await _world.Usage().GetUsageAsync(second.TenantId, default))!.UsedBytes);

        await _world.PublishCopiesAsync(second, secondJob, 3 * Gb, ReplicaSpec.Central);
        await _world.AssertUsedAsync(first.TenantId, 2 * Gb);
        await _world.AssertUsedAsync(second.TenantId, 3 * Gb);

        await _world.ChangeArtifactAsync(firstArtifact, artifact =>
        {
            artifact.RequestDelete(QuotaWorld.T0, null);
            foreach (var replica in artifact.Replicas)
            {
                var token = Guid.NewGuid();
                Assert.True(replica.BeginDelete(token, "node-a", Due, Lease));
                Assert.True(replica.CompleteDelete(token, Due));
            }
        });

        await _world.AssertUsedAsync(first.TenantId, 0);
        await _world.AssertUsedAsync(second.TenantId, 3 * Gb);
        await _world.AssertOracleAsync(first.TenantId, 0, 0);
        await _world.AssertOracleAsync(second.TenantId, 3 * Gb, 3 * Gb);
    }

    [Theory]
    [InlineData(QuotaAccountingMode.LogicalArtifactBytes, 6)]
    [InlineData(QuotaAccountingMode.PhysicalReplicaBytes, 12)]
    public async Task ConcurrentPublishesOfOneTenantLeaveTheProjectionEqualToTheSources(QuotaAccountingMode mode, long expectedGb)
    {
        var (first, _) = await _world.TenantOnPolicyAsync(mode);
        var agents = new List<StoreAgent> { first };
        for (var index = 1; index < 6; index++)
        {
            agents.Add(new StoreAgent(first.TenantId, await _world.Harness.AddAgentToAsync(first.TenantId)));
        }
        var jobs = new List<BackupJob>();
        foreach (var agent in agents)
        {
            jobs.Add(await _world.JobAsync(agent));
        }

        await Task.WhenAll(agents.Select((agent, index) =>
            _world.PublishAsync(_world.RunStore(), agent, jobs[index], Gb, [ReplicaSpec.Central, ReplicaSpec.SftpLike], QuotaWorld.T0)));

        await _world.AssertUsedAsync(first.TenantId, expectedGb * Gb);
        await _world.AssertOracleAsync(first.TenantId, 6 * Gb, 12 * Gb);
        await _world.AssertNoDriftAsync(first.TenantId);
    }

    [Fact]
    public async Task ConcurrentDeletionsOfTheReplicasOfOneArtifactRemoveTheArtifactExactlyOnce()
    {
        var (agent, _) = await _world.TenantOnPolicyAsync(QuotaAccountingMode.LogicalArtifactBytes);
        var job = await _world.JobAsync(agent);
        var (_, artifactId) = await _world.PublishCopiesAsync(agent, job, 2 * Gb, UsageTestKit.AllThree);
        await _world.PublishCopiesAsync(agent, job, Gb, ReplicaSpec.Central);
        var tokens = UsageTestKit.AllThree.ToDictionary(spec => spec.Provider, _ => Guid.NewGuid());
        await _world.ChangeArtifactAsync(artifactId, artifact =>
        {
            artifact.RequestDelete(QuotaWorld.T0, null);
            foreach (var replica in artifact.Replicas)
            {
                Assert.True(replica.BeginDelete(tokens[replica.StorageProvider], "node-a", Due, Lease));
            }
        });
        await _world.AssertUsedAsync(agent.TenantId, 3 * Gb);

        await Task.WhenAll(tokens.Select(pair => _world.ChangeArtifactAsync(artifactId, artifact =>
            Assert.True(UsageTestKit.ReplicaOf(artifact, pair.Key).CompleteDelete(pair.Value, Due)))));

        await _world.AssertUsedAsync(agent.TenantId, Gb);
        await _world.AssertOracleAsync(agent.TenantId, Gb, Gb);
        await _world.AssertNoDriftAsync(agent.TenantId);
    }
}

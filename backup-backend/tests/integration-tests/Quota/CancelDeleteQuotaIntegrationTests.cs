using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.IntegrationTests.Quota;

public sealed class CancelDeleteQuotaIntegrationTests(PostgreSqlFixture database) : IClassFixture<PostgreSqlFixture>
{
    private const long Gb = QuotaWorld.Gb;
    private readonly QuotaWorld _world = new(database);

    [Fact]
    public async Task CancellingADeleteThatWouldPushTheTenantOverItsHardLimitIsRefused()
    {
        var agent = await _world.AgentAsync(5 * Gb);
        var job = await _world.JobAsync(agent);
        var (_, given) = await _world.PublishCopiesAsync(agent, job, 3 * Gb, ReplicaSpec.Central);
        var store = new RetentionStoreFacade(_world.Options());
        Assert.Equal(BackupArtifactDeleteKind.Requested, (await store.RequestDeleteAsync(agent.TenantId, given, null, QuotaWorld.T0, default)).Kind);
        await _world.PublishCopiesAsync(agent, job, 3 * Gb, ReplicaSpec.Central);
        await _world.AssertUsedAsync(agent.TenantId, 3 * Gb);

        var result = await store.CancelDeleteAsync(agent.TenantId, given, QuotaWorld.T0.AddMinutes(1), default);

        Assert.Equal(BackupArtifactCancelKind.QuotaExceeded, result.Kind);
        await _world.AssertUsedAsync(agent.TenantId, 3 * Gb);
        await _world.AssertNoDriftAsync(agent.TenantId);
        await using var context = _world.Database.CreatePlatformContext();
        Assert.Equal(BackupReplicaStatus.DeletePending, context.BackupReplicas.Single(replica => replica.ArtifactId == given).Status);
    }

    [Fact]
    public async Task CancellingADeleteThatFillsTheLimitExactlyIsAllowed()
    {
        var agent = await _world.AgentAsync(5 * Gb);
        var job = await _world.JobAsync(agent);
        var (_, given) = await _world.PublishCopiesAsync(agent, job, 2 * Gb, ReplicaSpec.Central);
        var store = new RetentionStoreFacade(_world.Options());
        await store.RequestDeleteAsync(agent.TenantId, given, null, QuotaWorld.T0, default);
        await _world.PublishCopiesAsync(agent, job, 3 * Gb, ReplicaSpec.Central);

        var result = await store.CancelDeleteAsync(agent.TenantId, given, QuotaWorld.T0.AddMinutes(1), default);

        Assert.Equal(BackupArtifactCancelKind.Restored, result.Kind);
        await _world.AssertUsedAsync(agent.TenantId, 5 * Gb);
    }
}

using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.IntegrationTests.Storage.Connections;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static BackupPlatform.IntegrationTests.Quota.UsageTestKit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class CentralUploadGateIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = QuotaWorld.T0;
    private readonly ConnectionWorld _world = new(fixture);

    private RunStoreFacade Store() => new(_world.Quota.Options(), AdmitAllBackupAdmission.Instance, _world.Quota.QuotaOptions.ReservationTimeToLive,
        flags: new BackupPlatform.Contracts.Flags.FeatureFlags(_ => null));

    private async Task DeclareUploadAsync(StoreAgent agent)
    {
        await using var context = fixture.CreatePlatformContext();
        if (await context.AgentCapabilities.AnyAsync(record => record.AgentId == agent.AgentId && record.Identifier == BackupTaskProtocol.CentralUploadCapability)) return;
        context.AgentCapabilities.Add(new AgentCapabilityRecord(agent.AgentId, agent.TenantId, BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "revision-1", T0));
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task A_central_job_of_an_agent_without_the_upload_capability_is_refused()
    {
        var agent = await _world.Quota.AgentAsync(limitBytes: null);
        var job = await _world.Quota.JobAsync(agent);
        await using (var context = fixture.CreatePlatformContext())
            await context.AgentCapabilities.Where(record => record.AgentId == agent.AgentId && record.Identifier == BackupTaskProtocol.CentralUploadCapability).ExecuteDeleteAsync();

        var refused = await Store().StartRunAsync(agent.TenantId, job.Id, "no-upload", T0, default);

        Assert.Equal(BackupStartOutcome.AdmissionDenied, refused.Outcome);
        Assert.Equal(BackupAdmissionDenialCodes.AgentCentralUploadUnsupported, refused.DenialCode);
        Assert.Equal(0, await _world.Quota.Harness.CountRunsAsync(job.Id));
    }

    [Fact]
    public async Task A_central_job_of_an_agent_with_the_upload_capability_is_admitted()
    {
        var agent = await _world.Quota.AgentAsync(limitBytes: null);
        var job = await _world.Quota.JobAsync(agent);
        await DeclareUploadAsync(agent);

        var started = await Store().StartRunAsync(agent.TenantId, job.Id, "upload", T0, default);

        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
    }

    [Fact]
    public async Task A_central_completion_without_a_published_upload_is_rejected()
    {
        var agent = await _world.Quota.AgentAsync(limitBytes: null);
        var job = await _world.Quota.JobAsync(agent);
        await DeclareUploadAsync(agent);
        var store = Store();
        var started = await store.StartRunAsync(agent.TenantId, job.Id, "upload", T0, default);
        await _world.Quota.Harness.SnapshotDestinationsAsync(started.Run!.Id, ["central"]);
        var claim = await BackupStoreHarness.ClaimAsync(store, agent, T0);
        await BackupStoreHarness.StartAttemptAsync(store, claim!, T0);
        var completion = QuotaWorld.Success(QuotaWorld.Gb, [ReplicaSpec.Central], T0);

        Assert.Equal(BackupMutationResult.Conflict, await store.CompleteAttemptAsync(BackupStoreHarness.Command(claim!, T0), completion, default));
    }
}

using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.IntegrationTests.Storage.Connections;
using Xunit;
using static BackupPlatform.IntegrationTests.Quota.UsageTestKit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class MountedCentralGateIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = QuotaWorld.T0;
    private readonly ConnectionWorld _world = new(fixture);

    private RunStoreFacade Store(bool mountedCentral) => new(_world.Quota.Options(), AdmitAllBackupAdmission.Instance, _world.Quota.QuotaOptions.ReservationTimeToLive,
        flags: new FeatureFlags(key => key == Features.MountedCentral.Key ? mountedCentral : null));

    private async Task DeclareUploadAsync(StoreAgent agent)
    {
        await using var context = fixture.CreatePlatformContext();
        context.AgentCapabilities.Add(new AgentCapabilityRecord(agent.AgentId, agent.TenantId, BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "revision-1", T0));
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task A_central_job_of_an_agent_without_the_upload_capability_is_refused_unless_the_mounted_option_is_on()
    {
        var agent = await _world.Quota.AgentAsync(limitBytes: null);
        var job = await _world.Quota.JobAsync(agent);

        var refused = await Store(false).StartRunAsync(agent.TenantId, job.Id, "no-upload", T0, default);

        Assert.Equal(BackupStartOutcome.AdmissionDenied, refused.Outcome);
        Assert.Equal(BackupAdmissionDenialCodes.AgentCentralUploadUnsupported, refused.DenialCode);
        Assert.Equal(0, await _world.Quota.Harness.CountRunsAsync(job.Id));

        var mounted = await Store(true).StartRunAsync(agent.TenantId, job.Id, "mounted", T0, default);
        Assert.Equal(BackupStartOutcome.Started, mounted.Outcome);
    }

    [Fact]
    public async Task A_central_job_of_an_agent_with_the_upload_capability_is_admitted_while_the_mounted_option_is_off()
    {
        var agent = await _world.Quota.AgentAsync(limitBytes: null);
        var job = await _world.Quota.JobAsync(agent);
        await DeclareUploadAsync(agent);

        var started = await Store(false).StartRunAsync(agent.TenantId, job.Id, "upload", T0, default);

        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
    }

    [Fact]
    public async Task A_central_completion_without_a_published_upload_is_rejected_unless_the_mounted_option_is_on()
    {
        var agent = await _world.Quota.AgentAsync(limitBytes: null);
        var job = await _world.Quota.JobAsync(agent);
        var started = await Store(true).StartRunAsync(agent.TenantId, job.Id, "mounted", T0, default);
        await _world.Quota.Harness.SnapshotDestinationsAsync(started.Run!.Id, ["central"]);
        var strict = Store(false);
        var claim = await BackupStoreHarness.ClaimAsync(strict, agent, T0);
        await BackupStoreHarness.StartAttemptAsync(strict, claim!, T0);
        var completion = QuotaWorld.Success(QuotaWorld.Gb, [ReplicaSpec.Central], T0);

        Assert.Equal(BackupMutationResult.Conflict, await strict.CompleteAttemptAsync(BackupStoreHarness.Command(claim!, T0), completion, default));

        await BackupStoreHarness.CompleteAsync(Store(true), claim!, completion, T0);
    }
}

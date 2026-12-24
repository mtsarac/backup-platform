using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static BackupPlatform.IntegrationTests.Quota.AdmissionTestKit;

namespace BackupPlatform.IntegrationTests.Backup;

public sealed partial class ManualReplicaRepairIntegrationTests
{
    private static InMemoryStorageProvider Target(MultiSetup setup) =>
        (InMemoryStorageProvider)setup.Resolver.Resolve(setup.Agent.TenantId, "sftp", setup.Sftp.Id.ToString("D"))!;

    private static Task<ReplicaRepairStartResult> StartSftpAsync(MultiSetup setup) =>
        setup.RepairService.StartRepairAsync(setup.Agent.TenantId, setup.Artifact.Id, new StartReplicaRepairRequest(StorageConnectionId: setup.Sftp.Id), null, default);

    private async Task SetReplicasAsync(Guid artifactId, BackupDeleteReason reason)
    {
        await using var context = fixture.CreatePlatformContext();
        var artifact = await context.BackupArtifacts.Include(a => a.Replicas).SingleAsync(a => a.Id == artifactId);
        foreach (var replica in artifact.Replicas)
            replica.RequestDelete(BackupStoreHarness.T0, reason, TimeSpan.FromDays(1), null);
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Suspended_unlimited_plan_is_refused_even_when_the_repair_adds_no_bytes()
    {
        var setup = await SetupAsync();
        await World.AssignAsync(setup.Agent.TenantId, await World.PlanAsync(null));
        await SuspendAsync(World, setup.Agent.TenantId);

        var result = await StartSftpAsync(setup);

        Assert.Equal(BackupAdmissionDenialCodes.SubscriptionRequired, result.Code);
    }

    [Fact]
    public async Task Repair_is_refused_and_not_claimed_while_the_workspace_storage_is_moving()
    {
        var setup = await SetupAsync();
        var queued = await StartSftpAsync(setup);
        await using (var context = fixture.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO workspace_fences ("WorkspaceId", "AcquiredAt") VALUES ({setup.Agent.TenantId.Value}, {BackupStoreHarness.T0})""");

        var refused = await StartSftpAsync(setup);
        var claimed = await setup.RepairStore.ClaimDueRepairAsync("backend-test", BackupStoreHarness.T0, TimeSpan.FromMinutes(1), default, setup.Agent.TenantId);

        Assert.True(queued.Success);
        Assert.Equal(WorkspaceFenceRefusal.StorageMoving, refused.Code);
        Assert.Equal(WorkspaceFenceRefusal.StorageMoving, (await RefusalAuditAsync(setup.Agent.TenantId, setup.Artifact.Id)).Code);
        Assert.Null(claimed);
    }

    [Fact]
    public async Task A_running_transfer_holds_the_workspace_lease_so_the_move_waits()
    {
        var setup = await SetupAsync();
        var gate = new WorkspaceOperationGate(World.Options(), new WorkspaceMoveOptions { DrainTimeoutSeconds = 1 }, TimeProvider.System,
            NullLogger<WorkspaceOperationGate>.Instance);
        await gate.StartAsync(default);
        var service = new ReplicaRepairService(setup.RepairStore, setup.RepairStore, setup.Resolver, new MutableClock(BackupStoreHarness.T0),
            NullLogger<ReplicaRepairService>.Instance, gate: gate);
        WorkspaceFenceOutcome? move = null;
        Target(setup).BeforePutAsync = async _ => move = await gate.AcquireAsync(setup.Agent.TenantId, default);
        var started = await StartSftpAsync(setup);

        await service.ExecuteRepairAsync(setup.Agent.TenantId, setup.Artifact.Id, started.Operation!.Id);

        Assert.Equal(WorkspaceFenceOutcome.Busy, move);
    }

    [Fact]
    public async Task A_repair_of_a_backup_that_is_being_deleted_is_not_created()
    {
        var setup = await SetupAsync();
        var operation = new ReplicaRepairOperation(Guid.NewGuid(), setup.Agent.TenantId, setup.Artifact.Id, setup.Sftp.Id, "sftp",
            setup.Artifact.Replicas.First().Id, BackupStoreHarness.T0, totalBytes: setup.Artifact.SizeBytes);
        await SetReplicasAsync(setup.Artifact.Id, BackupDeleteReason.Manual);

        var created = await setup.RepairStore.CreateOperationAsync(operation, default);

        Assert.False(created.Allowed);
        Assert.Equal(ReplicaRepairFailureCodes.NoVerifiedSourceAvailable, created.DenialCode);
    }

    [Fact]
    public async Task A_transfer_finishing_after_the_backup_was_deleted_only_leaves_an_orphan_to_remove()
    {
        var setup = await SetupAsync();
        var started = await StartSftpAsync(setup);
        Target(setup).BeforePutAsync = _ => SetReplicasAsync(setup.Artifact.Id, BackupDeleteReason.Manual);

        var finished = await setup.RepairService.ExecuteRepairAsync(setup.Agent.TenantId, setup.Artifact.Id, started.Operation!.Id);

        Assert.Equal(("Failed", "artifact_deleted"), (finished!.Status, finished.FailureCode));
        await using var context = fixture.CreatePlatformContext();
        var artifact = await context.BackupArtifacts.Include(a => a.Replicas).SingleAsync(a => a.Id == setup.Artifact.Id);
        Assert.DoesNotContain(artifact.Replicas, r => r.Status == BackupReplicaStatus.Available);
        var written = Assert.Single(artifact.Replicas, r => r.StorageProvider == "sftp");
        Assert.Equal(("Failed", BackupReplicaStatus.DeletePending), (written.VerificationState, written.Status));
    }

    [Fact]
    public async Task Cancelling_while_the_lease_is_renewed_raises_no_conflict()
    {
        var setup = await SetupAsync();
        for (var round = 0; round < 10; round++)
        {
            var started = await StartSftpAsync(setup);
            var token = Guid.NewGuid();
            var id = started.Operation!.Id;
            Assert.NotNull(await setup.RepairStore.ClaimOperationAsync(setup.Agent.TenantId, id, token, "test", BackupStoreHarness.T0, TimeSpan.FromMinutes(5), default));

            var renewals = Task.Run(async () =>
            {
                for (var i = 0; i < 5; i++)
                    await setup.RepairStore.RenewLeaseAsync(setup.Agent.TenantId, id, token, BackupStoreHarness.T0, TimeSpan.FromMinutes(5), default);
            });
            await Task.WhenAll(renewals, setup.RepairService.CancelRepairAsync(setup.Agent.TenantId, setup.Artifact.Id, id, default));
            Assert.True(await setup.RepairStore.CancelOperationAsync(setup.Agent.TenantId, id, token, BackupStoreHarness.T0, default));

            Assert.False(await setup.RepairService.CancelRepairAsync(setup.Agent.TenantId, setup.Artifact.Id, id, default));
        }
    }

    [Fact]
    public async Task A_refusal_without_an_admission_code_is_audited_with_its_own_code()
    {
        var setup = await SetupAsync(verified: new HashSet<string> { "central" });
        await SetReplicasAsync(setup.Artifact.Id, BackupDeleteReason.Manual);

        var result = await StartSftpAsync(setup);

        Assert.Equal(ReplicaRepairFailureCodes.NoVerifiedSourceAvailable, result.Code);
        Assert.Equal(result.Code, (await RefusalAuditAsync(setup.Agent.TenantId, setup.Artifact.Id)).Code);
    }

    [Fact]
    public async Task A_full_target_disk_is_not_recorded_as_quota()
    {
        var setup = await SetupAsync();
        var started = await StartSftpAsync(setup);
        Target(setup).ShouldFailWrite = true;
        Target(setup).WriteFailureKind = StorageFailureKind.InsufficientSpace;

        var finished = await setup.RepairService.ExecuteRepairAsync(setup.Agent.TenantId, setup.Artifact.Id, started.Operation!.Id);

        Assert.Equal(ReplicaRepairFailureCodes.StorageInsufficientSpace, finished!.FailureCode);
    }
}

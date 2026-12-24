using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.ManagedService.Quota;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static BackupPlatform.IntegrationTests.Quota.AdmissionTestKit;

namespace BackupPlatform.IntegrationTests.Backup;

public sealed partial class ManualReplicaRepairIntegrationTests
{
    private Task<MultiSetup> SetupForRefusalAsync() =>
        SetupAsync(mode: QuotaAccountingMode.PhysicalReplicaBytes, verified: new HashSet<string> { "central" });

    private async Task RefuseRepairsAsync(TenantId tenantId, string code)
    {
        if (code == BackupAdmissionDenialCodes.SubscriptionRequired)
        {
            await SuspendAsync(World, tenantId);
            return;
        }
        var policyKey = await CreatePolicyAsync(World, QuotaEnforcementMode.BlockNewBackups, QuotaAccountingMode.PhysicalReplicaBytes, QuotaScopeRule.All);
        await World.AssignAsync(tenantId, await World.PlanAsync(Content.Length, policyKey));
    }

    private async Task<(Guid? RepairId, string Code, Guid ActorUserId)> RefusalAuditAsync(TenantId tenantId, Guid artifactId)
    {
        await using var context = fixture.CreatePlatformContext();
        var target = artifactId.ToString("D");
        var recorded = await context.AuditEvents.AsNoTracking().SingleAsync(entry =>
            entry.TenantId == tenantId && entry.TargetId == target && entry.Action == AuditActions.ReplicaRepairRefused);
        var details = JsonDocument.Parse(recorded.DetailsJson).RootElement;
        var repairId = details.GetProperty("repairId").GetString();
        return (repairId is null ? null : Guid.Parse(repairId), details.GetProperty("code").GetString()!, recorded.ActorUserId.Value);
    }

    [Theory]
    [InlineData(BackupAdmissionDenialCodes.QuotaExceeded)]
    [InlineData(BackupAdmissionDenialCodes.SubscriptionRequired)]
    public async Task Refused_start_reports_and_audits_the_admission_code(string code)
    {
        var setup = await SetupForRefusalAsync();
        await RefuseRepairsAsync(setup.Agent.TenantId, code);
        var user = Guid.NewGuid();

        var result = await setup.RepairService.StartRepairAsync(
            setup.Agent.TenantId, setup.Artifact.Id, new StartReplicaRepairRequest(StorageConnectionId: setup.Sftp.Id), user, default);

        Assert.False(result.Success);
        Assert.Equal(code, result.Code);
        Assert.Equal((null, code, user), await RefusalAuditAsync(setup.Agent.TenantId, setup.Artifact.Id));
    }

    [Theory]
    [InlineData(BackupAdmissionDenialCodes.QuotaExceeded)]
    [InlineData(BackupAdmissionDenialCodes.SubscriptionRequired)]
    public async Task Queued_repair_refused_at_execution_keeps_the_admission_code(string code)
    {
        var setup = await SetupForRefusalAsync();
        var user = Guid.NewGuid();
        var started = await setup.RepairService.StartRepairAsync(
            setup.Agent.TenantId, setup.Artifact.Id, new StartReplicaRepairRequest(StorageConnectionId: setup.Sftp.Id), user, default);
        await RefuseRepairsAsync(setup.Agent.TenantId, code);

        var executed = await setup.RepairService.ExecuteRepairAsync(setup.Agent.TenantId, setup.Artifact.Id, started.Operation!.Id);

        Assert.Equal(("Failed", code), (executed!.Status, executed.FailureCode));
        Assert.Equal((started.Operation.Id, code, user), await RefusalAuditAsync(setup.Agent.TenantId, setup.Artifact.Id));
    }

    [Fact]
    public async Task Repair_created_after_another_took_the_destination_is_refused_with_a_code()
    {
        var setup = await SetupForRefusalAsync();
        ReplicaRepairOperation Operation() => new(Guid.NewGuid(), setup.Agent.TenantId, setup.Artifact.Id, setup.Sftp.Id, "sftp",
            setup.Artifact.Replicas.Single().Id, BackupStoreHarness.T0, totalBytes: setup.Artifact.SizeBytes);
        Assert.True((await setup.RepairStore.CreateOperationAsync(Operation(), default)).Allowed);

        var second = await setup.RepairStore.CreateOperationAsync(Operation(), default);

        Assert.False(second.Allowed);
        Assert.Equal("repair_already_in_progress", second.DenialCode);
    }
}

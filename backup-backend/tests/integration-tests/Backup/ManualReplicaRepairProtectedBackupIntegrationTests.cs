namespace BackupPlatform.IntegrationTests.Backup;

public sealed partial class ManualReplicaRepairIntegrationTests
{
    [Fact]
    public async Task TheNewestSuccessfulBackupStaysRepairableAfterItsRetentionExpired()
    {
        var setup = await SetupAsync(verified: new HashSet<string> { "central", "google-drive" });
        var afterExpiry = T0.AddDays(60);

        var admission = await setup.RepairStore.AdmitRepairAsync(setup.Agent.TenantId, setup.Artifact.Id, setup.Sftp.Id, null, afterExpiry, default);

        Assert.True(admission.Allowed, admission.DenialCode);
    }

    [Fact]
    public async Task ARepairDiscoveryIncludesTheExpiredNewestSuccessfulBackup()
    {
        var setup = await SetupAsync(verified: new HashSet<string> { "central", "google-drive" });
        var afterExpiry = T0.AddDays(60);
        var control = await SetupAsync(verified: new HashSet<string> { "central", "google-drive" });
        Assert.Contains(await control.RepairStore.DiscoverEligibleRepairsAsync(T0.AddMinutes(1), 50, default, control.Agent.TenantId), operation => operation.ArtifactId == control.Artifact.Id);

        var discovered = await setup.RepairStore.DiscoverEligibleRepairsAsync(afterExpiry, 50, default, setup.Agent.TenantId);

        Assert.Contains(discovered, operation => operation.ArtifactId == setup.Artifact.Id);
    }
}

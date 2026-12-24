using System.Net;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Backups;
using Microsoft.EntityFrameworkCore;
using static BackupPlatform.IntegrationTests.RetentionApiSupport;

namespace BackupPlatform.IntegrationTests;

public sealed class LastBackupWarningTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = T0.AddDays(2);

    private sealed record Seed(BackupStoreHarness Harness, SeededBackup Older, SeededBackup Newer)
    {
        public RetentionStoreFacade Store(Func<BackupReplica, bool>? isStored = null) =>
            new(Harness.Database.Options, probe: isStored is null ? null : new DelegateProbe((replica, _) => Task.FromResult(isStored(replica))));
    }

    private async Task<Seed> TwoBackupsAsync(BackupStorageExecutionLocation location = BackupStorageExecutionLocation.Backend)
    {
        var harness = new BackupStoreHarness(fixture);
        var agent = await harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(harness, agent, executionLocation: location);
        var older = await RetentionKit.SeedAsync(harness, agent, job, T0);
        var newer = await RetentionKit.SeedAsync(harness, agent, job, T0.AddHours(1));
        return new(harness, older, newer);
    }

    private static Task<BackupArtifactDeleteResult> DeleteAsync(RetentionStoreFacade store, SeededBackup backup, BackupDeleteWarning seen) =>
        store.RequestDeleteAsync(backup.TenantId, backup.ArtifactId, Guid.NewGuid(), Now, default, seen);

    private static async Task<BackupDeleteWarning> WarningAsync(RetentionStoreFacade store, SeededBackup backup) =>
        (await store.CheckDeleteAsync(backup.TenantId, backup.ArtifactId, Now, default))!.Warning;

    private static async Task<BackupReplicaStatus> StatusAsync(Seed seed, SeededBackup backup)
    {
        await using var context = seed.Harness.Database.CreatePlatformContext();
        return (await context.BackupReplicas.AsNoTracking().SingleAsync(replica => replica.Id == backup.ReplicaId)).Status;
    }

    [Fact]
    public async Task A_backup_with_another_restorable_one_is_deleted_without_a_warning()
    {
        var seed = await TwoBackupsAsync();

        Assert.Equal(BackupDeleteWarning.None, await WarningAsync(seed.Store(), seed.Newer));
        Assert.Equal(BackupArtifactDeleteKind.Requested, (await DeleteAsync(seed.Store(), seed.Newer, BackupDeleteWarning.None)).Kind);
    }

    [Fact]
    public async Task A_backup_that_became_the_last_one_is_refused_until_the_warning_was_seen()
    {
        var seed = await TwoBackupsAsync();
        Assert.Equal(BackupDeleteWarning.None, await WarningAsync(seed.Store(), seed.Newer));
        await DeleteAsync(seed.Store(), seed.Older, BackupDeleteWarning.None);

        var refused = await DeleteAsync(seed.Store(), seed.Newer, BackupDeleteWarning.None);

        Assert.Equal(BackupArtifactDeleteKind.WarningRequired, refused.Kind);
        Assert.Equal(BackupDeleteWarning.LastBackup, refused.Check!.Warning);
        Assert.Equal(BackupReplicaStatus.Available, await StatusAsync(seed, seed.Newer));
        Assert.Equal(BackupArtifactDeleteKind.Requested, (await DeleteAsync(seed.Store(), seed.Newer, BackupDeleteWarning.LastBackup)).Kind);
    }

    [Fact]
    public async Task Two_deletions_at_the_same_time_cannot_both_remove_the_last_backups()
    {
        var seed = await TwoBackupsAsync();
        var gate = new RaceGate();

        var deletions = new[] { seed.Older, seed.Newer }.Select(backup => gate.Run(() => DeleteAsync(seed.Store(), backup, BackupDeleteWarning.None))).ToArray();
        gate.Open();
        var results = await Task.WhenAll(deletions);

        Assert.Equal([BackupArtifactDeleteKind.Requested, BackupArtifactDeleteKind.WarningRequired], results.Select(result => result.Kind).Order());
    }

    [Fact]
    public async Task Copies_in_several_places_count_as_one_backup()
    {
        var seed = await TwoBackupsAsync();
        await DeleteAsync(seed.Store(), seed.Older, BackupDeleteWarning.None);
        await using (var context = seed.Harness.Database.CreatePlatformContext())
        {
            var artifact = await context.BackupArtifacts.Include(entity => entity.Replicas).SingleAsync(entity => entity.Id == seed.Newer.ArtifactId);
            var first = artifact.Replicas.Single();
            var connection = await BackupStoreHarness.EnsureConnectionAsync(seed.Harness.Database, artifact.TenantId, StorageProviderTypes.Central);
            var copy = new BackupReplica(Guid.NewGuid(), artifact.TenantId, artifact.Id, StorageProviderTypes.Central, connection.Id.ToString("D"), first.Key, first.SizeBytes,
                first.Checksum, "sha256", "Verified", "ReadBack", T0, T0, first.ExecutionLocation, storageConnectionId: connection.Id);
            artifact.AddRepairedReplica(copy);
            context.BackupReplicas.Add(copy);
            await context.SaveChangesAsync();
        }

        Assert.Equal(BackupDeleteWarning.LastBackup, await WarningAsync(seed.Store(), seed.Newer));
    }

    [Fact]
    public async Task Another_backup_that_the_storage_cannot_confirm_is_not_reported_as_missing()
    {
        var seed = await TwoBackupsAsync();
        var store = seed.Store(replica => replica.Id != seed.Older.ReplicaId);

        var check = (await store.CheckDeleteAsync(seed.Newer.TenantId, seed.Newer.ArtifactId, Now, default))!;

        Assert.Equal((BackupDeleteWarning.OthersUnconfirmed, BackupDeletionCheck.StorageUnreachable), (check.Warning, check.Reason));
        Assert.Equal(BackupArtifactDeleteKind.WarningRequired, (await DeleteAsync(store, seed.Newer, BackupDeleteWarning.None)).Kind);
        Assert.Equal(BackupArtifactDeleteKind.Requested, (await DeleteAsync(store, seed.Newer, BackupDeleteWarning.OthersUnconfirmed)).Kind);
    }

    [Fact]
    public async Task The_unconfirmed_warning_does_not_cover_a_backup_that_is_now_the_last_one()
    {
        var seed = await TwoBackupsAsync();
        await DeleteAsync(seed.Store(), seed.Older, BackupDeleteWarning.None);

        var refused = await DeleteAsync(seed.Store(), seed.Newer, BackupDeleteWarning.OthersUnconfirmed);

        Assert.Equal(BackupArtifactDeleteKind.WarningRequired, refused.Kind);
        Assert.Equal(BackupDeleteWarning.LastBackup, refused.Check!.Warning);
    }

    private static async Task ExecuteAsync(Seed seed, FormattableString sql)
    {
        await using var context = seed.Harness.Database.CreateOwnerContext();
        await context.Database.ExecuteSqlAsync(sql);
    }

    [Theory]
    [InlineData("other-database")]
    [InlineData("awaits-automatic-deletion")]
    [InlineData("differential")]
    [InlineData("log")]
    [InlineData("physical")]
    public async Task A_backup_that_cannot_stand_in_for_this_one_does_not_silence_the_warning(string other)
    {
        var seed = await TwoBackupsAsync();
        await ExecuteAsync(seed, other switch
        {
            "other-database" => (FormattableString)$"UPDATE backup_runs SET \"Configuration\" = jsonb_set(\"Configuration\"::jsonb, '{{Database}}', '\"Archive\"') WHERE \"Id\" = {seed.Older.RunId}",
            "awaits-automatic-deletion" => $"UPDATE backup_replicas SET \"Status\" = 'DeletePending', \"DeleteReason\" = 'RetentionExpired', \"DeleteRequestedAt\" = now(), \"DeleteAfter\" = now() WHERE \"Id\" = {seed.Older.ReplicaId}",
            "differential" => $"UPDATE backup_artifacts SET \"BackupType\" = 'Differential' WHERE \"Id\" = {seed.Older.ArtifactId}",
            "log" => $"UPDATE backup_artifacts SET \"BackupType\" = 'TransactionLog' WHERE \"Id\" = {seed.Older.ArtifactId}",
            _ => $"UPDATE backup_artifacts SET \"SourceMetadataJson\" = '{{\"engine\":\"postgres\",\"details\":{{\"archive-format\":\"physical-tar\"}}}}' WHERE \"Id\" = {seed.Older.ArtifactId}"
        });

        Assert.Equal(BackupDeleteWarning.LastBackup, await WarningAsync(seed.Store(), seed.Newer));
    }

    [Fact]
    public async Task Physical_backups_stand_in_for_each_other_and_the_last_one_is_download_only()
    {
        var seed = await TwoBackupsAsync();
        await ExecuteAsync(seed, $"UPDATE backup_artifacts SET \"SourceMetadataJson\" = '{{\"engine\":\"postgres\",\"details\":{{\"archive-format\":\"physical-tar\"}}}}' WHERE \"Id\" IN ({seed.Older.ArtifactId}, {seed.Newer.ArtifactId})");
        Assert.Equal(BackupDeleteWarning.None, await WarningAsync(seed.Store(), seed.Newer));
        await DeleteAsync(seed.Store(), seed.Older, BackupDeleteWarning.None);

        var check = (await seed.Store().CheckDeleteAsync(seed.Newer.TenantId, seed.Newer.ArtifactId, Now, default))!;

        Assert.Equal((BackupDeleteWarning.LastBackup, BackupDeletionCheck.DownloadOnly), (check.Warning, check.Reason));
    }

    [Fact]
    public async Task The_audit_entry_names_the_confirmed_warning()
    {
        var seed = await TwoBackupsAsync();
        await DeleteAsync(seed.Store(), seed.Older, BackupDeleteWarning.None);
        await DeleteAsync(seed.Store(), seed.Newer, BackupDeleteWarning.LastBackup);

        await using var context = seed.Harness.Database.CreateOwnerContext();
        var details = await context.AuditEvents.AsNoTracking().Where(audit => audit.TargetId == seed.Newer.ArtifactId.ToString("D"))
            .Select(audit => audit.DetailsJson).SingleAsync();

        Assert.Contains("last_backup", details);
    }

    [Fact]
    public async Task A_storage_that_hangs_does_not_hide_a_healthy_one()
    {
        var seed = await TwoBackupsAsync();
        var harness = seed.Harness;
        var job = (await harness.Store().GetJobAsync(seed.Older.TenantId, seed.Older.JobId, default))!;
        var hanging = await RetentionKit.SeedAsync(harness, new StoreAgent(seed.Older.TenantId, job.AgentId), job, T0.AddHours(2));
        await ExecuteAsync(seed, $"UPDATE backup_replicas SET \"StorageTarget\" = 'hanging' WHERE \"Id\" = {hanging.ReplicaId}");
        var store = new RetentionStoreFacade(harness.Database.Options, probe: new DelegateProbe((replica, _) =>
            replica.Id == hanging.ReplicaId ? new TaskCompletionSource<bool>().Task : Task.FromResult(true)));

        Assert.Equal(BackupDeleteWarning.None, await WarningAsync(store, seed.Newer));
    }

    [Fact]
    public async Task Copies_on_an_offline_computer_are_unconfirmed()
    {
        var seed = await TwoBackupsAsync(BackupStorageExecutionLocation.Agent);

        var check = (await seed.Store().CheckDeleteAsync(seed.Newer.TenantId, seed.Newer.ArtifactId, Now, default))!;

        Assert.Equal((BackupDeleteWarning.OthersUnconfirmed, BackupDeletionCheck.AgentOffline), (check.Warning, check.Reason));
    }

    [Fact]
    public async Task The_api_checks_refuses_with_a_code_and_accepts_the_seen_warning()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var backup = await AcceptBackupAsync(scenario, await CreateJobAsync(scenario));

        using var check = await scenario.Admin.GetAsync(scenario.Root + $"/backup-artifacts/{backup.ArtifactId}/delete-check");
        using var refused = await scenario.Admin.SendAsync(HttpMethod.Delete, scenario.Root + $"/backup-artifacts/{backup.ArtifactId}");
        using var accepted = await scenario.Admin.SendAsync(HttpMethod.Delete, scenario.Root + $"/backup-artifacts/{backup.ArtifactId}?seenWarning=last_backup");

        Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        Assert.Equal("last_backup", AgentWorld.ReadJson(check).GetProperty("warning").GetString());
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("last_backup", AgentWorld.ReadJson(refused).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
    }
}

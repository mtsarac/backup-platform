using System.Net;
using static BackupPlatform.IntegrationTests.RetentionApiSupport;

namespace BackupPlatform.IntegrationTests;

public sealed class RetentionApiStorageFlowTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 5, 8, 30, 0, TimeSpan.Zero);
    private static readonly TimeSpan One = TimeSpan.FromSeconds(1);

    private readonly string _root = Directory.CreateTempSubdirectory("retention-api-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string Stage(string key)
    {
        var path = Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, new string('b', 1024));
        return path;
    }

    private async Task<(BackupApiScenario Scenario, AcceptedBackup Backup, string Path)> ScenarioWithStagedBackupAsync(object? retention, bool storageConfigured = true, bool withNewer = false)
    {
        var scenario = await BackupApiScenario.CreateAsync(fixture, WorkerConfiguration(storageConfigured ? _root : null), new MutableClock(Start));
        var jobId = await CreateJobAsync(scenario, retention);
        string path = string.Empty;
        var backup = await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => path = Stage(key));
        if (withNewer)
        {
            scenario.Clock.Advance(One);
            await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => Stage(key));
        }
        return (scenario, backup, path);
    }

    [Fact]
    public async Task AnExpiredBackupIsSoftDeletedFirstAndTheFileIsRemovedOnlyAfterTheGracePeriodWhileHistoryStays()
    {
        var (scenario, backup, path) = await ScenarioWithStagedBackupAsync(Policy(true, 1.5, 2), withNewer: true);
        await using var _ = scenario;
        var accepted = backup.AcceptedAt;

        await RunRetentionAsync(scenario);
        Assert.Equal("Available", (await ArtifactAsync(scenario, backup.ArtifactId)).GetProperty("state").GetString());

        scenario.Clock.Advance(One);
        var expiry = await RunRetentionAsync(scenario);
        var pending = await ArtifactAsync(scenario, backup.ArtifactId);
        var pendingReplica = ReplicaOf(pending);
        Assert.Equal(0, expiry.Deleted);
        Assert.Equal("DeletePending", pending.GetProperty("state").GetString());
        Assert.Equal("RetentionExpired", pending.GetProperty("deleteReason").GetString());
        Assert.Equal("DeletePending", pendingReplica.GetProperty("status").GetString());
        Assert.True(pendingReplica.GetProperty("usable").GetBoolean());
        Assert.Equal(accepted + 2 * One + 2 * One, pendingReplica.GetProperty("deleteAfter").GetDateTimeOffset());
        Assert.True(File.Exists(path));

        scenario.Clock.Advance(One);
        await RunRetentionAsync(scenario);
        Assert.True(File.Exists(path));
        Assert.Equal("DeletePending", ReplicaOf(await ArtifactAsync(scenario, backup.ArtifactId)).GetProperty("status").GetString());

        scenario.Clock.Advance(One);
        var cycle = await RunRetentionAsync(scenario);

        Assert.Equal(0, cycle.Failed);
        Assert.False(File.Exists(path));
        var deleted = await ArtifactAsync(scenario, backup.ArtifactId);
        var replica = ReplicaOf(deleted);
        Assert.Equal("Deleted", deleted.GetProperty("state").GetString());
        Assert.Equal("Deleted", replica.GetProperty("status").GetString());
        Assert.False(replica.GetProperty("usable").GetBoolean());
        Assert.Equal(scenario.Clock.GetUtcNow(), replica.GetProperty("deletedAt").GetDateTimeOffset());
        Assert.Equal(backup.Key, replica.GetProperty("key").GetString());
        Assert.Equal(new string('b', 64), replica.GetProperty("checksum").GetString());

        var run = await scenario.RunAsync(backup.RunId);
        Assert.Equal("Succeeded", BackupApiScenario.StatusOf(run));
        Assert.Equal(backup.ArtifactId, ArtifactOf(run).GetProperty("id").GetGuid());
        Assert.Equal("Deleted", ArtifactOf(run).GetProperty("state").GetString());
        using var list = await scenario.Admin.GetAsync(scenario.Root + "/backup-artifacts");
        var items = AgentWorld.ReadJson(list).GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Contains(items.EnumerateArray(), item => item.GetProperty("id").GetGuid() == backup.ArtifactId);

        using var deleteAgain = await DeleteArtifactAsync(scenario, backup.ArtifactId);
        using var cancel = await CancelDeleteAsync(scenario, backup.ArtifactId);
        Assert.Equal(HttpStatusCode.Conflict, deleteAgain.StatusCode);
        Assert.Equal("already_deleted", AgentWorld.ReadJson(deleteAgain).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal("not_cancellable", AgentWorld.ReadJson(cancel).GetProperty("error").GetString());
    }

    [Fact]
    public async Task CancellingDuringTheGracePeriodKeepsTheFileAndPinsTheExpiredBackupSoItIsNotDeletedAgain()
    {
        var (scenario, backup, path) = await ScenarioWithStagedBackupAsync(Policy(true, 1.5, 2), withNewer: true);
        await using var _ = scenario;
        scenario.Clock.Advance(One);
        await RunRetentionAsync(scenario);
        Assert.Equal("DeletePending", (await ArtifactAsync(scenario, backup.ArtifactId)).GetProperty("state").GetString());

        using var cancel = await CancelDeleteAsync(scenario, backup.ArtifactId);

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var restored = AgentWorld.ReadJson(cancel);
        Assert.Equal("Available", restored.GetProperty("state").GetString());
        Assert.Equal(scenario.Clock.GetUtcNow(), restored.GetProperty("retentionPinnedAt").GetDateTimeOffset());
        foreach (var advance in new[] { 10 * One, TimeSpan.FromDays(1) })
        {
            scenario.Clock.Advance(advance);
            await RunRetentionAsync(scenario);
            Assert.True(File.Exists(path));
            var artifact = await ArtifactAsync(scenario, backup.ArtifactId);
            Assert.Equal("Available", artifact.GetProperty("state").GetString());
            Assert.Equal("Available", ReplicaOf(artifact).GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task AManualDeleteNeverRemovesTheFileItselfOnlyTheWorkerDoesAfterTheGracePeriod()
    {
        var (scenario, backup, path) = await ScenarioWithStagedBackupAsync(retention: null);
        await using var _ = scenario;

        using var request = await DeleteArtifactAsync(scenario, backup.ArtifactId);
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        Assert.True(File.Exists(path));
        await RunRetentionAsync(scenario);
        Assert.True(File.Exists(path));

        scenario.Clock.Advance(TimeSpan.FromHours(24) - One);
        await RunRetentionAsync(scenario);
        Assert.True(File.Exists(path));
        Assert.Equal("DeletePending", (await ArtifactAsync(scenario, backup.ArtifactId)).GetProperty("state").GetString());

        scenario.Clock.Advance(One);
        await RunRetentionAsync(scenario);
        Assert.False(File.Exists(path));
        Assert.Equal("Deleted", (await ArtifactAsync(scenario, backup.ArtifactId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task AFileThatIsAlreadyGoneCountsAsDeleted()
    {
        var (scenario, backup, path) = await ScenarioWithStagedBackupAsync(Policy(true, 1.5, 2), withNewer: true);
        await using var _ = scenario;
        scenario.Clock.Advance(One);
        await RunRetentionAsync(scenario);
        File.Delete(path);

        scenario.Clock.Advance(2 * One);
        await RunRetentionAsync(scenario);

        var replica = ReplicaOf(await ArtifactAsync(scenario, backup.ArtifactId));
        Assert.Equal("Deleted", replica.GetProperty("status").GetString());
    }

    [Fact]
    public async Task AReplicaOnAStorageTheBackendCannotReachFailsWithAStableCodeAndRetriesWithBackoffInsteadOfSpinning()
    {
        var (scenario, backup, path) = await ScenarioWithStagedBackupAsync(Policy(true, 1.5, 2), storageConfigured: false, withNewer: true);
        await using var _ = scenario;
        using var requested = await DeleteArtifactAsync(scenario, backup.ArtifactId);
        Assert.True(requested.IsSuccessStatusCode);
        scenario.Clock.Advance(2 * One);

        await RunRetentionAsync(scenario);

        var failedAt = scenario.Clock.GetUtcNow();
        var failed = await ArtifactAsync(scenario, backup.ArtifactId);
        var replica = ReplicaOf(failed);
        Assert.Equal("DeleteFailed", failed.GetProperty("state").GetString());
        Assert.Equal("DeleteFailed", replica.GetProperty("status").GetString());
        Assert.Equal("storage_not_configured", replica.GetProperty("deleteFailureCode").GetString());
        Assert.Equal(1, replica.GetProperty("deleteAttempts").GetInt32());
        var next = replica.GetProperty("deleteNextAttemptAt").GetDateTimeOffset();
        Assert.InRange(next - failedAt, One, TimeSpan.FromHours(1));
        Assert.True(File.Exists(path));

        var again = await RunRetentionAsync(scenario);
        Assert.Equal(0, again.DeletionsClaimed);
        var unchanged = ReplicaOf(await ArtifactAsync(scenario, backup.ArtifactId));
        Assert.Equal(1, unchanged.GetProperty("deleteAttempts").GetInt32());
        Assert.Equal(next, unchanged.GetProperty("deleteNextAttemptAt").GetDateTimeOffset());

        scenario.Clock.Advance(next - failedAt);
        await RunRetentionAsync(scenario);

        var retried = ReplicaOf(await ArtifactAsync(scenario, backup.ArtifactId));
        Assert.Equal(2, retried.GetProperty("deleteAttempts").GetInt32());
        Assert.Equal("DeleteFailed", retried.GetProperty("status").GetString());
        Assert.True(retried.GetProperty("deleteNextAttemptAt").GetDateTimeOffset() - scenario.Clock.GetUtcNow() >= next - failedAt);
    }

    [Fact]
    public async Task ShorteningThePeriodFrom365DaysTo7DaysMovesTheApiDateAndMarksTheOldBackup()
    {
        var scenario = await BackupApiScenario.CreateAsync(fixture, WorkerConfiguration(_root), new MutableClock(Start));
        await using var _ = scenario;
        var jobId = await CreateJobAsync(scenario, Policy(true, 365 * 86400d, 2));
        var old = await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => Stage(key));

        Assert.Equal(old.AcceptedAt + TimeSpan.FromDays(365), (await ArtifactAsync(scenario, old.ArtifactId)).GetProperty("retentionExpiresAt").GetDateTimeOffset());

        using (var change = await PutRetentionAsync(scenario, jobId, Policy(keepForSeconds: 7 * 86400d)))
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.Equal(old.AcceptedAt + TimeSpan.FromDays(7), (await ArtifactAsync(scenario, old.ArtifactId)).GetProperty("retentionExpiresAt").GetDateTimeOffset());

        scenario.Clock.Advance(TimeSpan.FromDays(8));
        using (var login = await scenario.Admin.SendAsync(HttpMethod.Post, "/api/auth/login",
            new { loginIdentifier = scenario.Setup.Account.Identifier, password = scenario.Setup.Account.Password }))
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => Stage(key));
        await RunRetentionAsync(scenario);

        var marked = await ArtifactAsync(scenario, old.ArtifactId);
        Assert.Equal("DeletePending", marked.GetProperty("state").GetString());
        Assert.Equal("RetentionExpired", marked.GetProperty("deleteReason").GetString());
    }

    [Fact]
    public async Task LengtheningThePeriodMovesEveryApiDateAndKeepsTheOldBackup()
    {
        var scenario = await BackupApiScenario.CreateAsync(fixture, WorkerConfiguration(_root), new MutableClock(Start));
        await using var _ = scenario;
        var jobId = await CreateJobAsync(scenario, Policy(true, 2, 2));
        var older = await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => Stage(key));
        scenario.Clock.Advance(One);
        var newer = await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => Stage(key));

        using (var change = await PutRetentionAsync(scenario, jobId, Policy(keepForSeconds: 30 * 86400d)))
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.Equal(older.AcceptedAt + TimeSpan.FromDays(30), (await ArtifactAsync(scenario, older.ArtifactId)).GetProperty("retentionExpiresAt").GetDateTimeOffset());
        Assert.Equal(newer.AcceptedAt + TimeSpan.FromDays(30), (await ArtifactAsync(scenario, newer.ArtifactId)).GetProperty("retentionExpiresAt").GetDateTimeOffset());

        scenario.Clock.Advance(TimeSpan.FromDays(10));
        await RunRetentionAsync(scenario);

        Assert.Equal("Available", (await ArtifactAsync(scenario, older.ArtifactId)).GetProperty("state").GetString());
        Assert.Equal("Available", (await ArtifactAsync(scenario, newer.ArtifactId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task TurningRetentionOffRemovesTheApiDateAndKeepsTheBackup()
    {
        var scenario = await BackupApiScenario.CreateAsync(fixture, WorkerConfiguration(_root), new MutableClock(Start));
        await using var _ = scenario;
        var jobId = await CreateJobAsync(scenario, Policy(true, 2, 2));
        var backup = await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => Stage(key));

        using (var change = await PutRetentionAsync(scenario, jobId, Policy(enabled: false)))
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.True(IsNull(await ArtifactAsync(scenario, backup.ArtifactId), "retentionExpiresAt"));

        scenario.Clock.Advance(TimeSpan.FromDays(3650));
        await RunRetentionAsync(scenario);

        Assert.Equal("Available", (await ArtifactAsync(scenario, backup.ArtifactId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task CancellingAManualDeletePastTheCurrentLimitPinsTheBackupAgainstRetention()
    {
        var scenario = await BackupApiScenario.CreateAsync(fixture, WorkerConfiguration(_root), new MutableClock(Start));
        await using var _ = scenario;
        var jobId = await CreateJobAsync(scenario, Policy(true, 365 * 86400d, 2));
        var old = await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => Stage(key));

        using (var change = await PutRetentionAsync(scenario, jobId, Policy(keepForSeconds: 7 * 86400d)))
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        scenario.Clock.Advance(TimeSpan.FromDays(8));
        using (var login = await scenario.Admin.SendAsync(HttpMethod.Post, "/api/auth/login",
            new { loginIdentifier = scenario.Setup.Account.Identifier, password = scenario.Setup.Account.Password }))
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await AcceptBackupAsync(scenario, jobId, claim => ManagedKey(scenario, jobId, claim), key => Stage(key));

        using var delete = await DeleteArtifactAsync(scenario, old.ArtifactId);
        Assert.True(delete.IsSuccessStatusCode);
        using var cancel = await CancelDeleteAsync(scenario, old.ArtifactId);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.False(IsNull(await ArtifactAsync(scenario, old.ArtifactId), "retentionPinnedAt"));

        await RunRetentionAsync(scenario);

        Assert.Equal("Available", (await ArtifactAsync(scenario, old.ArtifactId)).GetProperty("state").GetString());
    }
}

using BackupPlatform.Domain.Backups;

namespace BackupPlatform.IntegrationTests;

public sealed class RetentionCompleteRunTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    private static readonly TimeSpan Grace = TimeSpan.FromHours(6);
    private static readonly DateTimeOffset Older = RetentionWorld.Accepted;
    private static readonly DateTimeOffset Scan = Older + Keep + TimeSpan.FromHours(3);
    private static readonly BackupSkippedFiles Skipped = new(1, [new("locked.bin", "Locked")]);
    private readonly RetentionWorld _world = new(fixture);

    [Fact]
    public async Task AnOlderCompleteRunSurvivesExpiryWhileEveryNewerRunIsIncomplete()
    {
        var agent = await _world.Harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(_world.Harness, agent, RetentionKit.Policy(keepFor: Keep, grace: Grace));
        var older = await RetentionKit.SeedAsync(_world.Harness, agent, job, Older);
        await RetentionKit.SeedAsync(_world.Harness, agent, job, Older.AddSeconds(1), skippedFiles: Skipped);

        await _world.Store().ApplyExpiredRetentionAsync(Scan, 1000, default);

        Assert.Equal(BackupReplicaStatus.Available, (await _world.ReplicaAsync(older.ReplicaId)).Status);
    }

    [Fact]
    public async Task AnOlderRunExpiresOnceANewerCompleteRunExists()
    {
        var agent = await _world.Harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(_world.Harness, agent, RetentionKit.Policy(keepFor: Keep, grace: Grace));
        var older = await RetentionKit.SeedAsync(_world.Harness, agent, job, Older);
        await RetentionKit.SeedAsync(_world.Harness, agent, job, Older.AddSeconds(1));

        await _world.Store().ApplyExpiredRetentionAsync(Scan, 1000, default);

        Assert.Equal(BackupReplicaStatus.DeletePending, (await _world.ReplicaAsync(older.ReplicaId)).Status);
    }
}

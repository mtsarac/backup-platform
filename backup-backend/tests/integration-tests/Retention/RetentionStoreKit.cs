using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

internal sealed class RetentionWorld(PostgreSqlFixture database)
{
    public static readonly DateTimeOffset Accepted = new(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(1);

    private const int MaxStoreConnections = 16;

    public PostgreSqlFixture Database { get; } = database;
    public BackupStoreHarness Harness { get; } = new(database);

    public RetentionStoreFacade Store() => new(new DbContextOptionsBuilder<PlatformDbContext>()
        .UseNpgsql(new NpgsqlConnectionStringBuilder(Database.ConnectionString) { MaxPoolSize = MaxStoreConnections }.ConnectionString).Options);

    public async Task<SeededBackup> SeedAsync(BackupRetentionPolicy? policy = null, DateTimeOffset? acceptedAt = null, bool withNewer = false)
    {
        var agent = await Harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(Harness, agent, policy);
        var backup = await RetentionKit.SeedAsync(Harness, agent, job, acceptedAt ?? Accepted);
        if (withNewer) await RetentionKit.SeedAsync(Harness, agent, job, (acceptedAt ?? Accepted).AddSeconds(1));
        return backup;
    }

    public async Task<BackupReplica> ReplicaAsync(Guid replicaId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.BackupReplicas.AsNoTracking().SingleAsync(replica => replica.Id == replicaId);
    }

    public async Task<BackupArtifact> ArtifactAsync(Guid artifactId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.BackupArtifacts.AsNoTracking().Include(artifact => artifact.Replicas).SingleAsync(artifact => artifact.Id == artifactId);
    }

    public async Task<DateTimeOffset> RequestDeleteAsync(RetentionStoreFacade store, SeededBackup backup, DateTimeOffset now, Guid? userId = null)
    {
        var result = await store.RequestDeleteAsync(backup.TenantId, backup.ArtifactId, userId ?? Guid.NewGuid(), now, default);
        Assert.Equal(BackupArtifactDeleteKind.Requested, result.Kind);
        return (await ReplicaAsync(backup.ReplicaId)).DeleteAfter!.Value;
    }

    public static async Task<ClaimedReplicaDeletion?> ClaimAsync(RetentionStoreFacade store, SeededBackup backup, DateTimeOffset now, string owner = "node-a") =>
        Mine(await store.ClaimDueDeletionsAsync(owner, now, Lease, 500, default), backup).SingleOrDefault();

    public static IEnumerable<ClaimedReplicaDeletion> Mine(IEnumerable<ClaimedReplicaDeletion> claims, SeededBackup backup) =>
        claims.Where(claim => claim.ReplicaId == backup.ReplicaId);
}

internal sealed class RaceGate
{
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<T> Run<T>(Func<Task<T>> action) => Task.Run(async () =>
    {
        await _open.Task;
        return await action();
    });

    public void Open() => _open.SetResult();
}

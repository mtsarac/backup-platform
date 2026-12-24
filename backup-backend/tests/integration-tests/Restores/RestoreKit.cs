using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

internal sealed record RestoreSeed(StoreAgent Agent, SeededBackup Backup)
{
    public TenantId TenantId => Agent.TenantId;
    public AgentId AgentId => Agent.AgentId;
    public Guid ArtifactId => Backup.ArtifactId;
    public Guid ReplicaId => Backup.ReplicaId;
}

internal sealed class RestoreWorld(PostgreSqlFixture database)
{
    public static readonly DateTimeOffset Accepted = RetentionWorld.Accepted;
    public static readonly DateTimeOffset Now = Accepted.AddHours(1);
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Unclaimed = TimeSpan.FromHours(1);
    public static readonly string Fingerprint = new('f', 64);
    private const int MaxStoreConnections = 16;

    public PostgreSqlFixture Database { get; } = database;
    public RetentionWorld Retention { get; } = new(database);
    public BackupStoreHarness Harness => Retention.Harness;

    public RestoreStoreFacade Store() => new(Options());

    public RestoreStoreFacade Store(IBackupStorageResolver storage) => new(Options(), storage);

    public RunStoreFacade BackupStore() => Harness.Store(BackupStoreHarness.Limits());

    public PostgreSqlAgentReplicaDeletionStore AgentDeletionStore() => new(Options(), new BackupRetentionOptions(), DelegateProbe.AllStored, CallerRetentionClock.Instance);

    private DbContextOptions<PlatformDbContext> Options() => new DbContextOptionsBuilder<PlatformDbContext>()
        .UseNpgsql(new NpgsqlConnectionStringBuilder(Database.ConnectionString) { MaxPoolSize = MaxStoreConnections }.ConnectionString).Options;


    public async Task<RestoreSeed> SeedCentralAsync(BackupRetentionPolicy? policy = null, string? sourceMetadataJson = null, bool withNewer = false)
    {
        var agent = await Harness.AddAgentAsync();
        await EnableRestoreAsync(agent);
        var job = await RetentionKit.AddJobAsync(Harness, agent, policy);
        var backup = await RetentionKit.SeedAsync(Harness, agent, job, Accepted, storageProvider: "central", storageTarget: "central", sourceMetadataJson: sourceMetadataJson);
        if (withNewer) await RetentionKit.SeedAsync(Harness, agent, job, Accepted.AddSeconds(1), storageProvider: "central", storageTarget: "central");
        return new RestoreSeed(agent, backup);
    }

    public async Task<RestoreSeed> SeedAgentLocalAsync(BackupRetentionPolicy? policy = null)
    {
        var agent = await Harness.AddAgentAsync();
        await EnableRestoreAsync(agent);
        var job = await RetentionKit.AddJobAsync(Harness, agent, policy, BackupStorageExecutionLocation.Agent);
        return new RestoreSeed(agent, await RetentionKit.SeedAsync(Harness, agent, job, Accepted, storageProvider: "local", storageTarget: "local"));
    }

    public async Task<SeededBackup> SeedAnotherAsync(RestoreSeed seed, BackupRetentionPolicy? policy = null)
    {
        var job = await RetentionKit.AddJobAsync(Harness, seed.Agent, policy);
        return await RetentionKit.SeedAsync(Harness, seed.Agent, job, Accepted, storageProvider: "central", storageTarget: "central");
    }

    public async Task<StoreAgent> AddAgentAsync(TenantId tenantId, bool canRestore = true)
    {
        var agent = new StoreAgent(tenantId, await Harness.AddAgentToAsync(tenantId));
        if (canRestore) await EnableRestoreAsync(agent);
        return agent;
    }

    public async Task EnableRestoreAsync(StoreAgent agent, CapabilitySupport support = CapabilitySupport.Supported)
    {
        await using var context = Database.CreatePlatformContext();
        context.AgentCapabilities.Add(new AgentCapabilityRecord(agent.AgentId, agent.TenantId, RestoreAgentCapability.Identifier, support, null, "revision-1", Accepted));
        await context.SaveChangesAsync();
    }


    public static RestoreCommand Command(TenantId tenantId, Guid artifactId, AgentId agentId, string? key = null, Guid? replicaId = null, string? fingerprint = null,
        DateTimeOffset? now = null, RestoreMode mode = RestoreMode.NewDatabase, string databaseName = "Restored", RestoreOptions? options = null, Guid? requestedBy = null) =>
        new(tenantId, artifactId, replicaId, agentId, new RestoreTarget("sql-target", 1433, true, null, true, false), databaseName, mode, mode == RestoreMode.ReplaceExistingDatabase,
            options ?? RestoreOptions.Default, key ?? Guid.NewGuid().ToString("N"), fingerprint ?? Fingerprint, requestedBy, now ?? Now);

    public static RestoreCommand Command(RestoreSeed seed, string? key = null, Guid? replicaId = null, string? fingerprint = null, DateTimeOffset? now = null,
        RestoreMode mode = RestoreMode.NewDatabase, string databaseName = "Restored") =>
        Command(seed.TenantId, seed.ArtifactId, seed.AgentId, key, replicaId, fingerprint, now, mode, databaseName);

    public async Task<RestoreOperation> CreateAsync(RestoreSeed seed, RestoreStoreFacade? store = null, DateTimeOffset? now = null, string? key = null,
        RestoreMode mode = RestoreMode.NewDatabase, string databaseName = "Restored")
    {
        var result = await (store ?? Store()).CreateAsync(Command(seed, key, now: now, mode: mode, databaseName: databaseName), default);
        Assert.Equal(RestoreCreateOutcome.Created, result.Outcome);
        return result.Operation!;
    }

    public static Task<RestoreClaim?> ClaimAsync(RestoreStoreFacade store, StoreAgent agent, DateTimeOffset at) =>
        store.ClaimNextAsync(agent.TenantId, agent.AgentId, at, Lease, Unclaimed, default);

    public static async Task<RestoreClaim> MustClaimAsync(RestoreStoreFacade store, StoreAgent agent, DateTimeOffset at) =>
        await ClaimAsync(store, agent, at) ?? throw new Xunit.Sdk.XunitException("The agent was expected to claim a restore but nothing was handed out.");

    public static RestoreLeaseCommand Command(RestoreClaim claim, DateTimeOffset at, Guid? token = null) =>
        new(claim.Operation.TenantId, claim.Operation.AgentId, claim.Attempt.Id, token ?? claim.Attempt.LeaseToken!.Value, at)
        { SoftwareVersion = "1.2.3", ProtocolVersion = "1.0", Platform = "Linux" };

    public static async Task StartAsync(RestoreStoreFacade store, RestoreClaim claim, DateTimeOffset at)
    {
        var outcome = await store.StartAsync(Command(claim, at), Lease, default);
        Assert.Equal(BackupMutationResult.Accepted, outcome.Result);
    }

    public static Task<BackupMutationResult> ProgressAsync(RestoreStoreFacade store, RestoreClaim claim, DateTimeOffset at, string stage, double? percent = null) =>
        store.ReportProgressAsync(Command(claim, at), new RestoreProgress(stage, percent), default);

    public static Task<BackupMutationResult> CompleteAsync(RestoreStoreFacade store, RestoreClaim claim, DateTimeOffset at, RestoreCompletion completion, Guid? token = null) =>
        store.CompleteAsync(Command(claim, at, token), completion, default);

    public static RestoreCompletion Succeeded(string? resultJson = "{\"databaseState\":\"ONLINE\"}") => new(RestoreStatus.Succeeded, null, RestoreTargetState.Online, resultJson);

    public static RestoreCompletion Failed(string code = RestoreAgentFailureCodes.SqlRestoreFailed, RestoreTargetState state = RestoreTargetState.NotModified) => new(RestoreStatus.Failed, code, state, null);

    public static RestoreCompletion Cancelled(RestoreTargetState state = RestoreTargetState.PartiallyRestored) => new(RestoreStatus.Cancelled, RestoreFailureCodes.Cancelled, state, null);

    public static async Task<RestoreClaim> RunToAsync(RestoreStoreFacade store, StoreAgent agent, DateTimeOffset at, string? stage = null)
    {
        var claim = await MustClaimAsync(store, agent, at);
        await StartAsync(store, claim, at);
        if (stage is not null) Assert.Equal(BackupMutationResult.Accepted, await ProgressAsync(store, claim, at, stage));
        return claim;
    }


    public async Task<RestoreOperation> OperationAsync(Guid restoreId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.RestoreOperations.AsNoTracking().Include(operation => operation.Attempts).Include(operation => operation.Parts).Include(operation => operation.Pins)
            .AsSplitQuery().SingleAsync(operation => operation.Id == restoreId);
    }

    public async Task<int> CountOperationsAsync(Guid artifactId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.RestoreOperations.CountAsync(operation => operation.ArtifactId == artifactId);
    }

    public async Task<int> ActivePinsAsync(Guid replicaId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.RestoreReplicaPins.CountAsync(pin => pin.ReplicaId == replicaId && pin.ReleasedAt == null);
    }

    public Task<BackupReplica> ReplicaAsync(Guid replicaId) => Retention.ReplicaAsync(replicaId);

    public Task<DateTimeOffset> SoftDeleteAsync(RestoreSeed seed, DateTimeOffset at) => Retention.RequestDeleteAsync(Retention.Store(), seed.Backup, at);

    public async Task<int> ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(Database.OwnerConnectionString);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteNonQueryAsync();
    }

    public async Task<T?> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(Database.ConnectionString);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var value1 = await command.ExecuteScalarAsync();
        return value1 is null or DBNull ? default : (T)value1;
    }
}

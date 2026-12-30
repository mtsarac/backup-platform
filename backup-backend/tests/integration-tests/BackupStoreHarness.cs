using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Domain.Storage;
using Npgsql;
using Completion = BackupPlatform.Application.Backups.BackupCompletion;

namespace BackupPlatform.IntegrationTests;

internal sealed record StoreAgent(TenantId TenantId, AgentId AgentId);

internal sealed class BackupStoreHarness(PostgreSqlFixture database)
{
    public static readonly DateTimeOffset T0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    public static readonly string SourceHash = new('a', 64);
    public static readonly string ArtifactHash = new('b', 64);

    public const int Unbounded = 100_000;

    public PostgreSqlFixture Database { get; } = database;

    public static async Task<StorageConnection> EnsureConnectionAsync(PostgreSqlFixture database, TenantId tenantId, string provider)
    {
        await using var context = database.CreatePlatformContext();
        var existing = await context.StorageConnections.Where(row => row.TenantId == tenantId && row.ProviderType == provider)
            .OrderByDescending(row => row.IsDefault).ThenBy(row => row.CreatedAt).ThenBy(row => row.Id).FirstOrDefaultAsync();
        if (existing is not null) return existing;
        var isCentral = provider == StorageProviderTypes.Central;
        var connection = new StorageConnection(Guid.NewGuid(), tenantId, isCentral ? "Managed Storage" : "Local disk", provider,
            isCentral ? StorageOwnership.PlatformManaged : StorageOwnership.TenantManaged,
            new Dictionary<string, string>(), isDefault: true, T0);
        context.StorageConnections.Add(connection);
        await context.SaveChangesAsync();
        return connection;
    }

    private const int MaxStoreConnections = 16;

    public RunStoreFacade Store(BackupExecutionOptions? limits = null) => new(new DbContextOptionsBuilder<PlatformDbContext>()
        .UseNpgsql(new NpgsqlConnectionStringBuilder(Database.ConnectionString) { MaxPoolSize = MaxStoreConnections }.ConnectionString).Options, AdmitAllBackupAdmission.Instance, new BackupPlatform.ManagedService.Quota.QuotaOptions().ReservationTimeToLive, limits, () => 0);

    public static BackupExecutionOptions Limits(int agent = 1, int tenant = Unbounded, int global = Unbounded, Dictionary<string, int>? overrides = null) => new()
    {
        AgentMaxConcurrentBackups = agent,
        TenantMaxConcurrentBackups = tenant,
        GlobalMaxConcurrentBackups = global,
        TenantOverrides = overrides ?? []
    };

    public static async Task WithIsolatedDatabaseAsync(Func<BackupStoreHarness, Task> test)
    {
        var isolated = new PostgreSqlFixture();
        await isolated.InitializeAsync();
        try
        {
            await test(new BackupStoreHarness(isolated));
        }
        finally
        {
            await isolated.DisposeAsync();
        }
    }

    public async Task<TenantId> AddTenantAsync(bool withLocalDefault = true)
    {
        var tenantId = TenantId.New();
        await using var context = Database.CreatePlatformContext();
        context.Tenants.Add(new Tenant(tenantId, $"Backup tenant {tenantId.Value:N}"));
        await context.SaveChangesAsync();
        if (withLocalDefault) await EnsureConnectionAsync(Database, tenantId, "local");
        return tenantId;
    }

    public async Task<AgentId> AddAgentToAsync(TenantId tenantId)
    {
        var agentId = AgentId.New();
        await using var context = Database.CreatePlatformContext();
        var agent = new BackupPlatform.Domain.Agents.Agent(agentId, tenantId, new AgentSoftware(AgentPlatform.Linux, new Version(1, 0), new AgentProtocolVersion(1, 0)));
        agent.RecordEnrollment();
        context.Agents.Add(agent);
        context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agentId, tenantId,
            BackupPlatform.Contracts.Backups.BackupTaskProtocol.MultiDestinationCapability, BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
        context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agentId, tenantId,
            BackupPlatform.Contracts.Backups.BackupTaskProtocol.CentralUploadCapability, BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
        context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agentId, tenantId,
            BackupPlatform.Contracts.Backups.TaskStorageProtocol.DirectCapability, BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
        context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agentId, tenantId, "mssql.backup.full", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
        context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agentId, tenantId, "postgres.backup.full", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
        await context.SaveChangesAsync();
        return agentId;
    }

    public async Task<StoreAgent> AddAgentAsync()
    {
        var tenantId = await AddTenantAsync();
        return new StoreAgent(tenantId, await AddAgentToAsync(tenantId));
    }

    public async Task<BackupJob> AddJobAsync(StoreAgent agent, BackupOverlapPolicy overlap = BackupOverlapPolicy.Queue, BackupRetryPolicy? retry = null)
    {
        var connection = await EnsureConnectionAsync(Database, agent.TenantId, "local");
        var job = new BackupJob(Guid.NewGuid(), agent.TenantId, "Database", agent.AgentId,
            Configuration("local", BackupStorageExecutionLocation.Backend, connection.Id), T0, retry, overlap);
        return (await Store().CreateJobAsync(job, default))!;
    }

    public async Task<BackupRun> StartRunAsync(RunStoreFacade store, BackupJob job, string key, DateTimeOffset at)
    {
        var result = await store.StartRunAsync(job.TenantId, job.Id, key, at, default);
        Assert.Equal(BackupStartOutcome.Started, result.Outcome);
        return result.Run!;
    }

    public static Task<BackupClaim?> ClaimAsync(RunStoreFacade store, StoreAgent agent, DateTimeOffset at) =>
        store.ClaimNextAsync(agent.TenantId, agent.AgentId, at, Lease, default);

    public static BackupLeaseCommand Command(BackupClaim claim, DateTimeOffset at) => new(claim.Run.TenantId, claim.Run.AgentId,
        claim.Attempt.Id, claim.Attempt.LeaseToken!.Value, at) { SoftwareVersion = "1.0", ProtocolVersion = "1.0", Platform = "Linux" };

    public static async Task StartAttemptAsync(RunStoreFacade store, BackupClaim claim, DateTimeOffset at) =>
        Assert.Equal(BackupMutationResult.Accepted, await store.StartAttemptAsync(Command(claim, at), default));

    public static async Task CompleteAsync(RunStoreFacade store, BackupClaim claim, Completion completion, DateTimeOffset at) =>
        Assert.Equal(BackupMutationResult.Accepted, await store.CompleteAttemptAsync(Command(claim, at), completion, default));

    public static async Task CompleteWithCentralAsync(RunStoreFacade store, BackupClaim claim, Completion completion, DateTimeOffset at)
    {
        if (completion.Artifact?.Replicas.FirstOrDefault(replica => replica.StorageProvider == "central") is { } central)
            await PublishCentralUploadAsync(store.Options, claim.Run.TenantId, claim.Run.Id, claim.Attempt.Id, central.Key, central.SizeBytes, central.Checksum, at);
        await CompleteAsync(store, claim, completion, at);
    }

    public static Task PublishCentralUploadAsync(PostgreSqlFixture database, TenantId tenantId, Guid runId, Guid attemptId,
        string key, long sizeBytes, string checksum, DateTimeOffset at) =>
        PublishCentralUploadAsync(database.Options, tenantId, runId, attemptId, key, sizeBytes, checksum, at);

    internal static async Task PublishCentralUploadAsync(DbContextOptions<PlatformDbContext> options, TenantId tenantId, Guid runId, Guid attemptId,
        string key, long sizeBytes, string checksum, DateTimeOffset at)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO quota_reservations ("RunId", "TenantId", "Bytes", "CreatedAt", "ExpiresAt")
            VALUES ({runId}, {tenantId.Value}, {sizeBytes}, {at}, {at.AddHours(1)})
            ON CONFLICT ("RunId", "TenantId") DO NOTHING;
            INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "BytesWritten", "Checksum", "SizeBytes", "LeaseUntil", "CreatedAt", "UpdatedAt")
            VALUES ({Guid.NewGuid()}, {tenantId.Value}, {attemptId}, {runId}, 'Published', {key + ".part"}, {key}, {sizeBytes}, {checksum}, {sizeBytes}, {at.AddHours(1)}, {at}, {at});
            """);
    }

    public static Completion Failed(string code) => new("Failed", code, null);

    public static Completion Cancelled() => new("Cancelled", null, null);

    public static Completion Paused() => new("Paused", "Operator", null);

    public static Completion Success(DateTimeOffset createdAt) => new("Succeeded", null, new BackupArtifactResult(100, SourceHash, ArtifactHash,
        "sha256", createdAt, "{\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":true}",
        [new BackupReplicaResult("local", "default", "tenant/job/run/attempt/backup.bak", 100, ArtifactHash, "sha256", "Verified", "ReadBack", createdAt, createdAt)]));

    public static BackupConfiguration Configuration() => new("mssql", "Database", "localhost", null, true, null,
        true, false, "default", "", true, "Preferred", "Preferred")
        { Destinations = [new BackupDestination("local", null, true) { StorageExecutionLocation = BackupStorageExecutionLocation.Backend }] };

    public static BackupConfiguration Configuration(string provider, BackupStorageExecutionLocation location, Guid? connectionId = null) =>
        Configuration() with { Destinations = [new BackupDestination(provider, connectionId, true) { StorageExecutionLocation = location }] };

    public async Task SnapshotDestinationsAsync(Guid runId, IReadOnlyList<string> providers)
    {
        await using var context = Database.CreatePlatformContext();
        await context.Database.ExecuteSqlInterpolatedAsync($$"""
            UPDATE backup_runs SET "Configuration" = jsonb_set("Configuration", ARRAY['Destinations'], (
                SELECT jsonb_agg(jsonb_build_object('IsPrimary', named.position = 1, 'StorageProvider', named.provider, 'StorageConnectionId', 'null'::jsonb,
                    'Direct', named.provider IN ('sftp', 'google-drive', 's3', 'smb'),
                    'StorageExecutionLocation', CASE WHEN named.provider = 'local' THEN "Configuration" #> ARRAY['Destinations', '0', 'StorageExecutionLocation'] ELSE '1'::jsonb END)
                    ORDER BY named.position)
                FROM unnest({{providers.ToArray()}}::text[]) WITH ORDINALITY AS named(provider, position)))
            WHERE "Id" = {{runId}} AND NOT (
                SELECT bool_and(EXISTS (SELECT 1 FROM jsonb_array_elements("Configuration" -> 'Destinations') existing WHERE existing ->> 'StorageProvider' = wanted))
                FROM unnest({{providers.ToArray()}}::text[]) AS wanted)
            """);
    }

    public static async Task<IReadOnlyList<(Guid Tenant, Guid Agent, long Count)>> LiveSlotsAsync(string connectionString, DateTimeOffset at)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(connectionString);
        return await LiveSlotsAsync(connection, at);
    }

    public static async Task<IReadOnlyList<(Guid Tenant, Guid Agent, long Count)>> LiveSlotsAsync(NpgsqlConnection connection, DateTimeOffset at)
    {
        await using var command = new NpgsqlCommand(
            "SELECT \"TenantId\", \"AgentId\", count(*) FROM backup_run_attempts WHERE \"Status\" IN (2,3) AND \"LeaseExpiresAt\" > @at GROUP BY 1, 2", connection);
        command.Parameters.AddWithValue("at", at);
        var slots = new List<(Guid, Guid, long)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            slots.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2)));
        }
        return slots;
    }

    public static async Task WaitUntilBlockedByAsync(string connectionString, string queryFragment)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM pg_stat_activity
                WHERE wait_event_type = 'Lock' AND query LIKE @fragment
                """, connection);
            command.Parameters.AddWithValue("fragment", $"%{queryFragment}%");
            if ((long)(await command.ExecuteScalarAsync())! > 0) return;
            await Task.Delay(10);
        }
        throw new TimeoutException($"No backend waited on a query containing {queryFragment}.");
    }

    public async Task<int> CountRunsAsync(Guid jobId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.BackupRuns.CountAsync(run => run.JobId == jobId);
    }

    public async Task<int> CountAttemptsAsync(Guid runId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.BackupRunAttempts.CountAsync(attempt => attempt.RunId == runId);
    }

    public async Task<int> CountArtifactsAsync(Guid runId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.BackupArtifacts.CountAsync(artifact => context.BackupRunAttempts.Any(attempt => attempt.Id == artifact.AttemptId && attempt.RunId == runId));
    }
}

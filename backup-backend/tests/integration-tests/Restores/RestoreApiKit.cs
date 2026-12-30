using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BackupPlatform.Api.Restores;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

internal sealed record RestoreTask(Guid OperationId, Guid AttemptId, Guid LeaseToken, JsonElement Snapshot)
{
    public Guid ArtifactId => Snapshot.GetProperty("parts")[0].GetProperty("artifactId").GetGuid();
}

internal sealed class RestoreApiScenario : IAsyncDisposable
{
    public const string Capability = "mssql.restore.database";

    private RestoreApiScenario(BackupApiScenario backup) => Backup = backup;

    public BackupApiScenario Backup { get; }
    public AgentWorld World => Backup.World;
    public EnrolledAgent Agent => Backup.Agent;
    public BrowserSession Admin => Backup.Admin;
    public string Root => Backup.Root;
    public MutableClock Clock => Backup.Clock;
    public Guid TenantId => Backup.Setup.Tenant.Id.Value;

    public static async Task<RestoreApiScenario> CreateAsync(PostgreSqlFixture database, bool restoreCapable = true, IReadOnlyDictionary<string, string?>? configuration = null,
        Action<IServiceCollection>? configureServices = null, bool kestrel = false)
    {
        var scenario = new RestoreApiScenario(await BackupApiScenario.CreateAsync(database, configuration, kestrel: kestrel, configureServices: configureServices));
        if (restoreCapable) await scenario.SyncCapabilityAsync(scenario.Agent);
        return scenario;
    }

    public ValueTask DisposeAsync() => Backup.DisposeAsync();

    private static AgentCapabilityReport[] BackupCapabilities { get; } =
        [AgentWorld.CapabilityReport(BackupTaskProtocol.MultiDestinationCapability), AgentWorld.CapabilityReport(BackupTaskProtocol.CentralUploadCapability), AgentWorld.CapabilityReport("mssql.backup.full")];

    public async Task SyncCapabilityAsync(EnrolledAgent agent, string support = "Supported")
    {
        using var response = await World.SyncCapabilitiesAsync(agent, AgentWorld.CapabilitySnapshot([AgentWorld.CapabilityReport(Capability, support), .. BackupCapabilities]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public async Task SyncCapabilitiesAsync(EnrolledAgent agent, params string[] capabilities)
    {
        using var response = await World.SyncCapabilitiesAsync(agent,
            AgentWorld.CapabilitySnapshot(capabilities.Select(capability => AgentWorld.CapabilityReport(capability)).Concat(BackupCapabilities).ToArray()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public async Task<EnrolledAgent> AddAgentAsync(bool restoreCapable = true)
    {
        var agent = await World.DeclareBackupCapabilityAsync(await World.EnrollAsync(Backup.Setup));
        if (restoreCapable) await SyncCapabilityAsync(agent);
        return agent;
    }


    public async Task<AcceptedBackup> AcceptBackupAsync(bool agentLocal = false, bool backendLocal = false, EnrolledAgent? owner = null, string engine = "mssql", string jobName = "Nightly full backup", string database = "master")
    {
        owner ??= Agent;
        var provider = agentLocal || backendLocal ? "local" : "central";
        var location = agentLocal ? "Agent" : "Backend";
        var connection = agentLocal || backendLocal ? await BackupStoreHarness.EnsureConnectionAsync(World.Database, Backup.Setup.Tenant.Id, "local") : null;
        var body = new
        {
            name = jobName,
            agentId = owner.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Engine = engine, Database = database, Host = "sql-server", IntegratedSecurity = engine == "mssql",
                DatabaseLogin = engine == "mssql" ? null : new("test-user", "test-password"),
                CopyOnly = engine == "mssql", Destinations = [connection is null ? BackupTestDestinations.Central() : BackupTestDestinations.Local(location: location, connectionId: connection.Id)],
                EncryptionPolicy = "Off"
            }
        };
        using var created = await Backup.CreateJobRawAsync(body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var runId = await Backup.StartRunAsync(jobId);
        var claim = await Backup.ClaimAsync(owner);
        Assert.Equal(runId, claim.RunId);
        await Backup.StartAttemptAsync(claim);
        var request = Backup.SuccessRequest(claim, database: database);
        var replica = request.Artifact!.Replicas[0] with { StorageProvider = provider, StorageTarget = agentLocal || backendLocal ? "local" : "central", Key = $"{claim.AttemptId:N}/backup.bak" };
        request = request with { Artifact = request.Artifact with { Replicas = [replica] } };
        if (engine == "postgres")
            request = request with { Artifact = request.Artifact with
            {
                SourceMetadataJson = JsonSerializer.Serialize(new { engine, databaseName = "master", backupType = "Full",
                    backupStartedAt = Clock.GetUtcNow().AddSeconds(-10), backupFinishedAt = Clock.GetUtcNow().AddSeconds(-5),
                    backupVerification = new { state = "Passed", method = "pg_restore-full-read" } }),
                AppliedOptionsJson = """{"copyOnly":false,"checksum":true,"compression":true}"""
            } };
        var acceptedAt = Clock.GetUtcNow();
        if (connection is null) await Backup.PublishCentralUploadAsync(claim, replica.Key, replica.SizeBytes, replica.Checksum);
        using var completed = await Backup.CompleteRawAsync(claim, request);
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        var artifact = RetentionApiSupport.ArtifactOf(await Backup.RunAsync(runId));
        return new AcceptedBackup(jobId, runId, claim.AttemptId, artifact.GetProperty("id").GetGuid(), replica.Key, acceptedAt);
    }

    public Task<JsonElement> ArtifactAsync(Guid artifactId) => RetentionApiSupport.ArtifactAsync(Backup, artifactId);


    public static object Body(Guid agentId, string databaseName = "Restored", string? mode = null, string? confirmOverwrite = null, Guid? replicaId = null,
        object? options = null, object? target = null, Guid? precheckId = null) => new
        {
            agentId,
            replicaId,
            target = target ?? new { host = "sql-target", port = 1433, integratedSecurity = true, encrypt = true, trustServerCertificate = false },
            databaseName,
            mode,
            confirmOverwrite,
            options,
            precheckId
        };

    public object Body(string databaseName = "Restored", string? mode = null, string? confirmOverwrite = null, Guid? replicaId = null, object? options = null, EnrolledAgent? agent = null) =>
        Body((agent ?? Agent).AgentId, databaseName, mode, confirmOverwrite, replicaId, options);

    public async Task<HttpResponseMessage> StartRawAsync(Guid artifactId, object? body, string? key = "key-1", BrowserSession? session = null, string? root = null)
    {
        var browser = session ?? Admin;
        using var csrf = await browser.Client.GetAsync("/api/auth/antiforgery");
        using var request = new HttpRequestMessage(HttpMethod.Post, (root ?? Root) + $"/backup-artifacts/{artifactId}/restore");
        request.Headers.Add("X-CSRF-TOKEN", AgentWorld.ReadJson(csrf).GetProperty("requestToken").GetString());
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        request.Content = JsonContent.Create(body);
        return await browser.Client.SendAsync(request);
    }

    public async Task<JsonElement> StartAsync(Guid artifactId, object? body = null, string? key = null)
    {
        using var response = await StartRawAsync(artifactId, body ?? Body(), key ?? Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var view = AgentWorld.ReadJson(response);
        Assert.Equal($"{Root}/restores/{view.GetProperty("id").GetGuid()}", response.Headers.Location!.OriginalString);
        return view;
    }

    public async Task<HttpResponseMessage> StartPreparationRawAsync(Guid artifactId, string purpose, object body, string? key = "prep-1",
        BrowserSession? session = null, string? root = null)
    {
        var browser = session ?? Admin;
        using var csrf = await browser.Client.GetAsync("/api/auth/antiforgery");
        using var request = new HttpRequestMessage(HttpMethod.Post, (root ?? Root) + $"/backup-artifacts/{artifactId}/restore-{purpose}");
        request.Headers.Add("X-CSRF-TOKEN", AgentWorld.ReadJson(csrf).GetProperty("requestToken").GetString());
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        request.Content = JsonContent.Create(body);
        return await browser.Client.SendAsync(request);
    }

    public async Task<JsonElement> StartPreparationAsync(Guid artifactId, string purpose = "precheck", object? body = null, string? key = null)
    {
        using var response = await StartPreparationRawAsync(artifactId, purpose, body ?? Body(), key ?? Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var view = AgentWorld.ReadJson(response);
        Assert.Equal($"{Root}/restores/{view.GetProperty("id").GetGuid()}", response.Headers.Location!.OriginalString);
        return view;
    }

    public async Task<JsonElement> RestoreAsync(Guid restoreId, BrowserSession? session = null)
    {
        using var response = await (session ?? Admin).GetAsync(Root + $"/restores/{restoreId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response);
    }

    public Task<HttpResponseMessage> GetRawAsync(string path, BrowserSession? session = null) => (session ?? Admin).GetAsync(Root + path);

    public Task<HttpResponseMessage> CancelRawAsync(Guid restoreId, BrowserSession? session = null, string? root = null) =>
        (session ?? Admin).SendAsync(HttpMethod.Post, (root ?? Root) + $"/restores/{restoreId}/cancel");

    public async Task<JsonElement> CancelAsync(Guid restoreId)
    {
        using var response = await CancelRawAsync(restoreId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response);
    }

    public static string StatusOf(JsonElement view) => view.GetProperty("status").GetString()!;


    public async Task<RestoreTask?> PollRestoreAsync(EnrolledAgent? agent = null, string taskType = "database-restore")
    {
        using var response = await World.PollAsync(agent ?? Agent);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tasks = AgentWorld.ReadJson(response).GetProperty("tasks").EnumerateArray().ToList();
        var restore = tasks.Where(task => task.GetProperty("type").GetString() == taskType).ToList();
        if (restore.Count == 0) return null;
        var envelope = Assert.Single(restore);
        var snapshot = envelope.GetProperty("restore");
        Assert.Equal(snapshot.GetProperty("attemptId").GetGuid().ToString(), envelope.GetProperty("id").GetString());
        return new RestoreTask(snapshot.GetProperty("operationId").GetGuid(), snapshot.GetProperty("attemptId").GetGuid(), snapshot.GetProperty("leaseToken").GetGuid(), snapshot);
    }

    public async Task<RestoreTask> MustPollRestoreAsync(EnrolledAgent? agent = null, string taskType = "database-restore") =>
        await PollRestoreAsync(agent, taskType) ?? throw new Xunit.Sdk.XunitException($"The agent was expected to receive {taskType} but the poll carried none.");

    public Task<HttpResponseMessage> AgentCallAsync(Guid attemptId, string action, object body, EnrolledAgent? agent = null)
    {
        var caller = agent ?? Agent;
        return World.SendAgentAsync(HttpMethod.Post, $"/api/agent/restores/{attemptId}/{action}", caller.CredentialId, caller.Secret, body: body);
    }

    public Task<HttpResponseMessage> StartAttemptRawAsync(RestoreTask task, Guid? token = null) => AgentCallAsync(task.AttemptId, "start",
        new BackupTaskStartRequest { LeaseToken = token ?? task.LeaseToken, SoftwareVersion = "1.2.3", ProtocolVersion = "1.0", Platform = "linux" });

    public Task<HttpResponseMessage> RenewRawAsync(RestoreTask task, Guid? token = null) =>
        AgentCallAsync(task.AttemptId, "lease", new BackupTaskLeaseRequest { LeaseToken = token ?? task.LeaseToken });

    public Task<HttpResponseMessage> ProgressRawAsync(RestoreTask task, string stage = "Restoring", double? percent = 10, Guid? token = null) =>
        AgentCallAsync(task.AttemptId, "progress", new BackupTaskProgressRequest { LeaseToken = token ?? task.LeaseToken, Stage = stage, Percent = percent });

    public Task<HttpResponseMessage> CompleteRawAsync(RestoreTask task, object body, EnrolledAgent? agent = null) => AgentCallAsync(task.AttemptId, "complete", body, agent);

    public static object Completion(RestoreTask task, string status = "Succeeded", string targetState = "Online", string? failureCode = null, object? result = null, Guid? token = null) => new
    {
        leaseToken = token ?? task.LeaseToken,
        status,
        failureCode,
        targetState,
        result
    };

    public static object SampleResult() => new
    {
        preCheck = new[] { new { checkId = "target-reachable", status = "Passed", reasonCode = "ok", message = "The target server answered." } },
        warnings = new[] { new { code = "version-newer-build", message = "The backup comes from a newer build." } },
        sourceBackup = new { databaseName = "master", backupType = "Database", position = 1, backupSizeBytes = 1024, hasChecksums = true },
        targetServer = new { serverName = "sql-target", version = "17.0.1000.7" },
        fileMappings = new[] { new { logicalName = "master", fileType = "D", targetPhysicalName = "/var/opt/mssql/data/Restored.mdf", sizeBytes = 1024 } },
        checksumVerified = true,
        backupVerified = true,
        databaseState = "ONLINE"
    };

    public async Task<RestoreTask> RunToCompletionAsync(string status = "Succeeded", string targetState = "Online", string? failureCode = null, object? result = null, EnrolledAgent? agent = null)
    {
        var task = await MustPollRestoreAsync(agent);
        using (var started = await StartAttemptRawAsync(task)) Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        using (var completed = await CompleteRawAsync(task, Completion(task, status, targetState, failureCode, result), agent)) Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        return task;
    }


    public Task<RestoreSweepResult> SweepAsync() => World.Factory.Services.GetRequiredService<StaleRestoreDetector>().SweepAsync(CancellationToken.None);

    public async Task<int> ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(World.Database.OwnerConnectionString);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteNonQueryAsync();
    }

    public Task<BrowserSession> SessionAsync(bool member = true) => Backup.SessionAsync(member);

    public static JsonElement Property(JsonElement element, params string[] path)
    {
        foreach (var name in path) element = element.GetProperty(name);
        return element;
    }
}

extern alias AgentCore;
extern alias AgentTransport;

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentCore::BackupPlatform.Agent.Core.Backup;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentCore::BackupPlatform.Agent.Core.Restore;
using AgentCore::BackupPlatform.Agent.Core.Tasks;
using AgentCore::BackupPlatform.Agent.Core.Updates;
using AgentTransport::BackupPlatform.Agent.Transport;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Local;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static BackupPlatform.IntegrationTests.RetentionApiSupport;

namespace BackupPlatform.IntegrationTests.Backup;

public sealed class RefusedResultTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly AgentSoftwareInfo Software = new("1.2.3", "linux", null, null);

    private enum Fault { None, Refuse, RefuseAll, LoseAnswer, Unavailable, TooLarge, ForeignLease, NewerAgent, OlderAgent }

    [Fact]
    public async Task A_refused_backup_result_ends_the_run_removes_the_copy_and_lets_the_next_backup_start()
    {
        await using var run = await BackupRun.StartAsync(fixture, Fault.Refuse);

        await run.UntilAsync(2);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.NoContent], run.Faults.Statuses);
        var view = await run.Scenario.RunAsync(run.RunId);
        Assert.Equal("Failed", BackupApiScenario.StatusOf(view));
        Assert.Equal("ResultRefused", view.GetProperty("reasonCode").GetString());
        await run.UntilAsync(() => !File.Exists(run.CopyPath));
        var next = await run.Scenario.StartRunAsync(run.JobId);
        Assert.Equal(next, (await run.Scenario.ClaimAsync()).RunId);
    }

    [Fact]
    public async Task A_lost_answer_is_resent_and_the_accepted_backup_keeps_its_copy()
    {
        await using var run = await BackupRun.StartAsync(fixture, Fault.LoseAnswer);

        await run.UntilAsync(2);

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NoContent], run.Faults.Statuses);
        Assert.Equal("Succeeded", BackupApiScenario.StatusOf(await run.Scenario.RunAsync(run.RunId)));
        Assert.True(File.Exists(run.CopyPath));
    }

    [Fact]
    public async Task A_temporary_refusal_is_repeated_with_the_same_result()
    {
        await using var run = await BackupRun.StartAsync(fixture, Fault.Unavailable);

        await run.UntilAsync(2);

        Assert.Equal([HttpStatusCode.ServiceUnavailable, HttpStatusCode.NoContent], run.Faults.Statuses);
        Assert.Equal("Succeeded", BackupApiScenario.StatusOf(await run.Scenario.RunAsync(run.RunId)));
    }

    [Fact]
    public async Task When_the_failure_report_is_refused_too_the_server_has_already_ended_the_run()
    {
        await using var run = await BackupRun.StartAsync(fixture, Fault.RefuseAll, checkpoint: true);

        await run.UntilAsync(2);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], run.Faults.Statuses);
        var view = await run.Scenario.RunAsync(run.RunId);
        Assert.Equal(("Failed", "ResultRefused"), (BackupApiScenario.StatusOf(view), view.GetProperty("reasonCode").GetString()));
    }

    [Theory]
    [InlineData("NewerAgent", "ServerOutdated")]
    [InlineData("OlderAgent", "ResultRefused")]
    public async Task A_result_refused_by_the_protocol_gate_ends_the_run_and_does_not_pause_it(string fault, string reason)
    {
        await using var run = await BackupRun.StartAsync(fixture, Enum.Parse<Fault>(fault), checkpoint: true);

        await run.UntilAsync(2);
        await run.StopAgentAsync();
        run.Scenario.Clock.Advance(TimeSpan.FromSeconds(121));
        await run.Scenario.ExpireStaleAsync();

        var view = await run.Scenario.RunAsync(run.RunId);
        Assert.Equal(("Failed", reason), (BackupApiScenario.StatusOf(view), view.GetProperty("reasonCode").GetString()));
    }

    [Fact]
    public async Task A_result_that_is_too_large_does_not_ask_for_an_update_of_the_backup_program()
    {
        await using var run = await BackupRun.StartAsync(fixture, Fault.TooLarge);

        await run.UntilAsync(2);

        Assert.Equal([HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.NoContent], run.Faults.Statuses);
        var view = await run.Scenario.RunAsync(run.RunId);
        Assert.Equal(("Failed", "ResultNotAccepted"), (BackupApiScenario.StatusOf(view), view.GetProperty("reasonCode").GetString()));
    }

    [Fact]
    public async Task A_refused_result_without_the_lease_of_the_run_ends_nothing()
    {
        await using var run = await BackupRun.StartAsync(fixture, Fault.ForeignLease);

        await run.UntilAsync(2);

        Assert.Equal("Running", BackupApiScenario.StatusOf(await run.Scenario.RunAsync(run.RunId)));
        Assert.True(File.Exists(run.CopyPath));
    }

    [Theory]
    [InlineData("restore")]
    [InlineData("verification")]
    public async Task A_refused_restore_result_ends_the_restore_as_failed(string purpose)
    {
        await using var scenario = await RestoreApiScenario.CreateAsync(fixture);
        await scenario.SyncCapabilitiesAsync(scenario.Agent, "mssql.restore.verification", RestoreApiScenario.Capability);
        var backup = await scenario.AcceptBackupAsync();
        using var created = purpose == "restore"
            ? await scenario.StartRawAsync(backup.ArtifactId, scenario.Body())
            : await scenario.StartPreparationRawAsync(backup.ArtifactId, "verifications", new
            {
                agentId = scenario.Agent.AgentId,
                target = new { host = "sql-target", port = 1433, integratedSecurity = true, encrypt = true, trustServerCertificate = false }
            }, Guid.NewGuid().ToString("N"));
        var restoreId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var agent = new AgentUnderTest(scenario.Backup, scenario.Agent, Fault.Refuse);
        var envelope = await agent.PollAsync(purpose == "restore" ? "database-restore" : "database-restore-verification");
        var worker = new RestoreTaskWorker(new HttpRestoreTaskClient(agent.Http, agent.Endpoint, scenario.Backup.Clock), agent, new NeverRuns(),
            new RestoreTaskRequestFactory(agent, []), Software, scenario.Backup.Clock, NullLogger<RestoreTaskWorker>.Instance);

        await agent.RunAsync(worker.RunAsync, () => worker.TryPublish(envelope), () => agent.Faults.Statuses.Count == 2);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.NoContent], agent.Faults.Statuses);
        var view = await scenario.RestoreAsync(restoreId);
        Assert.Equal(("Failed", "ResultRefused"), (view.GetProperty("status").GetString(), view.GetProperty("failureCode").GetString()));
    }

    [Fact]
    public async Task A_refused_cleanup_result_is_recorded_as_a_failed_cleanup()
    {
        await using var scenario = await RestoreApiScenario.CreateAsync(fixture);
        await scenario.SyncCapabilitiesAsync(scenario.Agent, "mssql.restore.verification", RestoreApiScenario.Capability);
        var backup = await scenario.AcceptBackupAsync();
        using var created = await scenario.StartPreparationRawAsync(backup.ArtifactId, "verifications", new
        {
            agentId = scenario.Agent.AgentId,
            target = new { host = "sql-target", port = 1433, integratedSecurity = true, encrypt = true, trustServerCertificate = false }
        }, Guid.NewGuid().ToString("N"));
        var restoreId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var task = await scenario.MustPollRestoreAsync(taskType: "database-restore-verification");
        using (var started = await scenario.StartAttemptRawAsync(task)) Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        using (var completed = await scenario.CompleteRawAsync(task, RestoreApiScenario.Completion(task, "Failed", "NotModified", "InternalError")))
            Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        var agent = new AgentUnderTest(scenario.Backup, scenario.Agent, Fault.Refuse);
        var envelope = await agent.PollAsync("database-restore-cleanup");
        var worker = new RestoreCleanupWorker(new HttpRestoreTaskClient(agent.Http, agent.Endpoint, scenario.Backup.Clock), agent, [],
            new RestoreTaskRequestFactory(agent, []), scenario.Backup.Clock, NullLogger<RestoreCleanupWorker>.Instance);

        await agent.RunAsync(worker.RunAsync, () => worker.TryPublish(envelope), () => agent.Faults.Statuses.Count == 2);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.NoContent], agent.Faults.Statuses);
        var cleanup = (await scenario.RestoreAsync(restoreId)).GetProperty("cleanup");
        Assert.Equal("ResultRefused", cleanup.GetProperty("lastFailureCode").GetString());
    }

    [Fact]
    public async Task A_refused_deletion_result_marks_the_copy_as_failed_without_a_next_try()
    {
        var settings = WorkerConfiguration();
        settings["Backups:Retention:DeleteLeaseDuration"] = "00:00:30";
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, settings, new MutableClock(new DateTimeOffset(2026, 10, 6, 9, 0, 0, TimeSpan.Zero)));
        var backup = await AgentReplicaDeletionApiTests.AcceptAgentBackupAsync(scenario);
        await AgentReplicaDeletionApiTests.MakeDueAsync(scenario);
        var agent = new AgentUnderTest(scenario, scenario.Agent, Fault.Refuse);
        var envelope = await agent.PollAsync("delete-replica");
        var worker = new DeleteReplicaTaskWorker(new HttpDeleteReplicaTaskClient(agent.Http, agent.Endpoint, scenario.Clock), agent, agent,
            scenario.Clock, NullLogger<DeleteReplicaTaskWorker>.Instance);

        await agent.RunAsync(worker.RunAsync, () => worker.TryPublish(envelope), () => agent.Faults.Statuses.Count == 2);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.NoContent], agent.Faults.Statuses);
        var replica = ReplicaOf(await ArtifactAsync(scenario, backup.ArtifactId));
        Assert.Equal(("DeleteFailed", "result_refused"), (replica.GetProperty("status").GetString(), replica.GetProperty("deleteFailureCode").GetString()));
        Assert.True(IsNull(replica, "deleteNextAttemptAt"));
    }

    [Fact]
    public async Task Deletion_refused_during_update_is_offered_to_the_restarted_agent()
    {
        var settings = WorkerConfiguration();
        settings["Backups:Retention:DeleteLeaseDuration"] = "00:00:05";
        var clock = new MutableClock(new DateTimeOffset(2026, 10, 6, 9, 0, 0, TimeSpan.Zero));
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, settings, clock);
        await AgentReplicaDeletionApiTests.AcceptAgentBackupAsync(scenario);
        await AgentReplicaDeletionApiTests.MakeDueAsync(scenario);
        var agent = new AgentUnderTest(scenario, scenario.Agent, Fault.None);
        using var http = agent.Http;
        var client = new HttpDeleteReplicaTaskClient(http, agent.Endpoint, scenario.Clock);
        var gate = new AgentUpdateGate();
        await gate.BeginUpdateAsync(default);
        var before = new DeleteReplicaTaskWorker(client, agent, agent, scenario.Clock, NullLogger<DeleteReplicaTaskWorker>.Instance, updates: gate);
        var first = await agent.PollAsync("delete-replica");
        Assert.False(before.TryPublish(first));

        scenario.Clock.Advance(TimeSpan.FromSeconds(6));
        await RunRetentionAsync(scenario);
        var second = await agent.PollAsync("delete-replica");
        Assert.Equal(first.DeleteReplica!.OperationId, second.DeleteReplica!.OperationId);
        Assert.NotEqual(first.DeleteReplica.LeaseToken, second.DeleteReplica.LeaseToken);
        var restarted = new DeleteReplicaTaskWorker(client, agent, agent, scenario.Clock, NullLogger<DeleteReplicaTaskWorker>.Instance);
        Assert.True(restarted.TryPublish(second));
    }

    [Fact]
    public async Task A_refused_download_result_ends_the_session_as_failed()
    {
        await using var scenario = await DownloadApiScenario.CreateAsync(fixture, agentLocal: true);
        await DownloadAgentApiTests.MakeOnlineAsync(scenario);
        var sessionId = (await scenario.CreateSessionAsync()).GetProperty("sessionId").GetGuid();
        var backup = scenario.Backup.Backup;
        var agent = new AgentUnderTest(backup, scenario.Backup.Agent, Fault.Refuse);
        var envelope = await agent.PollAsync("backup-download");
        var worker = new DownloadTaskWorker(new HttpDownloadTaskClient(agent.Http, agent.Endpoint, backup.Clock), agent, [], Software,
            backup.Clock, NullLogger<DownloadTaskWorker>.Instance, offerWaitTimeout: TimeSpan.FromSeconds(1));

        await agent.RunAsync(worker.RunAsync, () => worker.TryPublish(envelope), () => agent.Faults.Statuses.Count == 2);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.NoContent], agent.Faults.Statuses);
        var session = await scenario.Store().GetAsync(backup.Setup.Tenant.Id, sessionId, default);
        Assert.Equal("download_result_refused", session!.FailureCode);
    }

    [Fact]
    public async Task A_refused_repair_result_fails_the_repair_without_a_retry()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        await scenario.StartRunAsync(job);
        var claim = await scenario.ClaimAsync();
        var now = scenario.Clock.GetUtcNow();
        var lease = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        await using (var db = fixture.CreatePlatformContext())
        {
            var artifact = new BackupArtifact(Guid.NewGuid(), scenario.Setup.Tenant.Id, claim.AttemptId, 1024,
                new string('a', 64), new string('b', 64), "sha256", now, "{}", "{}");
            db.BackupArtifacts.Add(artifact);
            db.StorageConnections.Add(new StorageConnection(connectionId, artifact.TenantId, "Repair target", "sftp",
                StorageOwnership.TenantManaged, StorageQuotaScopes.Tenant, new Dictionary<string, string>(), false, now));
            var operation = new ReplicaRepairOperation(operationId, artifact.TenantId, artifact.Id, connectionId, "sftp", null, now, totalBytes: 1024);
            operation.Claim(lease, ReplicaRepairOperation.AgentLeaseOwner(scenario.Agent.AgentId), now, TimeSpan.FromMinutes(10));
            db.ReplicaRepairOperations.Add(operation);
            await db.SaveChangesAsync();
        }
        var agent = new AgentUnderTest(scenario, scenario.Agent, Fault.Refuse);
        var envelope = new AgentTaskEnvelope
        {
            Id = operationId.ToString(), Type = "replica-repair", ReplicaRepair = new ReplicaRepairTaskSnapshot
            {
                OperationId = operationId, TenantId = scenario.Agent.TenantId, AgentId = scenario.Agent.AgentId, ArtifactId = Guid.NewGuid(),
                LeaseToken = lease, LeaseExpiresAt = now.AddMinutes(10), SizeBytes = 1024, Checksum = new string('b', 64),
                Target = new ReplicaRepairTargetContract { StorageProvider = "sftp", StorageTarget = connectionId.ToString("D"), StorageConnectionId = connectionId },
                Sources = [new ReplicaRepairSourceContract { ReplicaId = Guid.NewGuid(), StorageProvider = "sftp", StorageTarget = connectionId.ToString("D"), StorageConnectionId = connectionId, StorageKey = "scope/source.bak" }]
            }
        };
        var worker = new ReplicaRepairTaskWorker(new HttpReplicaRepairTaskClient(agent.Http, agent.Endpoint, scenario.Clock), agent, agent,
            scenario.Clock, NullLogger<ReplicaRepairTaskWorker>.Instance);

        await agent.RunAsync(worker.RunAsync, () => worker.TryPublish(envelope), () => agent.Faults.Statuses.Count == 2);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.NoContent], agent.Faults.Statuses);
        await using var stored = fixture.CreatePlatformContext();
        var result = await stored.ReplicaRepairOperations.AsNoTracking().SingleAsync(operation => operation.Id == operationId);
        Assert.Equal((ReplicaRepairStatus.Failed, "ResultRefused"), (result.Status, result.FailureCode));
    }

    private sealed class CompletionFaults(HttpMessageHandler inner, Fault fault) : DelegatingHandler(inner)
    {
        private readonly List<HttpStatusCode> _statuses = [];

        public IReadOnlyList<HttpStatusCode> Statuses { get { lock (_statuses) return _statuses.ToArray(); } }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/complete", StringComparison.Ordinal))
                return await base.SendAsync(request, cancellationToken);
            var first = Statuses.Count == 0;
            if (fault is Fault.NewerAgent or Fault.OlderAgent)
            {
                request.Headers.Remove("X-Backup-Agent-Protocol");
                request.Headers.Add("X-Backup-Agent-Protocol", fault == Fault.NewerAgent ? "99.0" : "0.1");
            }
            if (first && fault == Fault.TooLarge) return Record(new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge));
            if (first && fault == Fault.Unavailable) return Record(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            if (first && fault == Fault.Refuse || fault is Fault.RefuseAll or Fault.ForeignLease)
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                foreach (var name in new[] { "status", "outcome" })
                    if (body.ContainsKey(name)) body[name] = "FromAnotherVersion";
                if (body.ContainsKey("operationId")) body["operationId"] = Guid.Empty;
                if (fault == Fault.ForeignLease) body["leaseToken"] = Guid.NewGuid();
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            }
            var response = Record(await base.SendAsync(request, cancellationToken));
            return first && fault == Fault.LoseAnswer ? throw new HttpRequestException("The answer was lost.") : response;
        }

        private HttpResponseMessage Record(HttpResponseMessage response)
        {
            lock (_statuses) _statuses.Add(response.StatusCode);
            return response;
        }
    }

    private sealed class AgentUnderTest : IAgentCredentialStore, IBackupTaskCredentialResolver, IDeleteReplicaProviderResolver,
        ITaskStorageProviderFactory
    {
        private readonly BackupApiScenario _scenario;
        private readonly EnrolledAgent _agent;

        public AgentUnderTest(BackupApiScenario scenario, EnrolledAgent agent, Fault fault, IStorageProvider? local = null)
        {
            (_scenario, _agent, Local) = (scenario, agent, local);
            Faults = new CompletionFaults(scenario.World.Factory.Server.CreateHandler(), fault);
            Endpoint = new AgentBackendEndpoint(new Uri("https://localhost/"));
            Http = new HttpClient(Faults);
        }

        public CompletionFaults Faults { get; }
        public AgentBackendEndpoint Endpoint { get; }
        public HttpClient Http { get; }
        private IStorageProvider? Local { get; }

        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(
            new AgentLocalIdentity(_agent.AgentId, Endpoint.BaseUri, _agent.InstallationId, new AgentStoredCredential(_agent.CredentialId, _agent.Secret, 1)));
        public Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<DatabaseCredential> ResolveAsync(string reference, CancellationToken cancellationToken) => throw new NotSupportedException();
        public DeleteReplicaProviderResolution Resolve(string provider, string target) =>
            Local is null ? new(null, DeleteReplicaFailureCodes.StorageTargetUnknown) : new(Local, null);
        public IStorageProvider CreateBackup(BackupTaskSnapshot task, BackupDestinationContract destination) => throw new NotSupportedException();
        public IStorageProvider CreateScoped(DirectStorageScope scope) => throw new NotSupportedException();
        public IStorageProvider CreateRestore(BackupPlatform.Contracts.Restores.RestoreTaskSnapshot task, BackupPlatform.Contracts.Restores.RestoreTaskPart part) =>
            throw new NotSupportedException();

        public async Task<AgentTaskEnvelope> PollAsync(string type)
        {
            using var response = await _scenario.World.PollAsync(_agent);
            return Assert.Single(AgentWorld.ReadJson(response).GetProperty("tasks").EnumerateArray(), task => task.GetProperty("type").GetString() == type)
                .Deserialize<AgentTaskEnvelope>(JsonSerializerOptions.Web)!;
        }

        public async Task RunAsync(Func<CancellationToken, Task> run, Func<bool> publish, Func<bool> done)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var running = run(stop.Token);
            Assert.True(publish());
            while (!done())
            {
                await Task.Delay(20, stop.Token);
            }
            await stop.CancelAsync();
            await running;
        }
    }

    private sealed class NeverRuns : IDatabaseRestorePipeline
    {
        public Task<DatabaseRestorePipelineResult> RunRestoreAsync(DatabaseRestorePipelineRequest request,
            IProgress<RestoreProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DatabaseRestorePipelineResult> RunDiscoveryAsync(RestoreDiscoveryRequest request,
            IProgress<RestoreProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class WritesCopy(LocalStorageProvider storage, TimeProvider time) : IDatabaseBackupPipeline
    {
        public string? Key { get; private set; }

        public async Task<DatabaseBackupPipelineResult> RunFullBackupAsync(DatabaseBackupPipelineRequest request,
            IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
        {
            var bytes = "backup bytes"u8.ToArray();
            var checksum = new ContentChecksum(ChecksumAlgorithm.Sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
            var key = request.StoragePrefix.Combine(ManagedBackupLayout.StagedFileName(request.DatabaseName, time.GetUtcNow(), Guid.NewGuid()));
            await storage.PutAsync(key, new MemoryStream(bytes), new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, bytes.Length), null, cancellationToken);
            Key = key.Value;
            var now = time.GetUtcNow();
            return new DatabaseBackupPipelineResult
            {
                Status = DatabaseBackupStatus.Succeeded, FinalStage = BackupExecutionStage.Completed,
                StartedAt = now.AddSeconds(-1), FinishedAt = now, BackupStartedAt = now.AddSeconds(-1), BackupFinishedAt = now,
                Source = new DatabaseBackupSource(new DatabaseInstanceInfo(DatabaseEngineId.MsSql, "SQL-SERVER", null, "16.0", "Developer Edition", "Linux"),
                    request.DatabaseName, new Dictionary<string, string> { ["recovery-model"] = "simple", ["compatibility-level"] = "160" }),
                SourceFile = new BackupSourceFile("source.bak", bytes.Length, checksum),
                Artifact = new BackupArtifactInfo("source.bak.gz", bytes.Length, checksum, false, [new ArtifactTransform(ArtifactTransformKind.Compression, "gzip")]),
                Destinations = [.. request.EffectiveDestinations.Select(destination => new BackupDestinationResult(destination, BackupDestinationState.Verified,
                    new BackupReplicaInfo(new StorageLocation(destination.Storage, key), bytes.Length, checksum,
                        StorageVerificationStatus.Verified, StorageVerificationMethod.ReadBack, now),
                    null, true, key, false, now.AddSeconds(-1), now))],
                Options = new BackupOptionsOutcome(request.Options, new AppliedFullBackupOptions(true, true, false)),
                Verification = new BackupVerification(BackupVerificationStatus.Passed, "RESTORE VERIFYONLY", now.AddSeconds(-1), now)
            };
        }
    }

    private sealed class BackupRun : IAsyncDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("refused-result-").FullName;
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(60));
        private Task _running = Task.CompletedTask;
        private WritesCopy _pipeline = null!;

        public BackupApiScenario Scenario { get; private set; } = null!;
        public CompletionFaults Faults { get; private set; } = null!;
        public Guid JobId { get; private set; }
        public Guid RunId { get; private set; }
        public string CopyPath => Path.Combine(_root, _pipeline.Key!);

        public static async Task<BackupRun> StartAsync(PostgreSqlFixture fixture, Fault fault, int maxAttempts = 3, bool checkpoint = false)
        {
            var run = new BackupRun();
            var scenario = run.Scenario = await BackupApiScenario.CreateAsync(fixture);
            run.JobId = await scenario.CreateJobAsync(new { maxAttempts });
            run.RunId = await scenario.StartRunAsync(run.JobId);
            var storage = new LocalStorageProvider(new LocalStorageOptions(run._root));
            var agent = new AgentUnderTest(scenario, scenario.Agent, fault, storage);
            run.Faults = agent.Faults;
            var envelope = await agent.PollAsync("database-backup");
            if (checkpoint)
            {
                await using var db = fixture.CreatePlatformContext();
                db.Add(new TransferCheckpoint(scenario.Setup.Tenant.Id, envelope.Backup!.AttemptId, "local", Guid.NewGuid(), 1, null, scenario.Clock.GetUtcNow()));
                await db.SaveChangesAsync();
            }
            run._pipeline = new WritesCopy(storage, scenario.Clock);
            var worker = new BackupTaskWorker(new HttpBackupTaskClient(agent.Http, agent.Endpoint, scenario.Clock), agent, run._pipeline,
                new BackupTaskRequestFactory(agent, [StagingArea.SameHost(run._root)]), Software, scenario.Clock,
                NullLogger<BackupTaskWorker>.Instance, localCopies: agent);
            run._running = worker.RunAsync(run._stop.Token);
            Assert.True(worker.TryPublish(envelope));
            return run;
        }

        public Task UntilAsync(int answers) => UntilAsync(() => Faults.Statuses.Count >= answers);

        public async Task UntilAsync(Func<bool> done)
        {
            while (!done())
            {
                await Task.Delay(20, _stop.Token);
            }
        }

        public async Task StopAgentAsync()
        {
            await _stop.CancelAsync();
            await _running;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAgentAsync();
            await Scenario.DisposeAsync();
            _stop.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }
}

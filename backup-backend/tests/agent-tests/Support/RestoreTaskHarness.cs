using System.Collections.Concurrent;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Core.Restore;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Core.Updates;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.AgentTests.Support;

internal sealed class RestoreTaskHarness : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Task? _running;
    private Task? _cleanupRunning;

    public DeterministicTimeProvider Time { get; } = new();
    public FakeCredentialStore Store { get; } = new(TestIdentity.Create());
    public RestoreClient Client { get; }
    public RestorePipelineFake Pipeline { get; } = new();
    public TaskCredentials Credentials { get; } = new();
    public RestoreTaskWorker Worker { get; }
    public VerificationProviderFake CleanupProvider { get; } = new();
    public RestoreCleanupWorker CleanupWorker { get; }

    public RestoreTaskHarness(bool staging = true, AgentUpdateGate? updates = null, ITaskStorageProviderFactory? storageFactory = null)
    {
        Client = new RestoreClient(Time);
        var requests = new RestoreTaskRequestFactory(Credentials, staging ? [StagingArea.SameHost(Path.GetTempPath())] : [],
            storageFactory ?? new SingleStorageTaskProviderFactory(new MemoryReadableStorage(new StorageObjectKey("stub"), [])));
        Worker = new RestoreTaskWorker(Client, Store, Pipeline, requests,
            new AgentSoftwareInfo("1.2.3", "linux", null, null), Time, NullLogger<RestoreTaskWorker>.Instance, updates);
        CleanupWorker = new RestoreCleanupWorker(Client, Store, [CleanupProvider], requests, Time, NullLogger<RestoreCleanupWorker>.Instance, updates);
        Pipeline.Execute = (request, _, _) => Task.FromResult(Success(request));
    }

    public AgentTaskEnvelope Envelope(bool integrated = true, string mode = "NewDatabase")
    {
        var tenant = Guid.NewGuid();
        var key = $"{tenant:N}/{Guid.NewGuid():N}/{Guid.NewGuid():N}/{Guid.NewGuid():N}/{ManagedBackupLayout.StagedFileName("Sales", Time.GetUtcNow(), Guid.NewGuid())}";
        var task = new RestoreTaskSnapshot
        {
            OperationId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), AttemptNumber = 1, TenantId = tenant,
            LeaseToken = Guid.NewGuid(), LeaseExpiresAt = Time.GetUtcNow().AddSeconds(120),
            Parts =
            [
                new RestoreTaskPart
                {
                    Ordinal = 1, ArtifactId = Guid.NewGuid(), ReplicaId = Guid.NewGuid(), BackupType = "Full",
                    Source = new RestoreTaskSource
                    {
                        StorageProvider = "local", StorageTarget = "local", StorageKey = key, StorageExecutionLocation = "Agent",
                        SizeBytes = 4096, Checksum = new string('a', 64), Access = "AgentLocal"
                    }
                }
            ],
            Target = new RestoreTaskTarget
            {
                Host = "sql.example.test", Port = 1433, IntegratedSecurity = integrated,
                DatabaseCredentialReference = integrated ? null : "sales-db"
            },
            DatabaseName = "SalesRestored", Mode = mode
        };
        return new AgentTaskEnvelope { Id = task.AttemptId.ToString(), Type = RestoreTaskTypes.DatabaseRestore, Restore = task };
    }

    public AgentTaskEnvelope With(AgentTaskEnvelope envelope, Func<RestoreTaskSnapshot, RestoreTaskSnapshot> change) =>
        envelope with { Restore = change(envelope.Restore!) };

    public void Start() => _running = Worker.RunAsync(_stop.Token);

    public AgentTaskEnvelope CleanupEnvelope(string? databaseName = null, string kind = "VerificationDatabase", string engine = "mssql", bool integrated = true)
    {
        var task = new RestoreCleanupSnapshot
        {
            Engine = engine, OperationId = Guid.NewGuid(), TenantId = Guid.NewGuid(), LeaseToken = Guid.NewGuid(), LeaseExpiresAt = Time.GetUtcNow().AddMinutes(15), Kind = kind,
            DatabaseName = databaseName ?? (kind == "RollbackCopy" ? "bp_old_" + Guid.NewGuid().ToString("N") : "bp_verify_" + Guid.NewGuid().ToString("N")),
            Target = new RestoreTaskTarget { Host = "sql.example.test", Port = 1433, IntegratedSecurity = integrated, DatabaseCredentialReference = integrated ? null : "sales-db" }
        };
        return new AgentTaskEnvelope { Id = task.LeaseToken.ToString(), Type = RestoreTaskTypes.DatabaseRestoreCleanup, RestoreCleanup = task };
    }

    public void StartCleanup() => _cleanupRunning = CleanupWorker.RunAsync(_stop.Token);

    public DatabaseRestorePipelineResult Success(DatabaseRestorePipelineRequest? request = null)
    {
        var now = Time.GetUtcNow();
        var instance = new DatabaseInstanceInfo(DatabaseEngineId.MsSql, "SQL-TARGET", null, "16.0.4135.4", "Developer Edition", "Linux");
        var header = new RestoreBackupHeader("Sales", RestoreBackupKind.Database, new Version(16, 0, 4135), "SQL-SOURCE", 160, "SQL_Latin1_General_CP1_CI_AS",
            now.DateTime.AddHours(-1), now.DateTime.AddHours(-1).AddMinutes(1), 1, 3000, true, true, true, false, Guid.NewGuid());
        var inspection = new RestoreBackupInspection(header, [new RestoreBackupFile("Sales", "/var/opt/mssql/data/Sales.mdf", RestoreFileKind.Data, "PRIMARY", 1024)],
            true, now.AddSeconds(-5), now.AddSeconds(-4));
        var mapping = new RestoreFileMapping("Sales", RestoreFileKind.Data, "/var/opt/mssql/data/Sales.mdf", new DatabaseServerPath("/var/opt/mssql/data/SalesRestored.mdf"), 1024, "PRIMARY");
        var plan = new RestorePlan([mapping], new RestoreTargetInfo(instance, new DatabaseServerPath("/var/opt/mssql/data"), new DatabaseServerPath("/var/opt/mssql/data"), false, null));
        return new DatabaseRestorePipelineResult
        {
            Status = DatabaseRestoreStatus.Succeeded, FinalStage = RestoreExecutionStage.Completed, TargetState = DatabaseRestoreTargetState.Online,
            DatabaseState = "ONLINE", StartedAt = now.AddSeconds(-10), FinishedAt = now, RestoreStartedAt = now.AddSeconds(-3), RestoreFinishedAt = now.AddSeconds(-1),
            PreCheck = [new BackupPreCheckItem("server.reachable", BackupPreCheckStatus.Passed, "ok", "The server is reachable.")],
            Inspection = inspection, Plan = plan, FileMappings = plan.Mappings,
            Warnings = [new BackupWarning("w1", "A warning.")], ChecksumVerified = request?.VerifyChecksum ?? true, BackupVerified = request?.VerifyBackup ?? true
        };
    }

    public DatabaseRestorePipelineResult Failed(string code, DatabaseRestoreTargetState state = DatabaseRestoreTargetState.NotModified,
        DatabaseRestoreStatus status = DatabaseRestoreStatus.Failed, string reason = "internal-reason", string message = "A safe sentence.")
    {
        var now = Time.GetUtcNow();
        return new DatabaseRestorePipelineResult
        {
            Status = status,
            FinalStage = status == DatabaseRestoreStatus.Cancelled ? RestoreExecutionStage.Cancelled : RestoreExecutionStage.Failed,
            Failure = new RestorePipelineFailure(code, RestoreExecutionStage.Restoring, reason, message),
            TargetState = state, StartedAt = now, FinishedAt = now
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_running is not null)
        {
            await _running.WaitAsync(TimeSpan.FromSeconds(10));
        }
        if (_cleanupRunning is not null)
        {
            await _cleanupRunning.WaitAsync(TimeSpan.FromSeconds(10));
        }
        _stop.Dispose();
    }
}

internal sealed class SingleStorageTaskProviderFactory(IStorageProvider provider) : ITaskStorageProviderFactory
{
    public IStorageProvider CreateBackup(BackupTaskSnapshot task, BackupDestinationContract destination) => provider;
    public IStorageProvider CreateRestore(RestoreTaskSnapshot task, RestoreTaskPart part) => provider;
    public IStorageProvider CreateScoped(DirectStorageScope scope) => throw new NotSupportedException();
}

internal sealed class RestorePipelineFake : IDatabaseRestorePipeline
{
    public ConcurrentQueue<DatabaseRestorePipelineRequest> Calls { get; } = new();
    public Func<DatabaseRestorePipelineRequest, IProgress<RestoreProgress>?, CancellationToken, Task<DatabaseRestorePipelineResult>> Execute { get; set; } = null!;

    public Task<DatabaseRestorePipelineResult> RunRestoreAsync(DatabaseRestorePipelineRequest request, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken)
    {
        Calls.Enqueue(request);
        return Execute(request, progress, cancellationToken);
    }
    public Task<DatabaseRestorePipelineResult> RunDiscoveryAsync(RestoreDiscoveryRequest request, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken) =>
        Task.FromResult(new DatabaseRestorePipelineResult
        {
            Status = DatabaseRestoreStatus.Succeeded,
            FinalStage = RestoreExecutionStage.Completed,
            TargetState = DatabaseRestoreTargetState.NotModified,
            StartedAt = DateTimeOffset.UtcNow,
            FinishedAt = DateTimeOffset.UtcNow
        });
}

internal sealed class RestoreClient(TimeProvider time) : IRestoreTaskClient
{
    public ConcurrentQueue<BackupTaskStartRequest> Starts { get; } = new();
    public ConcurrentQueue<BackupTaskProgressRequest> Progress { get; } = new();
    public ConcurrentQueue<RestoreTaskCompletionRequest> Completions { get; } = new();
    public ConcurrentQueue<Guid> CompletionCredentials { get; } = new();
    public Func<AgentBackendResult<BackupTaskLeaseResponse>>? OnStart { get; set; }
    public Func<AgentBackendResult<BackupTaskLeaseResponse>>? OnRenew { get; set; }
    public Func<AgentBackendResult<bool>>? OnProgress { get; set; }
    public Func<int, AgentBackendResult<bool>>? OnComplete { get; set; }
    public ConcurrentQueue<(Guid OperationId, RestoreCleanupCompletionRequest Request)> CleanupCompletions { get; } = new();
    public Func<int, AgentBackendResult<bool>>? OnCleanupComplete { get; set; }

    private AgentBackendResult<BackupTaskLeaseResponse> Lease() => AgentBackendResult<BackupTaskLeaseResponse>.Success(
        new BackupTaskLeaseResponse { LeaseExpiresAt = time.GetUtcNow().AddSeconds(120) });

    public Task<AgentBackendResult<BackupTaskLeaseResponse>> StartAsync(AgentLocalIdentity identity, Guid attemptId, BackupTaskStartRequest request, CancellationToken cancellationToken)
    {
        Starts.Enqueue(request);
        return Task.FromResult(OnStart?.Invoke() ?? Lease());
    }

    public Task<AgentBackendResult<BackupTaskLeaseResponse>> RenewAsync(AgentLocalIdentity identity, Guid attemptId, BackupTaskLeaseRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(OnRenew?.Invoke() ?? Lease());

    public Task<AgentBackendResult<bool>> ReportProgressAsync(AgentLocalIdentity identity, Guid attemptId, BackupTaskProgressRequest request, CancellationToken cancellationToken)
    {
        Progress.Enqueue(request);
        return Task.FromResult(OnProgress?.Invoke() ?? AgentBackendResult<bool>.Success(true));
    }

    public Task<AgentBackendResult<bool>> CompleteAsync(AgentLocalIdentity identity, Guid attemptId, RestoreTaskCompletionRequest request, CancellationToken cancellationToken)
    {
        Completions.Enqueue(request);
        CompletionCredentials.Enqueue(identity.Current.CredentialId);
        return Task.FromResult(OnComplete?.Invoke(Completions.Count) ?? AgentBackendResult<bool>.Success(true));
    }

    public Task<AgentBackendResult<bool>> CompleteCleanupAsync(AgentLocalIdentity identity, Guid operationId, RestoreCleanupCompletionRequest request, CancellationToken cancellationToken)
    {
        CleanupCompletions.Enqueue((operationId, request));
        return Task.FromResult(OnCleanupComplete?.Invoke(CleanupCompletions.Count) ?? AgentBackendResult<bool>.Success(true));
    }
}

internal sealed class VerificationProviderFake : IDatabaseRestoreProvider, IRestoreVerificationProvider
{
    public DatabaseEngineId Engine => DatabaseEngineId.MsSql;
    public ConcurrentQueue<DatabaseDropRequest> Drops { get; } = new();
    public Func<DatabaseDropRequest, CancellationToken, Task<DatabaseDropResult>> Drop { get; set; } = (_, _) => Task.FromResult(new DatabaseDropResult(DatabaseDropOutcome.Dropped));

    public Task<DatabaseDropResult> DropDatabaseAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, DatabaseDropRequest request, CancellationToken cancellationToken)
    {
        Drops.Enqueue(request);
        return Drop(request, cancellationToken);
    }

    public Task<RestoreVerificationReport> VerifyDatabaseAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, RestoreVerificationRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<BackupPreCheckReport> PreCheckRestoreAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, RestorePreCheckRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<RestoreInspectionResult> InspectBackupAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, RestoreInspectionRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<RestorePlanResult> PlanRestoreAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, RestorePlanRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<DatabaseRestoreResult> ExecuteRestoreAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, DatabaseRestoreRequest request, IProgress<RestoreProgress>? progress,
        CancellationToken cancellationToken) => throw new NotSupportedException();
}

using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Core.Storage;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Core.Updates;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Files;
using BackupPlatform.Contracts.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.AgentTests;

public sealed class AgentTaskUpdateTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Browse_keeps_four_waiting_slots_and_shutdown_releases_their_update_registrations()
    {
        var gate = new AgentUpdateGate();
        var (worker, run, offer, _, _) = Create("browse", gate, new RunningTask());
        for (var slot = 0; slot < 4; slot++) Assert.True(worker.TryPublish(offer()));
        Assert.False(worker.TryPublish(offer()));
        var update = gate.BeginUpdateAsync(default);
        Assert.False(update.IsCompleted);

        await run(new CancellationToken(canceled: true));
        await update.WaitAsync(Timeout);
    }

    [Theory]
    [InlineData("backup")]
    [InlineData("restore")]
    [InlineData("download")]
    [InlineData("delete")]
    [InlineData("repair")]
    [InlineData("capacity")]
    [InlineData("browse")]
    [InlineData("cleanup")]
    public async Task Pending_update_drains_running_work_and_refuses_duplicate_and_new_deliveries(string kind)
    {
        var gate = new AgentUpdateGate();
        var hold = new RunningTask();
        var (worker, run, offer, harness, expire) = Create(kind, gate, hold);
        await using var cleanup = harness;
        using var stopping = new CancellationTokenSource();
        var running = run(stopping.Token);
        try
        {
            var first = offer();
            Assert.True(worker.TryPublish(first));
            await hold.Entered.Task.WaitAsync(Timeout);
            Assert.False(worker.TryPublish(first));
            var update = gate.BeginUpdateAsync(stopping.Token);
            Assert.False(update.IsCompleted);
            var refused = offer();
            Assert.False(worker.TryPublish(refused));
            Assert.False(worker.TryPublish(offer()));
            if (expire is null) hold.Release.TrySetResult();
            else expire();
            await update.WaitAsync(Timeout);
            Assert.False(worker.TryPublish(refused));
            gate.CancelUpdate();
            Assert.True(worker.TryPublish(expire is null ? refused : offer()));
        }
        finally
        {
            await stopping.CancelAsync();
            await running.WaitAsync(Timeout);
        }
    }

    private static (IAgentTaskSink Worker, Func<CancellationToken, Task> Run, Func<AgentTaskEnvelope> Offer,
        IAsyncDisposable? Harness, Action? Expire) Create(string kind, AgentUpdateGate gate, RunningTask hold)
    {
        switch (kind)
        {
            case "backup":
                var backup = new BackupTaskHarness(gate);
                backup.Store.OnLoad = token => hold.WaitAsync<AgentLocalIdentity?>(null, token);
                return (backup.Worker, backup.Worker.RunAsync, () => backup.Envelope(), backup, null);
            case "restore":
                var restore = new RestoreTaskHarness(updates: gate);
                restore.Store.OnLoad = token => hold.WaitAsync<AgentLocalIdentity?>(null, token);
                return (restore.Worker, restore.Worker.RunAsync, () => restore.Envelope(), restore, null);
            case "download":
                var download = new DownloadTaskHarness(updates: gate);
                download.Identities.OnLoad = token => hold.WaitAsync<AgentLocalIdentity?>(null, token);
                return (download.Worker, download.Worker.RunAsync, () => download.Envelope([1]), download, null);
            case "delete":
                var delete = new DeleteReplicaHarness(updates: gate);
                delete.Store.OnLoad = token => hold.WaitAsync<AgentLocalIdentity?>(null, token);
                return (delete.Worker, delete.Worker.RunAsync, () => delete.Envelope(), delete, null);
            case "repair":
                var repair = new ReplicaRepairHarness(updates: gate);
                repair.Store.OnLoad = token => hold.WaitAsync<AgentLocalIdentity?>(null, token);
                return (repair.Worker, repair.Worker.RunAsync, () => repair.Envelope(), repair, null);
            case "cleanup":
                var restoreCleanup = new RestoreTaskHarness(updates: gate);
                restoreCleanup.CleanupProvider.Drop = (_, token) => hold.WaitAsync(new DatabaseDropResult(DatabaseDropOutcome.Dropped), token);
                return (restoreCleanup.CleanupWorker, restoreCleanup.CleanupWorker.RunAsync, () => restoreCleanup.CleanupEnvelope(),
                    restoreCleanup, () => restoreCleanup.Time.Advance(TimeSpan.FromMinutes(15)));
            case "capacity":
                var capacityClock = new FakeTimeProvider();
                var capacity = new CapacityProbeTaskWorker(new CapacityClient(hold), new FakeCredentialStore(TestIdentity.Create()),
                    new CapacityProbeTaskHandler(), capacityClock, NullLogger<CapacityProbeTaskWorker>.Instance, gate);
                return (capacity, capacity.RunAsync, () => CapacityOffer(capacityClock), null, () => capacityClock.Advance(TimeSpan.FromSeconds(10)));
            case "browse":
                var browseClock = new FakeTimeProvider();
                var browse = new FileBrowseTaskWorker(new BrowseClient(), new FakeCredentialStore(TestIdentity.Create()),
                    new BrowseHandler(hold), browseClock, NullLogger<FileBrowseTaskWorker>.Instance, gate);
                return (browse, browse.RunAsync, BrowseOffer, null, () => browseClock.Advance(TimeSpan.FromSeconds(60)));
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private static AgentTaskEnvelope CapacityOffer(TimeProvider time)
    {
        var id = Guid.NewGuid();
        return new AgentTaskEnvelope { Id = id.ToString(), Type = CapacityProbeProtocol.TaskType, CapacityProbe = new CapacityProbeTaskRequest
        {
            TaskId = id, AgentId = TestIdentity.AgentId, ConnectionId = Guid.NewGuid(), LeaseToken = Guid.NewGuid(),
            LeaseExpiresAt = time.GetUtcNow().AddSeconds(10)
        } };
    }

    private static AgentTaskEnvelope BrowseOffer()
    {
        var id = Guid.NewGuid();
        return new AgentTaskEnvelope { Id = id.ToString(), Type = FileBrowseProtocol.TaskType, FileBrowse = new FileBrowseTaskRequest
        {
            TaskId = id, AgentId = TestIdentity.AgentId, TenantId = Guid.NewGuid(), Kind = FileBrowseKinds.Roots
        } };
    }

    private sealed class RunningTask
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<T> WaitAsync<T>(T result, CancellationToken token)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(token);
            return result;
        }
    }

    private sealed class CapacityClient(RunningTask hold) : ICapacityProbeTaskClient
    {
        public Task<AgentBackendResult<bool>> AuthorizeAsync(AgentLocalIdentity identity, Guid taskId,
            CapacityProbeCompletionRequest request, CancellationToken cancellationToken) => hold.WaitAsync(AgentBackendResult<bool>.Success(true), cancellationToken);

        public Task<AgentBackendResult<bool>> CompleteAsync(AgentLocalIdentity identity, Guid taskId,
            CapacityProbeCompletionRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("An expired probe must not report a result.");
    }

    private sealed class BrowseHandler(RunningTask hold) : IFileBrowseHandler
    {
        public Task<FileBrowseCompletion> HandleAsync(FileBrowseTaskRequest request, CancellationToken cancellationToken) =>
            hold.WaitAsync(new FileBrowseCompletion(), cancellationToken);
    }

    private sealed class BrowseClient : IFileBrowseTaskClient
    {
        public Task<AgentBackendResult<bool>> CompleteAsync(AgentLocalIdentity identity, Guid taskId,
            FileBrowseCompletion completion, CancellationToken cancellationToken) => throw new InvalidOperationException("An expired browse must not report a result.");
    }
}

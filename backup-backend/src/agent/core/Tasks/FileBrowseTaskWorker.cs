using System.Threading.Channels;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Files;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed class FileBrowseTaskWorker(IFileBrowseTaskClient client, IAgentCredentialStore identities,
    IFileBrowseHandler handler, TimeProvider time, ILogger<FileBrowseTaskWorker> logger) : IAgentTaskSink
{
    private readonly Channel<FileBrowseTaskRequest> _queue = Channel.CreateBounded<FileBrowseTaskRequest>(new BoundedChannelOptions(4)
    {
        FullMode = BoundedChannelFullMode.Wait, SingleReader = true, AllowSynchronousContinuations = false
    });
    private readonly object _gate = new();
    private readonly Dictionary<Guid, DateTimeOffset> _seen = [];
    private int _started;

    public bool TryPublish(AgentTaskEnvelope envelope)
    {
        if (envelope is not { Type: FileBrowseProtocol.TaskType, FileBrowse: { } task }
            || !Guid.TryParse(envelope.Id, out var id) || id != task.TaskId || id == Guid.Empty
            || task.AgentId == Guid.Empty || task.TenantId == Guid.Empty) return false;
        if (task.Kind == FileBrowseKinds.Entries && !FileBrowsePaths.IsValid(task.Reference, task.RelativePath)) return false;
        if (task.Kind == FileBrowseKinds.Roots && !string.IsNullOrEmpty(task.Reference)) return false;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            foreach (var pair in _seen)
                if (pair.Value <= now) _seen.Remove(pair.Key);
            if (_seen.ContainsKey(task.TaskId) || !_queue.Writer.TryWrite(task)) return false;
            _seen.Add(task.TaskId, now + TimeSpan.FromMinutes(5));
            return true;
        }
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("The file browse worker can only run once.");
        try
        {
            await foreach (var task in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try { await ExecuteAsync(task, stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception exception)
                {
                    logger.LogWarning("File browse task {TaskId} stopped ({ExceptionType}).", task.TaskId, exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task ExecuteAsync(FileBrowseTaskRequest task, CancellationToken stoppingToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var cancellationToken = deadline.Token;
        FileBrowseCompletion completion;
        try { completion = await handler.HandleAsync(task, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { completion = new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.Unavailable }; }
        await SendAsync(task, completion, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendAsync(FileBrowseTaskRequest task, FileBrowseCompletion completion, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (identity is null || identity.AgentId != task.AgentId) return;
            AgentBackendResult<bool> response;
            try
            {
                response = await client.CompleteAsync(identity, task.TaskId, completion, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                response = AgentBackendResult<bool>.Fail(new AgentBackendFailure(AgentBackendFailureKind.Transient, "The browse backend could not be reached."));
            }
            if (response.IsSuccess) return;
            if (response.Failure.Kind is not (AgentBackendFailureKind.Transient or AgentBackendFailureKind.RateLimited)) return;
            var delay = response.Failure.RetryAfter is { } retry && retry > TimeSpan.FromSeconds(2) ? retry : TimeSpan.FromSeconds(2);
            await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
        }
    }
}

using BackupPlatform.Agent.Core.Updates;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Files;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed class FileBrowseTaskWorker(IFileBrowseTaskClient client, IAgentCredentialStore identities,
    IFileBrowseHandler handler, TimeProvider time, ILogger<FileBrowseTaskWorker> logger, AgentUpdateGate? updates = null) : IAgentTaskSink
{
    private readonly LeasedTaskQueue<FileBrowseTaskRequest> _queue = new(time, updates, capacity: 4);

    public bool TryPublish(AgentTaskEnvelope envelope)
    {
        if (envelope is not { Type: FileBrowseProtocol.TaskType, FileBrowse: { } task }
            || !Guid.TryParse(envelope.Id, out var id) || id != task.TaskId || id == Guid.Empty
            || task.AgentId == Guid.Empty || task.TenantId == Guid.Empty) return false;
        if (task.Kind == FileBrowseKinds.Entries && !FileBrowsePaths.IsValid(task.Reference, task.RelativePath)) return false;
        if (task.Kind == FileBrowseKinds.Roots && !string.IsNullOrEmpty(task.Reference)) return false;
        return _queue.TryEnqueue(task, task.TaskId, time.GetUtcNow() + TimeSpan.FromMinutes(5));
    }

    public Task RunAsync(CancellationToken stoppingToken) =>
        _queue.RunAsync(ExecuteAsync, (task, exception) =>
            logger.LogWarning("File browse task {TaskId} stopped ({ExceptionType}).", task.TaskId, exception.GetType().Name),
            stoppingToken, reportCancellation: false);

    private async Task ExecuteAsync(FileBrowseTaskRequest task, CancellationToken stoppingToken)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60), time);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, deadline.Token);
        var cancellationToken = lifetime.Token;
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
            if (!BackupTaskLease.IsRetryable(response.Failure)) return;
            var delay = response.Failure.RetryAfter is { } retry && retry > TimeSpan.FromSeconds(2) ? retry : TimeSpan.FromSeconds(2);
            await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
        }
    }
}

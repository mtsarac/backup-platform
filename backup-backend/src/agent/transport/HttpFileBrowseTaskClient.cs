using System.Net.Http.Json;
using System.Text.Json;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Contracts.Files;

namespace BackupPlatform.Agent.Transport;

public sealed class HttpFileBrowseTaskClient(HttpClient http, AgentBackendEndpoint endpoint, TimeProvider timeProvider) : IFileBrowseTaskClient
{
    private readonly AgentHttpClient _client = new(http, endpoint, timeProvider);

    public Task<AgentBackendResult<bool>> CompleteAsync(AgentLocalIdentity identity, Guid taskId,
        FileBrowseCompletion completion, CancellationToken cancellationToken)
    {
        if (taskId == Guid.Empty) throw new ArgumentException("A task identifier is required.", nameof(taskId));
        return _client.SendEmptyAsync(identity, $"api/agent/file-browses/{taskId:D}/complete",
            JsonContent.Create(completion, options: JsonSerializerOptions.Web), cancellationToken);
    }
}

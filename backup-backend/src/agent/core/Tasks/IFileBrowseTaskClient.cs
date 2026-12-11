using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Files;

namespace BackupPlatform.Agent.Core.Tasks;

public interface IFileBrowseTaskClient
{
    Task<AgentBackendResult<bool>> CompleteAsync(AgentLocalIdentity identity, Guid taskId, FileBrowseCompletion completion, CancellationToken cancellationToken);
}

public interface IFileBrowseHandler
{
    Task<FileBrowseCompletion> HandleAsync(FileBrowseTaskRequest request, CancellationToken cancellationToken);
}

using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Contracts.Files;
using Microsoft.Extensions.Hosting;

namespace BackupPlatform.Agent.Host;

internal sealed class AgentFileBrowseTaskHostedService(FileBrowseTaskWorker worker) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => worker.RunAsync(stoppingToken);
}

internal sealed class AgentFileBrowseHandler(BackupPlatform.BackupProviders.FileSystem.FileSourceBrowser browser) : IFileBrowseHandler
{
    public Task<FileBrowseCompletion> HandleAsync(FileBrowseTaskRequest request, CancellationToken cancellationToken)
    {
        try
        {
            if (request.Kind == FileBrowseKinds.Roots)
            {
                FileBrowseEntry[] entries = browser.Roots.Where(root => root.IsAvailable)
                    .Select(root => new FileBrowseEntry
                    {
                        Name = root.DisplayName, RelativePath = root.Reference, IsDirectory = true, FullPath = root.FullPath, CanWrite = root.CanWrite
                    }).ToArray();
                return Task.FromResult(new FileBrowseCompletion { Succeeded = true, Entries = entries });
            }
            var listing = browser.List(request.Reference!, request.RelativePath, cancellationToken);
            FileBrowseEntry[] mapped = listing.Entries.Select(entry => new FileBrowseEntry
            {
                Name = entry.Name, RelativePath = entry.RelativePath, IsDirectory = entry.IsDirectory,
                IsSymbolicLink = entry.IsSymbolicLink, SizeBytes = entry.SizeBytes, CanWrite = entry.CanWrite
            }).ToArray();
            return Task.FromResult(new FileBrowseCompletion { Succeeded = true, Entries = mapped, Truncated = listing.Truncated });
        }
        catch (ArgumentException)
        {
            return Task.FromResult(new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.InvalidPath });
        }
        catch (Exception error) when (BackupPlatform.BackupProviders.FileSystem.FileErrorClassification.IsAccessDenied(error))
        {
            return Task.FromResult(new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.AccessDenied });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.Unavailable });
        }
    }
}

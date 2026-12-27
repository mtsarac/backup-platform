using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Contracts.Files;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace BackupPlatform.Agent.Host;

internal sealed class AgentFileBrowseTaskHostedService(FileBrowseTaskWorker worker) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => worker.RunAsync(stoppingToken);
}

internal sealed class AgentFileBrowseHandler(BackupPlatform.BackupProviders.FileSystem.FileSourceBrowser browser, IConfiguration? configuration = null) : IFileBrowseHandler
{
    public Task<FileBrowseCompletion> HandleAsync(FileBrowseTaskRequest request, CancellationToken cancellationToken)
    {
        try
        {
            if (request.Kind == FileBrowseKinds.Roots)
            {
                var staging = configuration?["Agent:Backup:Staging:AgentDirectory"];
                var state = staging is not null ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging))) : null;
                var readyStorage = state is not null ? Path.Combine(state, "storage") : null;
                var readyRestore = state is not null ? Path.Combine(state, "restored") : null;
                FileBrowseEntry[] entries = browser.Roots.Where(root => root.IsAvailable)
                    .Select(root => new FileBrowseEntry
                    {
                        Name = root.DisplayName,
                        RelativePath = root.Reference,
                        IsDirectory = true,
                        FullPath = root.FullPath,
                        CanWrite = root.CanWrite,
                        TotalBytes = root.TotalBytes,
                        FreeBytes = root.FreeBytes,
                        ReadyStoragePath = readyStorage,
                        ReadyRestorePath = readyRestore
                    }).ToArray();
                return Task.FromResult(new FileBrowseCompletion { Succeeded = true, Entries = entries });
            }
            if (request.Kind == FileBrowseKinds.CreateDirectory)
            {
                BackupPlatform.BackupProviders.FileSystem.FileSourceEntryInfo created;
                try
                {
                    created = browser.CreateDirectory(request.Reference!, request.RelativePath, request.DirectoryName ?? "", cancellationToken);
                }
                catch (InvalidOperationException)
                {
                    return Task.FromResult(new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.AlreadyExists });
                }
                FileBrowseEntry[] createdEntries =
                [
                    new FileBrowseEntry
                    {
                        Name = created.Name,
                        RelativePath = created.RelativePath,
                        IsDirectory = created.IsDirectory,
                        IsSymbolicLink = created.IsSymbolicLink,
                        SizeBytes = created.SizeBytes
                    }
                ];
                return Task.FromResult(new FileBrowseCompletion { Succeeded = true, Entries = createdEntries });
            }
            var listing = browser.List(request.Reference!, request.RelativePath, cancellationToken);
            FileBrowseEntry[] mapped = listing.Entries.Select(entry => new FileBrowseEntry
            {
                Name = entry.Name, RelativePath = entry.RelativePath, IsDirectory = entry.IsDirectory,
                IsSymbolicLink = entry.IsSymbolicLink, SizeBytes = entry.SizeBytes, CanWrite = entry.CanWrite
            }).ToArray();
            return Task.FromResult(new FileBrowseCompletion { Succeeded = true, Entries = mapped, Truncated = listing.Truncated });
        }
        catch (ArgumentException exception)
        {
            var code = exception.Data[BackupPlatform.BackupProviders.FileSystem.FileSourceBrowser.FailureCodeDataKey] is string mapped
                ? mapped
                : FileBrowseFailureCodes.InvalidPath;
            return Task.FromResult(new FileBrowseCompletion { ErrorCode = code });
        }
        catch (Exception error) when (BackupPlatform.BackupProviders.FileSystem.FileErrorClassification.IsAccessDenied(error))
        {
            return Task.FromResult(new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.AccessDenied });
        }
        catch (FileNotFoundException)
        {
            return Task.FromResult(new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.SourceGone });
        }
        catch (DirectoryNotFoundException)
        {
            return Task.FromResult(new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.FolderGone });
        }
        catch (IOException)
        {
            return Task.FromResult(new FileBrowseCompletion { ErrorCode = FileBrowseFailureCodes.Unavailable });
        }
    }
}

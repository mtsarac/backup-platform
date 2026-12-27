using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Host;
using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Files;
using Microsoft.Extensions.Logging.Abstractions;
using Support = BackupPlatform.AgentTests.Support;

namespace BackupPlatform.AgentTests;

public sealed class FileBrowseTaskWorkerTests
{
    private sealed class RecordingClient : IFileBrowseTaskClient
    {
        public List<(Guid TaskId, FileBrowseCompletion Completion)> Completed { get; } = [];
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AgentBackendResult<bool>> CompleteAsync(AgentLocalIdentity identity, Guid taskId, FileBrowseCompletion completion, CancellationToken cancellationToken)
        {
            Completed.Add((taskId, completion));
            Done.TrySetResult();
            return Task.FromResult(AgentBackendResult<bool>.Success(true));
        }
    }

    private sealed class StubHandler(FileBrowseCompletion completion) : IFileBrowseHandler
    {
        public Task<FileBrowseCompletion> HandleAsync(FileBrowseTaskRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(completion);
    }

    private static AgentLocalIdentity Identity(Guid agentId) =>
        new(agentId, new Uri("https://example.test"), Guid.NewGuid(), new AgentStoredCredential(Guid.NewGuid(), new string('a', 43), 1));

    [Fact]
    public async Task A_browse_task_is_handled_and_reported_once()
    {
        var agentId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var client = new RecordingClient();
        var completion = new FileBrowseCompletion
        {
            Succeeded = true,
            Entries = [new FileBrowseEntry { Name = "docs", RelativePath = "docs", IsDirectory = true }]
        };
        var worker = new FileBrowseTaskWorker(client, new Support.FakeCredentialStore(Identity(agentId)),
            new StubHandler(completion), TimeProvider.System, NullLogger<FileBrowseTaskWorker>.Instance);
        var envelope = new AgentTaskEnvelope
        {
            Id = taskId.ToString(), Type = FileBrowseProtocol.TaskType,
            FileBrowse = new FileBrowseTaskRequest
            {
                TaskId = taskId, TenantId = Guid.NewGuid(), AgentId = agentId,
                Kind = FileBrowseKinds.Entries, Reference = "files", RelativePath = ""
            }
        };
        Assert.True(worker.TryPublish(envelope));
        Assert.False(worker.TryPublish(envelope));
        Assert.False(worker.TryPublish(envelope with
        {
            FileBrowse = new FileBrowseTaskRequest
            {
                TaskId = Guid.NewGuid(), TenantId = Guid.NewGuid(), AgentId = agentId,
                Kind = FileBrowseKinds.Entries, Reference = "files", RelativePath = "../escape"
            },
            Id = Guid.NewGuid().ToString()
        }));

        using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var run = worker.RunAsync(stopping.Token);
        await client.Done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stopping.Cancel();
        await run;

        var (reportedId, reported) = Assert.Single(client.Completed);
        Assert.Equal(taskId, reportedId);
        Assert.True(reported.Succeeded);
        Assert.Equal("docs", Assert.Single(reported.Entries).RelativePath);
    }

    [Fact]
    public async Task File_browse_handler_returns_access_denied_for_unreadable_directory()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var root = Path.Combine(Path.GetTempPath(), "bp-browse-denied-" + Guid.NewGuid().ToString("N"));
        var denied = Path.Combine(root, "restricted");
        Directory.CreateDirectory(denied);
        File.SetUnixFileMode(denied, UnixFileMode.None);
        try
        {
            var browser = new BackupPlatform.BackupProviders.FileSystem.FileSourceBrowser(
                new Dictionary<string, BackupPlatform.BackupProviders.FileSystem.FileSystemRoot> { ["files"] = new(root) });
            var handler = new BackupPlatform.Agent.Host.AgentFileBrowseHandler(browser);
            var completion = await handler.HandleAsync(new FileBrowseTaskRequest
            {
                TaskId = Guid.NewGuid(), TenantId = Guid.NewGuid(), AgentId = Guid.NewGuid(),
                Kind = FileBrowseKinds.Entries, Reference = "files", RelativePath = "restricted"
            }, default);

            Assert.False(completion.Succeeded);
            Assert.Equal(FileBrowseFailureCodes.AccessDenied, completion.ErrorCode);
        }
        finally
        {
            File.SetUnixFileMode(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, recursive: true);
        }
    }

    private static FileBrowseTaskRequest CreateRequest(string reference, string relativePath, string name) => new()
    {
        TaskId = Guid.NewGuid(), TenantId = Guid.NewGuid(), AgentId = Guid.NewGuid(),
        Kind = FileBrowseKinds.CreateDirectory, Reference = reference, RelativePath = relativePath, DirectoryName = name
    };

    [Fact]
    public async Task Create_directory_maps_missing_source_parent_and_duplicates()
    {
        var root = Directory.CreateTempSubdirectory("bp-agent-browse-").FullName;
        try
        {
            var handler = new AgentFileBrowseHandler(new FileSourceBrowser(
                new Dictionary<string, FileSystemRoot> { ["files"] = new(root) }));

            var unknown = await handler.HandleAsync(CreateRequest("gone", "", "folder"), default);
            Assert.False(unknown.Succeeded);
            Assert.Equal(FileBrowseFailureCodes.SourceGone, unknown.ErrorCode);

            var parentGone = await handler.HandleAsync(CreateRequest("files", "missing", "folder"), default);
            Assert.False(parentGone.Succeeded);
            Assert.Equal(FileBrowseFailureCodes.FolderGone, parentGone.ErrorCode);

            var invalidName = await handler.HandleAsync(CreateRequest("files", "", "a/b"), default);
            Assert.False(invalidName.Succeeded);
            Assert.Equal(FileBrowseFailureCodes.InvalidPath, invalidName.ErrorCode);

            var created = await handler.HandleAsync(CreateRequest("files", "", "folder"), default);
            Assert.True(created.Succeeded);
            Assert.Equal("folder", Assert.Single(created.Entries).RelativePath);

            var duplicate = await handler.HandleAsync(CreateRequest("files", "", "folder"), default);
            Assert.False(duplicate.Succeeded);
            Assert.Equal(FileBrowseFailureCodes.AlreadyExists, duplicate.ErrorCode);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}

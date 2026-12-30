using System.Net;
using System.Text.Json;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Agent.Transport;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.BackupProviders.Abstractions.Database;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.AgentTests;

public sealed class RetainedUploadAborterTests
{
    private static readonly Guid Tenant = Guid.NewGuid(), Job = Guid.NewGuid(), Run = Guid.NewGuid(), Attempt = Guid.NewGuid(), Connection = Guid.NewGuid();
    private static readonly string State = JsonSerializer.Serialize(new { UploadId = "up-1", Parts = "<CompleteMultipartUpload/>", Offset = 1, RetainUntil = (DateTimeOffset?)null });
    private static readonly string Key = $"{Tenant:N}/{Job:N}/{Run:N}/{Attempt:N}/Sales_20261010T120000Z_abcdef12_FULL.bak";

    private static HttpRetainedUploadAborter Aborter(FakeHttpHandler handler, out HttpClient http)
    {
        http = new HttpClient(handler);
        return new HttpRetainedUploadAborter(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")), new FakeCredentialStore(TestIdentity.Create()));
    }

    [Fact]
    public async Task Aborts_through_the_backend_route_without_contacting_storage()
    {
        using var handler = new FakeHttpHandler();
        handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        var aborter = Aborter(handler, out var http);
        using var client = http;

        await aborter.AbortAsync(Attempt, new RetainedUpload("s3", Connection, Key, State), default);

        var backend = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, backend.Method);
        Assert.Equal($"/api/agent/tasks/{Attempt:D}/storage/abort-access", backend.Uri.AbsolutePath);
        Assert.Equal(Connection.ToString("D"), backend.Headers[TaskStorageProtocol.DestinationHeader]);
        Assert.False(backend.Headers.ContainsKey(TaskStorageProtocol.LeaseHeader));
    }

    [Fact]
    public async Task A_refusal_by_the_backend_fails_the_abort()
    {
        using var handler = new FakeHttpHandler();
        handler.Respond = (_, _) => Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.Conflict, """{"error":"attempt_not_terminal"}"""));
        var aborter = Aborter(handler, out var http);
        using var client = http;

        var failure = await Assert.ThrowsAsync<StorageException>(() => aborter.AbortAsync(Attempt, new RetainedUpload("s3", Connection, Key, State), default));

        Assert.Equal(StorageFailureKind.AccessDenied, failure.Kind);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("sftp", "sftp-v1")]
    [InlineData("smb", ".Sales.bak.0123456789abcdef0123456789abcdef.partial")]
    public async Task An_sftp_or_smb_upload_is_removed_through_the_backend_with_its_key_and_state(string provider, string state)
    {
        using var handler = new FakeHttpHandler();
        handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        var aborter = Aborter(handler, out var http);
        using var client = http;

        await aborter.AbortAsync(Attempt, new RetainedUpload(provider, Connection, Key, state), default);

        var backend = Assert.Single(handler.Requests);
        Assert.Equal($"/api/agent/tasks/{Attempt:D}/storage/abort-access", backend.Uri.AbsolutePath);
        Assert.Equal(Key, backend.Headers[TaskStorageProtocol.KeyHeader]);
        Assert.Equal(state, backend.Headers[TaskStorageProtocol.ProviderStateHeader]);
    }

    [Fact]
    public async Task A_drive_upload_session_leaves_nothing_to_remove()
    {
        using var handler = new FakeHttpHandler();
        var aborter = Aborter(handler, out var http);
        using var client = http;

        await aborter.AbortAsync(Attempt, new RetainedUpload("google-drive", Connection, Key, State), default);

        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("sftp", HttpStatusCode.Conflict, """{"error":"attempt_not_terminal"}""")]
    [InlineData("sftp", HttpStatusCode.InternalServerError, "")]
    [InlineData("smb", HttpStatusCode.Conflict, """{"error":"attempt_not_terminal"}""")]
    [InlineData("s3", HttpStatusCode.Conflict, """{"error":"cleanup_failed"}""")]
    public async Task A_refusal_or_cleanup_error_keeps_the_journal_until_a_later_cleaner_pass_succeeds(string provider, HttpStatusCode failureStatus, string failureBody)
    {
        var staging = Directory.CreateTempSubdirectory("bp-retained-");
        try
        {
            var artifact = ManagedBackupLayout.StagedFileName("Sales", DateTimeOffset.UtcNow, Guid.NewGuid());
            var journal = Path.Combine(staging.FullName, $"transfer-{Attempt:N}.json");
            await File.WriteAllTextAsync(journal, JsonSerializer.Serialize(new
            {
                Artifact = new { FileName = artifact },
                SourceFile = new { FileName = artifact },
                Uploads = new[] { new RetainedUpload(provider, Connection, Key, "state") }
            }));
            var answer = FakeHttpHandler.Json(failureStatus, failureBody);
            using var handler = new FakeHttpHandler();
            handler.Respond = (_, _) => Task.FromResult(answer);
            var aborter = Aborter(handler, out var http);
            using var client = http;
            var cleaner = new StagingCleaner(new AgentStagingDirectory(new AgentPath(staging.FullName)), new StagingUsageRegistry(), TimeProvider.System,
                NullLogger<StagingCleaner>.Instance, (_, _) => Task.FromResult(true), aborter);
            var options = new StagingCleanupOptions();

            await cleaner.RunAsync(options, default);
            Assert.True(File.Exists(journal));
            answer = new HttpResponseMessage(HttpStatusCode.OK);
            await cleaner.RunAsync(options, default);

            Assert.False(File.Exists(journal));
            Assert.Equal(2, handler.Requests.Count);
        }
        finally { staging.Delete(true); }
    }

    [Theory]
    [InlineData("local", false)]
    [InlineData("s3", true)]
    public async Task An_unknown_provider_or_a_foreign_key_is_not_reported_as_removed(string provider, bool foreignKey)
    {
        using var handler = new FakeHttpHandler();
        var aborter = Aborter(handler, out var http);
        using var client = http;
        var key = foreignKey ? $"{Tenant:N}/{Job:N}/{Run:N}/{Guid.NewGuid():N}/Sales_20261010T120000Z_abcdef12_FULL.bak" : Key;

        await Assert.ThrowsAsync<StorageException>(() => aborter.AbortAsync(Attempt, new RetainedUpload(provider, Connection, key, State), default));

        Assert.Empty(handler.Requests);
    }
}

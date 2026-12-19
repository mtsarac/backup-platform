using System.Net;
using System.Text.Json;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Agent.Transport;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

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
    [InlineData("sftp", true)]
    [InlineData("s3", false)]
    public async Task Other_providers_and_foreign_keys_make_no_request(string provider, bool succeeds)
    {
        using var handler = new FakeHttpHandler();
        var aborter = Aborter(handler, out var http);
        using var client = http;
        var key = succeeds ? Key : $"{Tenant:N}/{Job:N}/{Run:N}/{Guid.NewGuid():N}/Sales_20261010T120000Z_abcdef12_FULL.bak";

        var abort = aborter.AbortAsync(Attempt, new RetainedUpload(provider, Connection, key, State), default);
        if (succeeds) await abort; else await Assert.ThrowsAsync<StorageException>(() => abort);

        Assert.Empty(handler.Requests);
    }
}

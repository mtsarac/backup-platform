using System.Net;
using BackupPlatform.BackupProviders.Abstractions.Database;
using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Transport;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.AgentTests;

/// <summary>The agent's side of a central upload: what it sends, the evidence it accepts, and how each refusal ends the destination.</summary>
public sealed class CentralUploadClientTests
{
    private static readonly byte[] Data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("central upload content ", 200)));
    private static readonly StorageObjectKey Key = new("t/j/r/a/Sales_20261010T120000Z_aaaaaaaa_FULL.bak");
    private static readonly BackupDestinationContract Central = new() { StorageProvider = "central", StorageExecutionLocation = "Backend", IsPrimary = true };

    private static BackupTaskSnapshot Snapshot() => new()
    {
        TenantId = Guid.NewGuid(), JobId = Guid.NewGuid(), RunId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), AttemptNumber = 1, LeaseToken = Guid.NewGuid(),
        LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2),
        Configuration = new BackupExecutionConfiguration { Database = "Sales", Host = "sql.example.test", IntegratedSecurity = true, Destinations = [Central] }
    };

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static IStorageProvider Provider(FakeHttpHandler handler, BackupTaskSnapshot task, out HttpClient http)
    {
        http = new HttpClient(handler);
        return new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")), new FakeCredentialStore(TestIdentity.Create()))
            .CreateBackup(task, Central);
    }

    private static StoragePutOptions Options => new(StorageOverwritePolicy.Fail, ContentChecksum.Sha256(SHA256.HashData(Data)), Data.Length);

    private static HttpResponseMessage Stored(string checksum, long? size = null) =>
        FakeHttpHandler.Json(HttpStatusCode.OK, $$"""{"key":"{{Key.Value}}","sizeBytes":{{size ?? Data.Length}},"checksum":"{{checksum}}"}""");

    [Fact]
    public async Task The_artifact_is_streamed_to_the_attempt_route_under_its_lease_with_the_declared_length()
    {
        using var handler = new FakeHttpHandler();
        long? declared = null;
        handler.Respond = (request, _) =>
        {
            declared = request.Content!.Headers.ContentLength;
            return Task.FromResult(Stored(Hex(Data)));
        };
        var task = Snapshot();
        var provider = Provider(handler, task, out var http);
        using var _ = http;

        var stored = await provider.PutAsync(Key, new MemoryStream(Data), Options, null, default);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal($"/api/agent/tasks/{task.AttemptId:D}/central-upload", request.Uri.AbsolutePath);
        Assert.Equal(task.LeaseToken.ToString("D"), request.Headers[TaskStorageProtocol.LeaseHeader]);
        Assert.Equal(Key.Value, request.Headers[TaskStorageProtocol.KeyHeader]);
        Assert.Equal(Hex(Data), request.Headers[TaskStorageProtocol.ChecksumHeader]);
        Assert.Equal(Data.Length, declared);
        Assert.Equal(Encoding.ASCII.GetString(Data), request.Body);
        Assert.Equal(Data.Length, stored.SizeBytes);
        Assert.Equal(Hex(Data), stored.Checksum!.Hex);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1234)]
    [InlineData(4599)]
    public async Task Retry_queries_the_confirmed_offset_and_sends_only_the_tail(int offset)
    {
        using var handler = new FakeHttpHandler();
        var puts = 0;
        string? range = null;
        handler.Respond = (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, $$"""{"key":"{{Key.Value}}","offsetBytes":{{offset}}}"""));
            range = request.Content!.Headers.ContentRange?.ToString();
            if (++puts <= 2) throw new HttpRequestException("interrupted");
            return Task.FromResult(Stored(Hex(Data)));
        };
        var provider = Provider(handler, Snapshot(), out var http);
        using var _ = http;
        await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));
        await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));

        var stored = await provider.PutAsync(Key, new MemoryStream(Data), Options, null, default);

        Assert.Equal($"bytes {offset}-{Data.Length - 1}/{Data.Length}", range);
        Assert.Equal(Encoding.ASCII.GetString(Data[offset..]), handler.Requests.Last().Body);
        Assert.Equal(Data.Length, stored.SizeBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Checkpoint_or_resumed_task_resends_the_last_byte_of_a_complete_partial(bool hasCheckpoint)
    {
        using var handler = new FakeHttpHandler();
        string? range = null;
        handler.Respond = (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, $$"""{"key":"{{Key.Value}}","offsetBytes":{{Data.Length}}}"""));
            range = request.Content!.Headers.ContentRange?.ToString();
            return Task.FromResult(Stored(Hex(Data)));
        };
        var provider = Provider(handler, Snapshot() with { ResumeTransfer = !hasCheckpoint }, out var http);
        using var _ = http;
        StorageTransferCheckpoint? recorded = null;
        var options = Options with
        {
            Checkpoint = hasCheckpoint ? new StorageTransferCheckpoint(1, null) : null,
            RecordCheckpointAsync = (checkpoint, _) => { recorded = checkpoint; return Task.CompletedTask; }
        };

        await provider.PutAsync(Key, new MemoryStream(Data), options, null, default);

        Assert.Equal(Data.Length - 1, recorded!.VerifiedByteOffset);
        Assert.Equal($"bytes {Data.Length - 1}-{Data.Length - 1}/{Data.Length}", range);
        Assert.Equal(Encoding.ASCII.GetString(Data[^1..]), handler.Requests.Last().Body);
    }

    [Fact]
    public async Task Checkpoint_accepts_server_evidence_of_a_completed_upload_without_sending_bytes()
    {
        using var handler = new FakeHttpHandler();
        handler.Respond = (_, _) => Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK,
            $$"""{"key":"{{Key.Value}}","offsetBytes":{{Data.Length}},"published":true,"sizeBytes":{{Data.Length}},"checksum":"{{Hex(Data)}}"}"""));
        var provider = Provider(handler, Snapshot(), out var http);
        using var _ = http;

        var stored = await provider.PutAsync(Key, new MemoryStream(Data), Options with { Checkpoint = new StorageTransferCheckpoint(0, null) }, null, default);

        Assert.Equal(HttpMethod.Get, Assert.Single(handler.Requests).Method);
        Assert.Equal(Hex(Data), stored.Checksum!.Hex);
    }

    [Fact]
    public async Task Verification_is_the_platforms_evidence_compared_with_the_expectation_and_the_agent_never_hashes_it_itself()
    {
        using var handler = new FakeHttpHandler();
        // The platform reports a digest different from what the agent expected: the agent must not paper over it with a digest of its own.
        var other = new string('c', 64);
        handler.Respond = (_, _) => Task.FromResult(Stored(other));
        var provider = Provider(handler, Snapshot(), out var http);
        using var _ = http;
        await provider.PutAsync(Key, new MemoryStream(Data), Options, null, default);

        var verification = await provider.VerifyAsync(Key, new StorageVerificationExpectation(Data.Length, ContentChecksum.Sha256(SHA256.HashData(Data))), default);

        Assert.Equal(StorageVerificationStatus.ChecksumMismatch, verification.Status);
        Assert.Equal(StorageVerificationMethod.ServerSideChecksum, verification.Method);
        Assert.Equal(other, verification.ActualChecksum!.Hex);
    }

    [Fact]
    public async Task Evidence_that_matches_is_verified_and_an_object_never_uploaded_is_missing()
    {
        using var handler = new FakeHttpHandler();
        handler.Respond = (_, _) => Task.FromResult(Stored(Hex(Data)));
        var provider = Provider(handler, Snapshot(), out var http);
        using var _ = http;
        var expectation = new StorageVerificationExpectation(Data.Length, ContentChecksum.Sha256(SHA256.HashData(Data)));

        Assert.Equal(StorageVerificationStatus.Missing, (await provider.VerifyAsync(Key, expectation, default)).Status);
        await provider.PutAsync(Key, new MemoryStream(Data), Options, null, default);
        Assert.Equal(StorageVerificationStatus.Verified, (await provider.VerifyAsync(Key, expectation, default)).Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "quota_exceeded", StorageFailureKind.QuotaExceeded)]
    [InlineData(HttpStatusCode.Conflict, "insufficient_space", StorageFailureKind.InsufficientSpace)]
    [InlineData(HttpStatusCode.Conflict, "lease_conflict", StorageFailureKind.AccessDenied)]
    [InlineData(HttpStatusCode.Conflict, "central_upload_refused", StorageFailureKind.AccessDenied)]
    [InlineData(HttpStatusCode.Unauthorized, null, StorageFailureKind.AccessDenied)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "integrity_mismatch", StorageFailureKind.IntegrityMismatch)]
    [InlineData(HttpStatusCode.Conflict, "upload_in_progress", StorageFailureKind.NetworkUnavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "central_unavailable", StorageFailureKind.NetworkUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError, null, StorageFailureKind.NetworkUnavailable)]
    public async Task A_refusal_ends_the_destination_with_the_failure_kind_that_matches_it(HttpStatusCode status, string? error, StorageFailureKind kind)
    {
        using var handler = new FakeHttpHandler();
        handler.Respond = (_, _) => Task.FromResult(error is null
            ? new HttpResponseMessage(status)
            : FakeHttpHandler.Json(status, $$"""{"error":"{{error}}"}"""));
        var provider = Provider(handler, Snapshot(), out var http);
        using var _ = http;

        var failure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));

        Assert.Equal(kind, failure.Kind);
        Assert.False(await provider.ExistsAsync(Key, default));
    }

    [Fact]
    public async Task An_unreachable_platform_is_a_network_failure_the_pipeline_may_retry()
    {
        using var handler = new FakeHttpHandler();
        handler.Respond = (_, _) => throw new HttpRequestException("connection refused");
        var provider = Provider(handler, Snapshot(), out var http);
        using var _ = http;

        var failure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));

        Assert.Equal(StorageFailureKind.NetworkUnavailable, failure.Kind);
    }

    [Theory]
    [InlineData("""{"key":"other/key.bak","sizeBytes":4800,"checksum":"0000000000000000000000000000000000000000000000000000000000000000"}""")]
    [InlineData("""{"key":"t/j/r/a/Sales_20261010T120000Z_aaaaaaaa_FULL.bak","sizeBytes":0,"checksum":"0000000000000000000000000000000000000000000000000000000000000000"}""")]
    [InlineData("""{"key":"t/j/r/a/Sales_20261010T120000Z_aaaaaaaa_FULL.bak","sizeBytes":4800,"checksum":"short"}""")]
    [InlineData("not json")]
    public async Task An_answer_that_is_not_evidence_for_this_object_is_a_failure_not_a_success(string answer)
    {
        using var handler = new FakeHttpHandler();
        handler.Respond = (_, _) => Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, answer));
        var provider = Provider(handler, Snapshot(), out var http);
        using var _ = http;

        var failure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));

        Assert.Equal(StorageFailureKind.Io, failure.Kind);
    }

    [Fact]
    public async Task An_unbounded_or_overwriting_upload_is_refused_before_any_request()
    {
        using var handler = new FakeHttpHandler();
        var provider = Provider(handler, Snapshot(), out var http);
        using var _ = http;

        await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), new StoragePutOptions(StorageOverwritePolicy.Fail), null, default));
        await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options with { Overwrite = StorageOverwritePolicy.Replace }, null, default));

        Assert.Empty(handler.Requests);
    }

    private sealed class RecordingFactory : ITaskStorageProviderFactory
    {
        public int Created { get; private set; }
        public IStorageProvider CreateBackup(BackupTaskSnapshot task, BackupDestinationContract destination)
        {
            Created++;
            return new HttpTaskStorageProviderFactory(new HttpClient(new FakeHttpHandler()), new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
                new FakeCredentialStore(TestIdentity.Create())).CreateBackup(task, destination);
        }
        public IStorageProvider CreateRestore(RestoreTaskSnapshot task) => throw new NotSupportedException();
        public IStorageProvider CreateScoped(DirectStorageScope scope) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_an_agent_set_up_for_central_upload_sends_central_backups_over_the_platform_route(bool centralUpload)
    {
        var storage = new RecordingFactory();
        var factory = new BackupTaskRequestFactory(new TaskCredentials(), [StagingArea.SameHost(Path.GetTempPath())], storage, centralUpload: centralUpload);

        var request = await factory.CreateAsync(Snapshot(), default);

        Assert.Equal(centralUpload ? 1 : 0, storage.Created);
        Assert.Equal(centralUpload, request.Destinations.Single().StorageOverride is not null);
    }
}

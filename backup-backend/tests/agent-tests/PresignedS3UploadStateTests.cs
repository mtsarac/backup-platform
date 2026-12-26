using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Transport;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.AgentTests;

public sealed class PresignedS3UploadStateTests
{
    private const int ProgressStateLimit = 2_097_152;

    [Fact]
    public void Checkpoint_for_ten_thousand_parts_stays_below_half_the_progress_limit()
    {
        var parts = Enumerable.Range(1, 10_000).Select(number => new PresignedS3StorageProvider.UploadedPart(
            number, "\"" + new string('a', 32) + "\"", Convert.ToBase64String(SHA256.HashData([(byte)number]))[..24])).ToArray();
        var state = PresignedS3StorageProvider.SerializeCheckpoint(Guid.NewGuid().ToString("N"), parts, 10_000 * 5_242_880L);
        Assert.True(state.Length < ProgressStateLimit / 2, $"Checkpoint length {state.Length} is too large.");
        var parsed = PresignedS3StorageProvider.ParseCheckpoint(state);
        Assert.NotNull(parsed);
        Assert.Equal(10_000, parsed!.Parts!.Count);
        Assert.Equal(parts[^1].DigestBase64, parsed.Parts[^1].DigestBase64);
    }

    [Fact]
    public async Task A_resumed_part_with_a_changed_digest_fails_and_aborts_the_upload()
    {
        var uploadId = "upload-1";
        var key = new StorageObjectKey("tenant/attempt/full.bak");
        var now = DateTimeOffset.UtcNow;
        var stored = new Dictionary<string, byte[]>();
        var aborted = false;
        using var backend = new FakeHttpHandler
        {
            Respond = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/intent", StringComparison.Ordinal))
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStorageMultipartStartResponse(uploadId, key.Value, 4, 2, now.AddMinutes(10)), JsonSerializerOptions.Web)));
                if (path.EndsWith("/multipart/parts", StringComparison.Ordinal))
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStoragePartGrantResponse([new TaskStoragePartGrant(1, "https://s3.example.test/part/1", now.AddMinutes(10)),
                            new TaskStoragePartGrant(2, "https://s3.example.test/part/2", now.AddMinutes(10))]), JsonSerializerOptions.Web)));
                if (path.EndsWith("/multipart/complete", StringComparison.Ordinal))
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStorageMultipartCompleteResponse(key.Value, 8, "\"done\"", now), JsonSerializerOptions.Web)));
                if (path.EndsWith("/multipart/abort", StringComparison.Ordinal))
                {
                    aborted = true;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        };
        using var s3 = new FakeHttpHandler
        {
            Respond = (request, _) =>
            {
                if (request.Method == HttpMethod.Put && request.Content is not null)
                {
                    stored[request.RequestUri!.AbsolutePath] = Encoding.UTF8.GetBytes(request.Content.ReadAsStringAsync().Result);
                    var response = new HttpResponseMessage(HttpStatusCode.OK);
                    response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"part\"");
                    return Task.FromResult(response);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        };
        using var http = new HttpClient(backend);
        using var remote = new HttpClient(s3);
        var provider = new PresignedS3StorageProvider(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
            new FakeCredentialStore(TestIdentity.Create()), "/agent/tasks/attempt/storage", Guid.NewGuid(), null, true, remote);
        var payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var checksum = ContentChecksum.Sha256(SHA256.HashData(payload));
        string? checkpoint = null;
        using var cancel = new CancellationTokenSource();
        using (var stream = new MemoryStream(payload, writable: false))
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.PutAsync(key, stream,
            new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length)
            {
                RecordCheckpointAsync = (progress, _) =>
                {
                    checkpoint = progress.ProviderState;
                    cancel.Cancel();
                    return Task.CompletedTask;
                }
            }, null, cancel.Token));
        Assert.NotNull(checkpoint);
        Assert.Equal(4, stored["/part/1"].Length);

        payload[0] = 9;
        var resumed = new PresignedS3StorageProvider(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
            new FakeCredentialStore(TestIdentity.Create()), "/agent/tasks/attempt/storage", Guid.NewGuid(), null, true, remote);
        using var changed = new MemoryStream(payload, writable: false);
        var error = await Assert.ThrowsAsync<StorageException>(() => resumed.PutAsync(key, changed,
            new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length) { Checkpoint = new StorageTransferCheckpoint(4, checkpoint!) },
            null, CancellationToken.None));
        Assert.Equal(StorageFailureKind.IntegrityMismatch, error.Kind);
        Assert.True(aborted, "The resumed upload must be aborted when a part digest no longer matches.");
    }
}

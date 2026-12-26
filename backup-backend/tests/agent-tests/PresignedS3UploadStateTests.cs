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
    public async Task A_resumed_part_with_a_changed_digest_aborts_and_the_next_attempt_starts_a_new_upload()
    {
        var uploadNumber = 0;
        var activeUploadId = string.Empty;
        var abortedUploads = new List<string>();
        var stored = new Dictionary<string, byte[]>();
        var now = DateTimeOffset.UtcNow;
        var key = new StorageObjectKey("tenant/attempt/full.bak");
        using var backend = new FakeHttpHandler
        {
            Respond = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/intent", StringComparison.Ordinal))
                {
                    if (abortedUploads.Contains(activeUploadId) || activeUploadId.Length == 0)
                        activeUploadId = "upload-" + (++uploadNumber);
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStorageMultipartStartResponse(activeUploadId, key.Value, 4, 2, now.AddMinutes(10)), JsonSerializerOptions.Web)));
                }
                if (path.EndsWith("/multipart/parts", StringComparison.Ordinal))
                {
                    var body = request.Content!.ReadAsStringAsync().Result;
                    using var document = JsonDocument.Parse(body);
                    var uploadId = document.RootElement.GetProperty("uploadId").GetString()!;
                    var numbers = document.RootElement.GetProperty("partNumbers").EnumerateArray().Select(item => item.GetInt32()).ToArray();
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStoragePartGrantResponse(numbers.Select(number => new TaskStoragePartGrant(number,
                            $"https://s3.example.test/{uploadId}/part/{number}", now.AddMinutes(10))).ToArray()), JsonSerializerOptions.Web)));
                }
                if (path.EndsWith("/multipart/complete", StringComparison.Ordinal))
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStorageMultipartCompleteResponse(key.Value, 8, "\"done\"", now), JsonSerializerOptions.Web)));
                if (path.EndsWith("/multipart/abort", StringComparison.Ordinal))
                {
                    using var document = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
                    abortedUploads.Add(document.RootElement.GetProperty("uploadId").GetString()!);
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
        var payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var checksum = ContentChecksum.Sha256(SHA256.HashData(payload));
        string? checkpoint = null;
        using var cancel = new CancellationTokenSource();
        var first = CreateProvider(http, remote);
        using (var stream = new MemoryStream(payload, writable: false))
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.PutAsync(key, stream,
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
        Assert.Equal(4, stored["/upload-1/part/1"].Length);

        payload[0] = 9;
        var resumed = CreateProvider(http, remote);
        using var changed = new MemoryStream(payload, writable: false);
        var error = await Assert.ThrowsAsync<StorageException>(() => resumed.PutAsync(key, changed,
            new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length) { Checkpoint = new StorageTransferCheckpoint(4, checkpoint!) },
            null, CancellationToken.None));
        Assert.Equal(StorageFailureKind.IntegrityMismatch, error.Kind);
        Assert.Equal(["upload-1"], abortedUploads);

        payload[0] = 1;
        var nextAttempt = CreateProvider(http, remote);
        using var restored = new MemoryStream(payload, writable: false);
        var uploaded = await nextAttempt.PutAsync(key, restored,
            new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length), null, CancellationToken.None);
        Assert.Equal(8, uploaded.SizeBytes);
        Assert.Equal(4, stored["/upload-2/part/1"].Length);
        Assert.Equal(4, stored["/upload-2/part/2"].Length);
        Assert.Equal(2, uploadNumber);
    }

    [Fact]
    public async Task Part_batches_respect_the_64_MB_limit_and_use_the_agent_staging_folder()
    {
        var partSize = (64 * 1024 * 1024) + 1;
        var now = DateTimeOffset.UtcNow;
        var key = new StorageObjectKey("tenant/attempt/large.bak");
        var batchSizes = new List<int>();
        var staging = Path.Combine(Path.GetTempPath(), "bp-s3-staging-test-" + Guid.NewGuid().ToString("N"));
        using var backend = new FakeHttpHandler
        {
            Respond = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/intent", StringComparison.Ordinal))
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStorageMultipartStartResponse("upload-large", key.Value, partSize, 2, now.AddMinutes(10)), JsonSerializerOptions.Web)));
                if (path.EndsWith("/multipart/parts", StringComparison.Ordinal))
                {
                    using var document = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
                    batchSizes.Add(document.RootElement.GetProperty("partNumbers").GetArrayLength());
                    var numbers = document.RootElement.GetProperty("partNumbers").EnumerateArray().Select(item => item.GetInt32()).ToArray();
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStoragePartGrantResponse(numbers.Select(number => new TaskStoragePartGrant(number,
                            $"https://s3.example.test/large/part/{number}", now.AddMinutes(10))).ToArray()), JsonSerializerOptions.Web)));
                }
                if (path.EndsWith("/multipart/complete", StringComparison.Ordinal))
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                        new TaskStorageMultipartCompleteResponse(key.Value, partSize * 2, "\"done\"", now), JsonSerializerOptions.Web)));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        };
        using var s3 = new FakeHttpHandler
        {
            Respond = (request, _) =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK);
                response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"part\"");
                return Task.FromResult(response);
            }
        };
        using var http = new HttpClient(backend);
        using var remote = new HttpClient(s3);
        var payload = new byte[partSize * 2];
        var checksum = ContentChecksum.Sha256(SHA256.HashData(payload));
        var provider = new PresignedS3StorageProvider(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
            new FakeCredentialStore(TestIdentity.Create()), "/agent/tasks/attempt/storage", Guid.NewGuid(), null, true, remote, staging);
        using var stream = new MemoryStream(payload, writable: false);
        await provider.PutAsync(key, stream, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length), null, CancellationToken.None);
        Assert.True(Directory.Exists(staging));
        Assert.Empty(Directory.EnumerateFiles(staging));
        Assert.Equal([1, 1], batchSizes);
        Directory.Delete(staging);
    }

    private static PresignedS3StorageProvider CreateProvider(HttpClient http, HttpClient remote) =>
        new(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
            new FakeCredentialStore(TestIdentity.Create()), "/agent/tasks/attempt/storage", Guid.NewGuid(), null, true, remote);
}

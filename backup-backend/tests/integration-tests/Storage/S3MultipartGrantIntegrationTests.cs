extern alias AgentCore;
extern alias AgentTransport;

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentCore::BackupPlatform.Agent.Core.Tasks;
using AgentTransport::BackupPlatform.Agent.Transport;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.S3;
using Xunit;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class S3MultipartGrantIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private sealed class StaticCredentialStore(AgentLocalIdentity identity) : AgentCore::BackupPlatform.Agent.Core.Identity.IAgentCredentialStore
    {
        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(identity);
        public Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CallbackProgress(Action<long> callback) : IProgress<long>
    {
        public void Report(long value) => callback(value);
    }

    [Fact]
    public async Task Multipart_grants_are_bound_resumable_and_never_overwrite()
    {
        var s3Target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        var s3Http = new HttpClient();
        using (s3Http)
        {
            var s3Options = new S3StorageOptions(s3Target.Endpoint, bucket, "us-east-1", Guid.NewGuid(), Guid.NewGuid());
            var s3Credential = new S3Credential(s3Target.AccessKey, s3Target.SecretKey);
            var now = DateTimeOffset.UtcNow;
            using (var bucketResponse = await s3Http.PutAsync(
                S3Presigner.Presign(s3Options, s3Credential, HttpMethod.Put, null, null, now.AddMinutes(5), now), null))
                Assert.True(bucketResponse.IsSuccessStatusCode, "The S3 bucket could not be created.");

            await using var scenario = await BackupApiScenario.CreateAsync(fixture, new Dictionary<string, string?>
            {
                ["Backups:S3:AllowedPrivateNetworks:0"] = "127.0.0.0/8",
                ["Backups:S3:AllowedPrivateNetworks:1"] = "::1/128"
            }, kestrel: true);

            var connectionId = Guid.NewGuid();
            await using (var capabilities = fixture.CreatePlatformContext())
            {
                capabilities.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), new TenantId(scenario.Agent.TenantId),
                    "storage.s3", CapabilitySupport.Supported, null, "test", DateTimeOffset.UtcNow));
                await capabilities.SaveChangesAsync();
            }
            await using (var db = fixture.CreatePlatformContext())
            {
                var connection = new StorageConnection(connectionId, scenario.Setup.Tenant.Id, "Direct S3", "s3",
                    StorageOwnership.TenantManaged, "tenant",
                    new Dictionary<string, string>
                    {
                        ["endpoint"] = s3Target.Endpoint.ToString(),
                        ["bucket"] = bucket,
                        ["region"] = "us-east-1"
                    }, true, DateTimeOffset.UtcNow);
                connection.AttachSecret($"sc-{connectionId:N}-secret", ["accessKey", "secretKey"], DateTimeOffset.UtcNow);
                db.StorageConnections.Add(connection);
                await db.SaveChangesAsync();
            }

            var secrets = scenario.World.Factory.Services.GetRequiredService<ISecretStore>();
            await secrets.SetAsync(new SecretReference($"sc-{connectionId:N}-secret"),
                new SecretValue(JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["accessKey"] = s3Target.AccessKey, ["secretKey"] = s3Target.SecretKey
                })), default);

            using var created = await scenario.CreateJobRawAsync(new
            {
                name = "Direct S3 Job", agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true,
                    Destinations = [BackupTestDestinations.Direct("s3", connectionId, primary: true)],
                    EncryptionPolicy = "Off"
                }
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
            using var startResponse = await scenario.StartRawAsync(jobId, Guid.NewGuid().ToString("N"));
            Assert.True(startResponse.StatusCode == HttpStatusCode.OK, await startResponse.Content.ReadAsStringAsync());
            var runId = AgentWorld.ReadJson(startResponse).GetProperty("id").GetGuid();
            var claim = await scenario.ClaimAsync();
            await scenario.StartAttemptAsync(claim);

            var agentIdentity = new AgentLocalIdentity(scenario.Agent.AgentId, scenario.World.ServerAddress!,
                Guid.NewGuid(), new AgentStoredCredential(scenario.Agent.CredentialId, scenario.Agent.Secret, 1));
            var credStore = new StaticCredentialStore(agentIdentity);
            using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
            using var http = new HttpClient(handler) { BaseAddress = scenario.World.ServerAddress };
            var factory = new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(scenario.World.ServerAddress!), credStore);
            var destination = new BackupDestinationContract
            {
                StorageProvider = "s3",
                StorageConnectionId = connectionId,
                Direct = true
            };
            var taskSnapshot = new BackupTaskSnapshot
            {
                AttemptId = claim.AttemptId,
                TenantId = scenario.Setup.Tenant.Id.Value,
                JobId = jobId,
                RunId = runId,
                LeaseToken = claim.LeaseToken,
                LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
                Configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true,
                    Destinations = [destination],
                    EncryptionPolicy = "Off"
                }
            };

            var payload = new byte[16 * 1024 * 1024];
            Random.Shared.NextBytes(payload);
            var checksum = ContentChecksum.Sha256(SHA256.HashData(payload));
            var key = new StorageObjectKey(ManagedBackupLayout.AttemptScope(scenario.Setup.Tenant.Id.Value, jobId, runId, claim.AttemptId)
                + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid()));

            using (var accessRequest = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/access", scenario, claim, connectionId))
            using (var accessResponse = await http.SendAsync(accessRequest))
            {
                Assert.Equal(HttpStatusCode.OK, accessResponse.StatusCode);
                Assert.Contains("no-store", accessResponse.Headers.CacheControl?.ToString());
                using var document = JsonDocument.Parse(await accessResponse.Content.ReadAsStringAsync());
                Assert.False(document.RootElement.TryGetProperty("accessKey", out _));
                Assert.False(document.RootElement.TryGetProperty("secretKey", out _));
                Assert.False(document.RootElement.TryGetProperty("sessionToken", out _));
                Assert.False(document.RootElement.TryGetProperty("configuration", out _));
            }

            var first = await IntentAsync(http, scenario, claim, connectionId, key, payload.Length, checksum.Hex);
            Assert.Equal(key.Value, first.Key);
            Assert.Equal(2, first.PartCount);
            Assert.False(first.Completed);

            using (var refusedRequest = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/multipart/parts", scenario, claim, connectionId, key))
            {
                refusedRequest.Content = JsonContent.Create(new TaskStoragePartGrantRequest(first.UploadId, [first.PartCount + 1]));
                using var refusedResponse = await http.SendAsync(refusedRequest);
                Assert.Equal(HttpStatusCode.BadRequest, refusedResponse.StatusCode);
            }
            using (var badDigest = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/multipart/parts", scenario, claim, connectionId, key))
            {
                badDigest.Content = JsonContent.Create(new TaskStoragePartGrantRequest(first.UploadId, [1],
                    [new TaskStoragePartDigest(1, Convert.ToBase64String(new byte[15]))]));
                using var badDigestResponse = await http.SendAsync(badDigest);
                Assert.Equal(HttpStatusCode.BadRequest, badDigestResponse.StatusCode);
            }
            using (var missingDigests = await GrantPartsRawAsync(http, scenario, claim, connectionId, key, first.UploadId, [1], []))
                Assert.Equal(HttpStatusCode.BadRequest, missingDigests.StatusCode);
            using (var duplicateDigests = await GrantPartsRawAsync(http, scenario, claim, connectionId, key, first.UploadId, [1],
                [new TaskStoragePartDigest(1, Convert.ToBase64String(new byte[16])), new TaskStoragePartDigest(1, Convert.ToBase64String(new byte[16]))]))
                Assert.Equal(HttpStatusCode.BadRequest, duplicateDigests.StatusCode);
            using (var duplicateNumbers = await GrantPartsRawAsync(http, scenario, claim, connectionId, key, first.UploadId, [1, 2],
                [new TaskStoragePartDigest(1, Convert.ToBase64String(new byte[16])), new TaskStoragePartDigest(1, Convert.ToBase64String(new byte[16]))]))
                Assert.Equal(HttpStatusCode.BadRequest, duplicateNumbers.StatusCode);

            var firstPartBytes = payload.AsMemory(0, (int)first.PartSizeBytes).ToArray();
            var firstPartMd5 = Convert.ToBase64String(MD5.HashData(firstPartBytes));
            var granted = await GrantPartsAsync(http, scenario, claim, connectionId, key, first.UploadId, [1], firstPartMd5);
            var renewed = await GrantPartsAsync(http, scenario, claim, connectionId, key, first.UploadId, [1], firstPartMd5);
            foreach (var part in new[] { granted, renewed })
            {
                var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(part.Url).Query);
                Assert.True(int.Parse(query["X-Amz-Expires"]!, System.Globalization.CultureInfo.InvariantCulture) <= 600);
            }
            using (var wrongMethod = await s3Http.GetAsync(new Uri(renewed.Url)))
                Assert.Equal(HttpStatusCode.Forbidden, wrongMethod.StatusCode);
            using (var wrongKeyRequest = new HttpRequestMessage(HttpMethod.Put, new UriBuilder(new Uri(renewed.Url)) { Path = new Uri(renewed.Url).AbsolutePath + "-other" }.Uri)
                   { Content = new ByteArrayContent([1]) })
            using (var wrongKey = await s3Http.SendAsync(wrongKeyRequest))
                Assert.Equal(HttpStatusCode.Forbidden, wrongKey.StatusCode);
            using (var wrongPart = await s3Http.PutAsync(new Uri(renewed.Url.Replace("partNumber=1", "partNumber=3", StringComparison.Ordinal)), new ByteArrayContent([1])))
                Assert.Equal(HttpStatusCode.Forbidden, wrongPart.StatusCode);
            using (var wrongDigest = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/multipart/parts", scenario, claim, connectionId, key))
            {
                var wrongMd5 = MD5.HashData(new byte[] { 1, 2, 3 });
                wrongDigest.Content = JsonContent.Create(new TaskStoragePartGrantRequest(first.UploadId, [1],
                    [new TaskStoragePartDigest(1, Convert.ToBase64String(wrongMd5))]));
                using var wrongDigestGrant = await http.SendAsync(wrongDigest);
                Assert.Equal(HttpStatusCode.OK, wrongDigestGrant.StatusCode);
                var signed = Assert.Single((await wrongDigestGrant.Content.ReadFromJsonAsync<TaskStoragePartGrantResponse>())!.Parts);
                using var wrongContent = new HttpRequestMessage(HttpMethod.Put, signed.Url) { Content = new ByteArrayContent(firstPartBytes) };
                wrongContent.Content.Headers.ContentMD5 = wrongMd5;
                using var wrongContentResponse = await s3Http.SendAsync(wrongContent);
                Assert.True(wrongContentResponse.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden);
            }
            using (var part = new HttpRequestMessage(HttpMethod.Put, new Uri(renewed.Url)) { Content = new ByteArrayContent(firstPartBytes) })
            {
                part.Content.Headers.ContentMD5 = Convert.FromBase64String(firstPartMd5);
                using var partResponse = await s3Http.SendAsync(part);
                Assert.True(partResponse.IsSuccessStatusCode, $"The S3 target refused a granted part: {(int)partResponse.StatusCode} {await partResponse.Content.ReadAsStringAsync()}");
            }

            using (var wrongDestination = await GrantPartsRawAsync(http, scenario, claim, Guid.NewGuid(), key, first.UploadId, [1]))
                Assert.Equal(HttpStatusCode.Conflict, wrongDestination.StatusCode);
            var foreignKey = new StorageObjectKey(ManagedBackupLayout.AttemptScope(Guid.NewGuid(), jobId, runId, claim.AttemptId)
                + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid()));
            using (var foreignTenant = await GrantPartsRawAsync(http, scenario, claim, connectionId, foreignKey, first.UploadId, [1]))
                Assert.Equal(HttpStatusCode.BadRequest, foreignTenant.StatusCode);
            using (var staleUpload = await GrantPartsRawAsync(http, scenario, claim, connectionId, key, Guid.NewGuid().ToString("N"), [1]))
                Assert.Equal(HttpStatusCode.Conflict, staleUpload.StatusCode);

            using (var abort = await AbortRawAsync(http, scenario, claim, connectionId, key, first.UploadId))
                Assert.Equal(HttpStatusCode.OK, abort.StatusCode);
            using (var abortAgain = await AbortRawAsync(http, scenario, claim, connectionId, key, first.UploadId))
                Assert.Equal(HttpStatusCode.OK, abortAgain.StatusCode);
            using (var completeAborted = await CompleteRawAsync(http, scenario, claim, connectionId, key, first.UploadId, [new TaskStorageCompletedPart(1, "etag")]))
                Assert.Equal(HttpStatusCode.Conflict, completeAborted.StatusCode);
            using (var partsAborted = await GrantPartsRawAsync(http, scenario, claim, connectionId, key, first.UploadId, [1]))
                Assert.Equal(HttpStatusCode.Conflict, partsAborted.StatusCode);
            var objectOptions = new S3StorageOptions(s3Target.Endpoint, bucket, "us-east-1", scenario.Setup.Tenant.Id.Value, connectionId);
            var listUrl = S3Presigner.Presign(objectOptions, s3Credential, HttpMethod.Get, key,
                new Dictionary<string, string> { ["uploadId"] = first.UploadId }, DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow);
            using (var listed = await s3Http.GetAsync(listUrl))
                Assert.Equal(HttpStatusCode.NotFound, listed.StatusCode);
            var headUrl = S3Presigner.Presign(objectOptions, s3Credential, HttpMethod.Head, key, null, DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow);
            using (var headed = await s3Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, headUrl)))
                Assert.Equal(HttpStatusCode.NotFound, headed.StatusCode);

            var checkpoints = new List<StorageTransferCheckpoint>();
            using var cancel = new CancellationTokenSource();
            var provider = factory.CreateBackup(taskSnapshot, destination);
            using (var source = new MemoryStream(payload, writable: false))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.PutAsync(key, source,
                    new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length)
                    {
                        RecordCheckpointAsync = (checkpoint, _) => { checkpoints.Add(checkpoint); return Task.CompletedTask; }
                    }, new CallbackProgress(_ => cancel.Cancel()), cancel.Token));
            }
            Assert.NotEmpty(checkpoints);

            var resumedProvider = factory.CreateBackup(taskSnapshot, destination);
            var resumedProgress = new RecordingProgress();
            StorageObjectMetadata stored;
            using (var source = new MemoryStream(payload, writable: false))
            {
                stored = await resumedProvider.PutAsync(key, source,
                    new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length)
                    {
                        Checkpoint = checkpoints[^1],
                        RecordCheckpointAsync = (checkpoint, _) => { checkpoints.Add(checkpoint); return Task.CompletedTask; }
                    }, resumedProgress, CancellationToken.None);
            }
            Assert.Equal(payload.Length, stored.SizeBytes);
            Assert.All(resumedProgress.Values, value => Assert.True(value > first.PartSizeBytes));

            var retryProgress = new RecordingProgress();
            using (var source = new MemoryStream(payload, writable: false))
            {
                var retried = await resumedProvider.PutAsync(key, source,
                    new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length) { Checkpoint = checkpoints[^1] },
                    retryProgress, CancellationToken.None);
                Assert.Equal(payload.Length, retried.SizeBytes);
            }
            Assert.Empty(retryProgress.Values);

            var verified = await resumedProvider.VerifyAsync(key, new StorageVerificationExpectation(payload.Length, checksum), CancellationToken.None);
            Assert.Equal(StorageVerificationStatus.Verified, verified.Status);
            Assert.Equal(StorageVerificationMethod.ServerSideChecksum, verified.Method);
            var readUrl = S3Presigner.Presign(objectOptions, s3Credential, HttpMethod.Get, key, null, DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow);
            using (var readResponse = await s3Http.GetAsync(readUrl))
            {
                readResponse.EnsureSuccessStatusCode();
                await using var read = await readResponse.Content.ReadAsStreamAsync();
                Assert.Equal(checksum.Hex, Convert.ToHexStringLower(await SHA256.HashDataAsync(read)));
            }
            var readBackProvider = factory.CreateBackup(taskSnapshot, destination);
            var readBack = await readBackProvider.VerifyAsync(key, new StorageVerificationExpectation(payload.Length, checksum), CancellationToken.None);
            Assert.Equal(StorageVerificationStatus.Verified, readBack.Status);
            Assert.Equal(StorageVerificationMethod.ReadBack, readBack.Method);
            Assert.Contains(readBack.Method.ToString(), BackupVerificationMethods.ContentChecked);
            Assert.Contains(verified.Method.ToString(), BackupVerificationMethods.ContentChecked);

            var changed = payload.ToArray();
            changed[0] ^= 0xff;
            var changeUrl = S3Presigner.Presign(objectOptions, s3Credential, HttpMethod.Put, key, null, DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow);
            using (var changeResponse = await s3Http.PutAsync(changeUrl, new ByteArrayContent(changed)))
                Assert.True(changeResponse.IsSuccessStatusCode);
            var tampered = await readBackProvider.VerifyAsync(key, new StorageVerificationExpectation(payload.Length, checksum), CancellationToken.None);
            Assert.Equal(StorageVerificationStatus.ChecksumMismatch, tampered.Status);
            Assert.Equal(StorageVerificationMethod.ReadBack, tampered.Method);

            var completed = await IntentAsync(http, scenario, claim, connectionId, key, payload.Length, checksum.Hex);
            Assert.True(completed.Completed);
            Assert.Equal(payload.Length, completed.SizeBytes);
            using (var replay = await CompleteRawAsync(http, scenario, claim, connectionId, key, completed.UploadId, [new TaskStorageCompletedPart(1, "replay")]))
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using (var staleParts = await GrantPartsRawAsync(http, scenario, claim, connectionId, key, completed.UploadId, [1]))
                Assert.Equal(HttpStatusCode.Conflict, staleParts.StatusCode);
            using (var staleAbort = await AbortRawAsync(http, scenario, claim, connectionId, key, completed.UploadId))
                Assert.Equal(HttpStatusCode.Conflict, staleAbort.StatusCode);
        }
    }

    private static async Task<TaskStorageMultipartStartResponse> IntentAsync(HttpClient http, BackupApiScenario scenario,
        TaskClaim claim, Guid destination, StorageObjectKey key, long sizeBytes, string checksum)
    {
        using var request = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/intent", scenario, claim, destination, key);
        request.Content = JsonContent.Create(new TaskStorageVerifyRequest(sizeBytes, checksum));
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TaskStorageMultipartStartResponse>())!;
    }

    private static async Task<TaskStoragePartGrant> GrantPartsAsync(HttpClient http, BackupApiScenario scenario,
        TaskClaim claim, Guid destination, StorageObjectKey key, string uploadId, int[] partNumbers, string? contentMd5Base64 = null)
    {
        var digests = partNumbers.Select(number => new TaskStoragePartDigest(number,
            contentMd5Base64 ?? Convert.ToBase64String(new byte[16]))).ToArray();
        using var response = await GrantPartsRawAsync(http, scenario, claim, destination, key, uploadId, partNumbers, digests);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single((await response.Content.ReadFromJsonAsync<TaskStoragePartGrantResponse>())!.Parts);
    }

    private static Task<HttpResponseMessage> GrantPartsRawAsync(HttpClient http, BackupApiScenario scenario,
        TaskClaim claim, Guid destination, StorageObjectKey key, string uploadId, int[] partNumbers,
        IReadOnlyList<TaskStoragePartDigest>? digests = null)
    {
        var request = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/multipart/parts", scenario, claim, destination, key);
        request.Content = JsonContent.Create(new TaskStoragePartGrantRequest(uploadId, partNumbers,
            digests ?? partNumbers.Select(number => new TaskStoragePartDigest(number, Convert.ToBase64String(new byte[16]))).ToArray()));
        return http.SendAsync(request);
    }

    private static Task<HttpResponseMessage> CompleteRawAsync(HttpClient http, BackupApiScenario scenario,
        TaskClaim claim, Guid destination, StorageObjectKey key, string uploadId, IReadOnlyList<TaskStorageCompletedPart> parts)
    {
        var request = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/multipart/complete", scenario, claim, destination, key);
        request.Content = JsonContent.Create(new TaskStorageMultipartCompleteRequest(uploadId, parts));
        return http.SendAsync(request);
    }

    private static Task<HttpResponseMessage> AbortRawAsync(HttpClient http, BackupApiScenario scenario,
        TaskClaim claim, Guid destination, StorageObjectKey key, string uploadId)
    {
        var request = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/multipart/abort", scenario, claim, destination, key);
        request.Content = JsonContent.Create(new TaskStorageMultipartAbortRequest(uploadId));
        return http.SendAsync(request);
    }

    private static HttpRequestMessage AgentRequest(HttpMethod method, string path, BackupApiScenario scenario, TaskClaim claim, Guid destination, StorageObjectKey? key = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, claim.LeaseToken.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.DestinationHeader, destination.ToString("D"));
        if (key is not null) request.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key.Value);
        return request;
    }
}

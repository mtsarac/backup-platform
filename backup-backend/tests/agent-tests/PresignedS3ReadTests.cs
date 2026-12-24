using Microsoft.Extensions.Time.Testing;
using System.Net;
using System.Text;
using System.Text.Json;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Transport;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.AgentTests;

public sealed class PresignedS3ReadTests
{
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("restored replica bytes");
    private static readonly Uri GetUrl = new("https://s3.example.test/bucket/object?grant=get");
    private static readonly Uri HeadUrl = new("https://s3.example.test/bucket/object?grant=head");

    private static FakeHttpHandler Handler() => new()
    {
        Respond = (request, _) =>
        {
            var uri = request.RequestUri!;
            HttpResponseMessage response;
            if (uri.Host == "backup.example.test")
            {
                response = FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(new TaskStorageAccessResponse
                {
                    ProviderType = "s3",
                    ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                    GetUrl = GetUrl.ToString(),
                    HeadUrl = HeadUrl.ToString()
                }, JsonSerializerOptions.Web));
            }
            else if (uri == GetUrl && request.Method == HttpMethod.Get)
            {
                response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) };
            }
            else if (uri == HeadUrl && request.Method == HttpMethod.Head)
            {
                var content = new ByteArrayContent(Payload);
                response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            return Task.FromResult(response);
        }
    };

    private static HttpTaskStorageProviderFactory Factory(HttpClient http) =>
        new(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")), new FakeCredentialStore(TestIdentity.Create()));

    [Fact]
    public async Task A_later_part_gets_a_new_grant_when_the_one_from_preparing_has_expired()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        using var handler = new FakeHttpHandler
        {
            Respond = (request, _) =>
            {
                var uri = request.RequestUri!;
                if (uri.Host == "backup.example.test")
                {
                    var until = clock.GetUtcNow().AddMinutes(2);
                    var signed = $"https://s3.example.test/bucket/object?until={until.UtcTicks}";
                    return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(new TaskStorageAccessResponse
                    {
                        ProviderType = "s3", ExpiresAt = until, GetUrl = signed, HeadUrl = signed
                    }, JsonSerializerOptions.Web)));
                }
                var valid = clock.GetUtcNow().UtcTicks < long.Parse(uri.Query.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture);
                return Task.FromResult(valid
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) }
                    : new HttpResponseMessage(HttpStatusCode.Forbidden));
            }
        };
        using var http = new HttpClient(handler);
        var factory = new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
            new FakeCredentialStore(TestIdentity.Create()), time: clock);
        var parts = Enumerable.Range(1, 2).Select(ordinal => new RestoreTaskPart
        {
            Ordinal = ordinal, ArtifactId = Guid.NewGuid(), ReplicaId = Guid.NewGuid(),
            Source = new RestoreTaskSource
            {
                Access = "AgentDirect", StorageProvider = "s3", StorageTarget = Guid.NewGuid().ToString("D"),
                StorageKey = $"backups/part-{ordinal}.bak", SizeBytes = Payload.Length, Checksum = new string('a', 64)
            }
        }).ToArray();
        var task = new RestoreTaskSnapshot
        {
            OperationId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), TenantId = Guid.NewGuid(), LeaseToken = Guid.NewGuid(),
            Parts = parts, Target = new RestoreTaskTarget { Host = "database.test" }
        };
        var providers = parts.Select(part => factory.CreateRestore(task, part)).ToArray();
        for (var index = 0; index < parts.Length; index++)
            Assert.NotNull(await providers[index].GetMetadataAsync(new StorageObjectKey(parts[index].Source.StorageKey), default));

        clock.Advance(TimeSpan.FromMinutes(3));
        await using (var stream = await providers[1].OpenReadAsync(new StorageObjectKey(parts[1].Source.StorageKey), default))
        using (var copy = new MemoryStream())
        {
            await stream.CopyToAsync(copy);
            Assert.Equal(Payload, copy.ToArray());
        }

        var grants = handler.Requests.Where(request => request.Method == HttpMethod.Post).ToArray();
        Assert.Equal(new[] { parts[0].ArtifactId, parts[1].ArtifactId, parts[1].ArtifactId }.Select(id => id.ToString("D")),
            grants.Select(request => request.Headers[TaskStorageProtocol.ArtifactHeader]));
    }

    [Theory]
    [InlineData("downloads", "/storage/access")]
    [InlineData("replica-repairs", "/storage/source/access")]
    public async Task Scoped_read_grant_streams_and_heads_only_its_presigned_urls(string kind, string segment)
    {
        using var handler = Handler();
        using var http = new HttpClient(handler);
        var factory = Factory(http);
        var path = $"api/agent/{kind}/{Guid.NewGuid():D}{segment}";
        var provider = factory.CreateScoped(new DirectStorageScope(path, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "s3"));
        var key = new StorageObjectKey("backups/replica.bak");

        await using (var stream = await provider.OpenReadAsync(key, default))
        using (var copy = new MemoryStream())
        {
            await stream.CopyToAsync(copy);
            Assert.Equal(Payload, copy.ToArray());
        }
        var metadata = await provider.GetMetadataAsync(key, default);
        Assert.Equal(Payload.Length, metadata!.SizeBytes);
        await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(key, new MemoryStream(Payload), new StoragePutOptions(StorageOverwritePolicy.Fail, null, Payload.Length), null, default));
        await Assert.ThrowsAsync<StorageException>(() => provider.DeleteAsync(key, default));

        Assert.Equal(new[] { HttpMethod.Post, HttpMethod.Get, HttpMethod.Head }, handler.Requests.Select(request => request.Method));
        Assert.Equal(GetUrl, handler.Requests[1].Uri);
        Assert.Equal(HeadUrl, handler.Requests[2].Uri);
        Assert.Equal("/" + path, handler.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public async Task Restore_read_grant_streams_from_its_presigned_urls()
    {
        using var handler = Handler();
        using var http = new HttpClient(handler);
        var factory = Factory(http);
        var task = new RestoreTaskSnapshot
        {
            OperationId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), TenantId = Guid.NewGuid(), LeaseToken = Guid.NewGuid(),
            Parts = [new RestoreTaskPart { Ordinal = 1, ArtifactId = Guid.NewGuid(), ReplicaId = Guid.NewGuid(),
                Source = new RestoreTaskSource
                {
                    Access = "AgentDirect", StorageProvider = "s3", StorageTarget = Guid.NewGuid().ToString("D"),
                    StorageKey = "backups/replica.bak", SizeBytes = Payload.Length, Checksum = new string('a', 64)
                } }],
            Target = new RestoreTaskTarget { Host = "database.test" }
        };
        var provider = factory.CreateRestore(task, task.Parts[0]);

        await using (var stream = await provider.OpenReadAsync(new StorageObjectKey(task.Parts[0].Source.StorageKey), default))
        using (var copy = new MemoryStream())
        {
            await stream.CopyToAsync(copy);
            Assert.Equal(Payload, copy.ToArray());
        }

        Assert.Equal(new[] { HttpMethod.Post, HttpMethod.Get }, handler.Requests.Select(request => request.Method));
        Assert.Equal("/api/agent/restore-tasks/" + task.AttemptId.ToString("D") + "/storage/access", handler.Requests[0].Uri.AbsolutePath);
        Assert.Equal(task.OperationId.ToString("D"), handler.Requests[0].Headers[TaskStorageProtocol.RestoreHeader]);
        Assert.Equal(task.Parts[0].ArtifactId.ToString("D"), handler.Requests[0].Headers[TaskStorageProtocol.ArtifactHeader]);
        Assert.Equal(GetUrl, handler.Requests[1].Uri);
    }
}

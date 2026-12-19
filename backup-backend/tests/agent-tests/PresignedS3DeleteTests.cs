using System.Net;
using System.Text.Json;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Transport;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.AgentTests;

public sealed class PresignedS3DeleteTests
{
    private static readonly Uri DeleteUrl = new("https://s3.example.test/bucket/object?grant=delete");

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
                    DeleteUrl = DeleteUrl.ToString()
                }, JsonSerializerOptions.Web));
            }
            else if (uri == DeleteUrl && request.Method == HttpMethod.Delete)
            {
                response = new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            return Task.FromResult(response);
        }
    };

    [Fact]
    public async Task Scoped_delete_grant_deletes_only_its_presigned_url()
    {
        using var handler = Handler();
        using var http = new HttpClient(handler);
        var factory = new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
            new FakeCredentialStore(TestIdentity.Create()));
        var path = $"api/agent/replica-deletions/{Guid.NewGuid():D}/storage/access";
        var provider = factory.CreateScoped(new DirectStorageScope(path, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "s3"));
        var key = new StorageObjectKey("backups/replica.bak");

        Assert.True(provider.Capabilities.Supports(StorageCapabilityIds.Delete));
        Assert.True(provider.Capabilities.Supports(StorageCapabilityIds.VerifyAbsence));
        await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(key, new MemoryStream([1]),
            new StoragePutOptions(StorageOverwritePolicy.Fail, null, 1), null, default));
        await Assert.ThrowsAsync<StorageException>(() => provider.OpenReadAsync(key, default));
        await Assert.ThrowsAsync<StorageException>(() => provider.ExistsAsync(key, default));
        Assert.True(await provider.DeleteAsync(key, default));
        Assert.False(await provider.ExistsAsync(key, default));

        Assert.Equal(new[] { HttpMethod.Post, HttpMethod.Delete }, handler.Requests.Select(request => request.Method));
        Assert.Equal(DeleteUrl, handler.Requests[1].Uri);
        Assert.Equal("/" + path, handler.Requests[0].Uri.AbsolutePath);
    }
}

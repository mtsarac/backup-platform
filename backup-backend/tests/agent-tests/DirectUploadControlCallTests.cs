using System.Net;
using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Transport;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.AgentTests;

public sealed class DirectUploadControlCallTests
{
    private static readonly byte[] Data = Encoding.ASCII.GetBytes("direct upload content");
    private static readonly StorageObjectKey Key = new("t/j/r/a/Sales_20261010T120000Z_aaaaaaaa_FULL.bak");

    private static (IStorageProvider Provider, HttpClient Http) Provider(FakeHttpHandler handler)
    {
        var connection = Guid.NewGuid();
        var destination = new BackupDestinationContract { StorageProvider = "s3", StorageExecutionLocation = "Agent", Direct = true, StorageConnectionId = connection, IsPrimary = true };
        var task = new BackupTaskSnapshot
        {
            TenantId = Guid.NewGuid(), JobId = Guid.NewGuid(), RunId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), AttemptNumber = 1, LeaseToken = Guid.NewGuid(),
            LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2),
            Configuration = new BackupExecutionConfiguration { Database = "Sales", Host = "sql.example.test", IntegratedSecurity = true, Destinations = [destination] }
        };
        var http = new HttpClient(handler);
        return (new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(new Uri("https://backup.example.test/")), new FakeCredentialStore(TestIdentity.Create()))
            .CreateBackup(task, destination), http);
    }

    private static StoragePutOptions Options => new(StorageOverwritePolicy.Fail, ContentChecksum.Sha256(SHA256.HashData(Data)), Data.Length);

    [Fact]
    public async Task A_network_drop_while_recording_the_upload_intent_is_a_network_failure_that_pauses_the_transfer()
    {
        using var handler = new FakeHttpHandler { Respond = (_, _) => throw new HttpRequestException("connection reset") };
        var (provider, http) = Provider(handler);
        using var _ = http;

        var failure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));

        Assert.Equal(StorageFailureKind.NetworkUnavailable, failure.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_transient_backend_answer_to_the_upload_intent_is_a_network_failure_not_a_refusal(HttpStatusCode status)
    {
        using var handler = new FakeHttpHandler { Respond = (_, _) => Task.FromResult(new HttpResponseMessage(status)) };
        var (provider, http) = Provider(handler);
        using var _ = http;

        var failure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));

        Assert.Equal(StorageFailureKind.NetworkUnavailable, failure.Kind);
    }

    [Fact]
    public async Task A_transient_backend_answer_to_the_access_request_is_a_network_failure_not_a_refusal()
    {
        using var handler = new FakeHttpHandler
        {
            Respond = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/storage/intent", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
        };
        var (provider, http) = Provider(handler);
        using var _ = http;

        var failure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));

        Assert.Equal(StorageFailureKind.NetworkUnavailable, failure.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task A_refused_upload_intent_stays_a_refusal(HttpStatusCode status)
    {
        using var handler = new FakeHttpHandler { Respond = (_, _) => Task.FromResult(new HttpResponseMessage(status)) };
        var (provider, http) = Provider(handler);
        using var _ = http;

        var failure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(Key, new MemoryStream(Data), Options, null, default));

        Assert.Equal(StorageFailureKind.AccessDenied, failure.Kind);
    }
}

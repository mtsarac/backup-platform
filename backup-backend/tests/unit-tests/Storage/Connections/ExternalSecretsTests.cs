using System.Net;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.SecretProviders.DataProtection;
using Microsoft.AspNetCore.DataProtection;

namespace BackupPlatform.UnitTests.Storage.Connections;

[Trait("Category", "Frozen")]
public sealed class ExternalSecretsTests
{
    [Fact]
    public async Task DeniedEnumerationFailsClosed()
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var vault = new VaultCiphertextRepository(new HttpClient(handler), new Uri("https://vault.example/"), "secret", "backup", () => "token");
        var aws = new AwsSecretsCiphertextRepository(new HttpClient(handler), "eu-west-1", "backup/", () => new AwsSecretCredentials("access", "secret"));
        await Assert.ThrowsAsync<SecretUnavailableException>(() => vault.ListAsync("dbc-agent-", default));
        await Assert.ThrowsAsync<SecretUnavailableException>(() => aws.ListAsync("dbc-agent-", default));
    }

    [Fact]
    public async Task VaultListsOnlyReferencesWithTheRequestedAgentPrefix()
    {
        var handler = new Handler(request =>
        {
            Assert.Equal("https://vault.example/v1/secret/metadata/backup/?list=true", request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":{"keys":["dbc-agent-a-1","dbc-agent-b-1","storage-1"]}}""")
            });
        });
        var repository = new VaultCiphertextRepository(new HttpClient(handler), new Uri("https://vault.example/"), "secret", "backup", () => "token");
        Assert.Equal(["dbc-agent-a-1"], await repository.ListAsync("dbc-agent-a-", default));
    }

    [Fact]
    public async Task AwsEnumeratesEveryPageAndRemovesTheConfiguredPrefix()
    {
        var calls = 0;
        var handler = new Handler(request =>
        {
            Assert.Equal("secretsmanager.ListSecrets", request.Headers.GetValues("X-Amz-Target").Single());
            var json = ++calls == 1
                ? """{"SecretList":[{"Name":"backup/dbc-agent-a-1"},{"Name":"backup/dbc-agent-b-1"}],"NextToken":"next"}"""
                : """{"SecretList":[{"Name":"backup/dbc-agent-a-2"}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        });
        var repository = new AwsSecretsCiphertextRepository(new HttpClient(handler), "eu-west-1", "backup/", () => new AwsSecretCredentials("access", "secret"));
        Assert.Equal(["dbc-agent-a-1", "dbc-agent-a-2"], await repository.ListAsync("dbc-agent-a-", default));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task VaultReceivesOnlyProtectedCiphertextAndReferenceBoundValuesRoundTrip()
    {
        string? stored = null;
        var handler = new Handler(async request =>
        {
            Assert.Equal("vault-token", request.Headers.GetValues("X-Vault-Token").Single());
            if (request.Method == HttpMethod.Post)
            {
                var body = await request.Content!.ReadAsStringAsync();
                Assert.DoesNotContain("sensitive-password", body);
                using var json = System.Text.Json.JsonDocument.Parse(body);
                stored = json.RootElement.GetProperty("data").GetProperty("ciphertext").GetString();
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { data = new { data = new { ciphertext = stored } } })) };
        });
        var repository = new VaultCiphertextRepository(new HttpClient(handler), new Uri("https://vault.example/"), "secret", "backup", () => "vault-token");
        var store = new DataProtectionSecretStore(new EphemeralDataProtectionProvider(), repository);
        var reference = new SecretReference("db-agent-1");
        await store.SetAsync(reference, new SecretValue("sensitive-password"), default);
        Assert.Equal("sensitive-password", (await store.ResolveAsync(reference, default)).Reveal());
    }

    [Fact]
    public async Task AwsRequestsAreSessionSignedAndRemoteErrorsNeverExposeBodies()
    {
        var handler = new Handler(request =>
        {
            Assert.StartsWith("AWS4-HMAC-SHA256 Credential=access/", request.Headers.Authorization!.ToString());
            Assert.Equal("session", request.Headers.GetValues("X-Amz-Security-Token").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("private server diagnostic") });
        });
        var repository = new AwsSecretsCiphertextRepository(new HttpClient(handler), "eu-west-1", "backup/", () => new AwsSecretCredentials("access", "secret", "session"));
        var error = await Assert.ThrowsAsync<SecretUnavailableException>(() => repository.GetAsync("db-agent-1", default));
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public async Task AwsScheduledDeletionIsAbsentAndWritingTheSameReferenceRestoresIt()
    {
        var actions = new List<string>();
        var handler = new Handler(request =>
        {
            var action = request.Headers.GetValues("X-Amz-Target").Single().Split('.').Last();
            actions.Add(action);
            var response = action is "GetSecretValue" or "CreateSecret"
                ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"__type":"InvalidRequestException"}""") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(action == "DescribeSecret" ? """{"DeletedDate":1760000000}""" : "{}") };
            return Task.FromResult(response);
        });
        var repository = new AwsSecretsCiphertextRepository(new HttpClient(handler), "eu-west-1", "backup/", () => new AwsSecretCredentials("access", "secret"));
        Assert.Null(await repository.GetAsync("reference", default));
        await repository.SetAsync("reference", "ciphertext", default);
        Assert.Equal(new[] { "GetSecretValue", "DescribeSecret", "CreateSecret", "DescribeSecret", "RestoreSecret", "PutSecretValue" }, actions);
    }

    [Fact]
    public async Task VaultDestroyRemovesEveryVersionThroughTheMetadataEndpointEvenWhenTheLatestVersionIsSoftDeleted()
    {
        var calls = new List<string>();
        var handler = new Handler(request =>
        {
            calls.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(request.Method == HttpMethod.Get ? HttpStatusCode.NotFound : HttpStatusCode.NoContent));
        });
        var repository = new VaultCiphertextRepository(new HttpClient(handler), new Uri("https://vault.example/"), "secret", "backup", () => "token");
        await repository.DestroyAsync("reference", default);
        Assert.Contains("DELETE /v1/secret/metadata/backup/reference", calls);
        Assert.DoesNotContain("DELETE /v1/secret/data/backup/reference", calls);
    }

    [Fact]
    public async Task AwsDestroyForceDeletesWithoutARecoveryWindowEvenWhenTheSecretIsScheduledForDeletion()
    {
        var bodies = new List<string>();
        var handler = new Handler(async request =>
        {
            var action = request.Headers.GetValues("X-Amz-Target").Single().Split('.').Last();
            if (action == "DeleteSecret") bodies.Add(await request.Content!.ReadAsStringAsync());
            return action == "GetSecretValue"
                ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"__type":"InvalidRequestException"}""") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(action == "DescribeSecret" ? """{"DeletedDate":1760000000}""" : "{}") };
        });
        var repository = new AwsSecretsCiphertextRepository(new HttpClient(handler), "eu-west-1", "backup/", () => new AwsSecretCredentials("access", "secret"));
        await repository.DestroyAsync("reference", default);
        var body = Assert.Single(bodies);
        Assert.Contains("\"ForceDeleteWithoutRecovery\":true", body);
        Assert.DoesNotContain("RecoveryWindowInDays", body);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => respond(request);
    }
}

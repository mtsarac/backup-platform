using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Encryption;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

public sealed class PlatformEncryptionStatusApiTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string StatusRoute = "/api/platform/encryption/status";
    private const string RecoveryFileRoute = "/api/platform/encryption/recovery-file";

    [Fact]
    public async Task PlatformAdminSeesWhetherTheMasterKeyIsConfiguredWithoutAnyKeyMaterial()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(account);
        using var response = await admin.GetAsync(StatusRoute);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var recovery = AgentWorld.ReadJson(response).GetProperty("platformRecovery");
        Assert.Equal("not_configured", recovery.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, recovery.GetProperty("keyId").ValueKind);

        using var issued = await admin.SendAsync(HttpMethod.Post, RecoveryFileRoute, new { currentPassword = account.Password });
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var body = AgentWorld.ReadJson(issued);
        using var withKey = await admin.GetAsync(StatusRoute);
        var status = AgentWorld.ReadJson(withKey);
        Assert.Equal("configured", status.GetProperty("platformRecovery").GetProperty("state").GetString());
        Assert.Equal(body.GetProperty("keyId").GetString(), status.GetProperty("platformRecovery").GetProperty("keyId").GetString());
        Assert.DoesNotContain("PUBLIC KEY", await withKey.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var privatePem = (await world.Factory.Services.GetRequiredService<ISecretStore>().ResolveAsync(PlatformMasterKeyService.Secret, CancellationToken.None)).Reveal();
        using var recovered = RecoveryFile.Import(body.GetProperty("file").GetString()!, body.GetProperty("code").GetString());
        using var expected = RSA.Create();
        expected.ImportFromPem(privatePem);
        Assert.Equal(expected.ExportSubjectPublicKeyInfo(), recovered.ExportSubjectPublicKeyInfo());
        Assert.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----", body.GetProperty("file").GetString());
    }

    [Fact]
    public async Task OtherRolesAndAnonymousCallersAreRefused()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();
        var user = await world.SignInAsync(account);
        using var forbidden = await user.GetAsync(StatusRoute);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var anonymous = await world.Anonymous.GetAsync(StatusRoute);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var issuedForbidden = await user.SendAsync(HttpMethod.Post, RecoveryFileRoute, new { currentPassword = account.Password });
        Assert.Equal(HttpStatusCode.Forbidden, issuedForbidden.StatusCode);
        using var issuedAnonymous = await world.Anonymous.PostAsync(RecoveryFileRoute, null);
        Assert.Equal(HttpStatusCode.Unauthorized, issuedAnonymous.StatusCode);
    }
}

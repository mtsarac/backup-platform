using System.Net;
using System.Text.Json;
using BackupPlatform.Domain.Storage;
using BackupPlatform.IntegrationTests.Storage.Connections;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Smb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class SmbStorageEndpointIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static Dictionary<string, string?> Settings(SmbServer server) => new()
    {
        ["Backups:Smb:AllowedPrivateNetworks:0"] = $"{server.Host}/32"
    };

    private static async Task<Guid> CreateAsync(StorageConnectionApiIntegrationTests.ApiWorld world, SmbServer server, string name, string share, string password)
    {
        using var created = await world.Admin.SendAsync(HttpMethod.Post, world.TenantRoot + "/storage-connections", new
        {
            providerType = "smb", name,
            configuration = new Dictionary<string, string> { ["host"] = server.Host, ["share"] = share, ["username"] = server.User },
            secret = new Dictionary<string, string> { ["password"] = password }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Connection_test_folder_browsing_and_creation_work_against_a_samba_share()
    {
        var server = TestContainers.SmbServer;
        await using var world = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture, configuration: Settings(server));
        var configuration = new Dictionary<string, string> { ["host"] = server.Host, ["share"] = server.Share, ["username"] = server.User };
        using var created = await world.Admin.SendAsync(HttpMethod.Post, world.TenantRoot + "/storage-connections", new
        {
            providerType = "smb", name = "NAS", configuration,
            secret = new Dictionary<string, string> { ["password"] = server.Password }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdText = await created.Content.ReadAsStringAsync();
        Assert.DoesNotContain(server.Password, createdText, StringComparison.Ordinal);
        using var createdJson = JsonDocument.Parse(createdText);
        var view = createdJson.RootElement;
        var id = view.GetProperty("id").GetGuid();
        Assert.True(view.GetProperty("hasSecret").GetBoolean());
        Assert.Contains(view.GetProperty("secretFieldNames").EnumerateArray(), field => field.GetString() == "password");
        Assert.DoesNotContain(view.GetProperty("secretFieldNames").EnumerateArray(), field => field.GetString() == "username");

        using var tested = await world.Admin.SendAsync(HttpMethod.Post, $"{world.TenantRoot}/storage-connections/{id}/test", new { });
        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        using var testedJson = JsonDocument.Parse(await tested.Content.ReadAsStringAsync());
        Assert.Equal("Succeeded", testedJson.RootElement.GetProperty("test").GetProperty("status").GetString());
        Assert.Equal("ok", testedJson.RootElement.GetProperty("test").GetProperty("code").GetString());
        Assert.Equal("/backup-platform", testedJson.RootElement.GetProperty("connection").GetProperty("configuration").GetProperty("folder").GetString());

        using var listed = await world.Admin.GetAsync($"{world.TenantRoot}/storage-connections/{id}/folders?folder=/");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var listing = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.Equal("/", listing.RootElement.GetProperty("currentFolder").GetString());
        Assert.Equal("/backup-platform", listing.RootElement.GetProperty("resolvedBaseDirectory").GetString());
        Assert.Contains(listing.RootElement.GetProperty("entries").EnumerateArray(), entry => entry.GetProperty("name").GetString() == "backup-platform");

        using var createdFolder = await world.Admin.SendAsync(HttpMethod.Post, $"{world.TenantRoot}/storage-connections/{id}/folders",
            new { parent = "/backup-platform", name = $"Klasor {Guid.NewGuid():N}" });
        Assert.Equal(HttpStatusCode.OK, createdFolder.StatusCode);

        await using var context = fixture.CreatePlatformContext();
        Assert.Single(await context.AuditEvents.AsNoTracking()
            .Where(row => row.Action == StorageConnectionAuditActions.FolderCreated && row.TargetId == id.ToString("D")).ToListAsync());
    }

    [Fact]
    public async Task Wrong_password_and_missing_share_report_distinct_failed_test_codes()
    {
        var server = TestContainers.SmbServer;
        await using var world = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture, configuration: Settings(server));
        var wrongPassword = await CreateAsync(world, server, "Wrong password", server.Share, "not-the-password");
        var missingShare = await CreateAsync(world, server, "Missing share", "MissingShare", server.Password);

        using var wrong = await world.Admin.SendAsync(HttpMethod.Post, $"{world.TenantRoot}/storage-connections/{wrongPassword}/test", new { });
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        using var wrongJson = JsonDocument.Parse(await wrong.Content.ReadAsStringAsync());
        Assert.Equal("Failed", wrongJson.RootElement.GetProperty("test").GetProperty("status").GetString());
        Assert.Equal("authentication_failed", wrongJson.RootElement.GetProperty("test").GetProperty("code").GetString());

        using var missing = await world.Admin.SendAsync(HttpMethod.Post, $"{world.TenantRoot}/storage-connections/{missingShare}/test", new { });
        Assert.Equal(HttpStatusCode.OK, missing.StatusCode);
        using var missingJson = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
        Assert.Equal("Failed", missingJson.RootElement.GetProperty("test").GetProperty("status").GetString());
        Assert.Equal("storage_share_not_found", missingJson.RootElement.GetProperty("test").GetProperty("code").GetString());
    }

}

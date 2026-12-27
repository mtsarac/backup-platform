using BackupPlatform.Storage;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.Json;
using BackupPlatform.Api.Security;
using BackupPlatform.Domain.Audit;
using BackupPlatform.IntegrationTests.Storage.Connections;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class SftpFolderEndpointIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Listing_uses_saved_connection_audits_without_folder_names_and_is_rate_limited()
    {
        var server = TestContainers.SftpHomeServer;
        var settings = new Dictionary<string, string?>
        {
            ["Backups:Sftp:AllowedPrivateNetworks:0"] = "127.0.0.1/32",
            ["Backups:Sftp:AllowedPrivateNetworks:1"] = "10.0.0.0/8",
            ["Backups:Sftp:AllowedPrivateNetworks:2"] = "172.16.0.0/12",
            ["Backups:Sftp:AllowedPrivateNetworks:3"] = "192.168.0.0/16",
        };
        await using var world = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture,
            configuration: settings,
            configureServices: services => services.AddSingleton(new AgentRateLimitOptions { FolderListingPerTenant = 2 }));

        using var created = await world.Admin.SendAsync(HttpMethod.Post, world.TenantRoot + "/storage-connections",
            new
            {
                providerType = "sftp",
                name = "NAS",
                configuration = new Dictionary<string, string>
                {
                    ["host"] = server.Host,
                    ["port"] = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["username"] = server.User,
                    ["authenticationType"] = "password",
                    ["hostKeyFingerprint"] = server.Fingerprint
                },
                secret = new Dictionary<string, string> { ["password"] = server.Password }
            });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();

        using var listed = await world.Admin.SendAsync(HttpMethod.Get,
            $"{world.TenantRoot}/storage-connections/{id}/sftp-folders?folder=/home/homeuser");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var body = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.Equal("/home/homeuser/backup-platform", body.RootElement.GetProperty("resolvedBaseDirectory").GetString());
        Assert.Equal("/home/homeuser", body.RootElement.GetProperty("currentFolder").GetString());
        Assert.Contains(body.RootElement.GetProperty("entries").EnumerateArray(), entry => entry.GetProperty("name").GetString() == "upload");

        using var second = await world.Admin.SendAsync(HttpMethod.Get,
            $"{world.TenantRoot}/storage-connections/{id}/sftp-folders?folder=/home/homeuser");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var limited = await world.Admin.SendAsync(HttpMethod.Get,
            $"{world.TenantRoot}/storage-connections/{id}/sftp-folders?folder=/home/homeuser");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        await using var context = fixture.CreatePlatformContext();
        var audits = await context.AuditEvents.AsNoTracking()
            .Where(row => row.Action == StorageConnectionAuditActions.SftpFolderListed && row.TargetId == id.ToString("D"))
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        foreach (var audit in audits)
        {
            Assert.Equal(world.Tenant.Id, audit.TenantId);
            Assert.DoesNotContain("homeuser", audit.DetailsJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("backup-platform", audit.DetailsJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("/", audit.DetailsJson, StringComparison.Ordinal);
        }
    }
}

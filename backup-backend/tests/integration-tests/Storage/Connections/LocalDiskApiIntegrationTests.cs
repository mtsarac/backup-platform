using System.Net;

namespace BackupPlatform.IntegrationTests;

public sealed class LocalDiskApiIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Local_disks_are_listed_for_their_computer_with_path_and_capacity()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var tenant = setup.Tenant.Id.Value;
        var agent = Guid.NewGuid();

        using var create = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{tenant}/storage-connections", new
        {
            providerType = "local",
            name = "Data disk",
            configuration = new Dictionary<string, string> { ["agentId"] = agent.ToString("D"), ["volume"] = "/srv/data" }
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        using var list = await setup.Admin.GetAsync($"/api/tenants/{tenant}/agents/{agent}/local-disks");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var disk = Assert.Single(AgentWorld.ReadJson(list).EnumerateArray());
        Assert.Equal("Data disk", disk.GetProperty("name").GetString());
        Assert.Equal("/srv/data", disk.GetProperty("path").GetString());
        Assert.Equal(agent, disk.GetProperty("agentId").GetGuid());

        using var other = await setup.Admin.GetAsync($"/api/tenants/{tenant}/agents/{Guid.NewGuid()}/local-disks");
        Assert.Empty(AgentWorld.ReadJson(other).EnumerateArray());

        using var delete = await setup.Admin.SendAsync(HttpMethod.Delete, $"/api/tenants/{tenant}/storage-connections/{disk.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using var after = await setup.Admin.GetAsync($"/api/tenants/{tenant}/agents/{agent}/local-disks");
        Assert.Empty(AgentWorld.ReadJson(after).EnumerateArray());
    }
}

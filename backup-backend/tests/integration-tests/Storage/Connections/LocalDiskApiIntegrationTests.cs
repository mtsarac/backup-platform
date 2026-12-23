using System.Net;

namespace BackupPlatform.IntegrationTests;

public sealed class LocalDiskApiIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Local_disks_can_be_created_listed_and_removed_for_their_computer()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var tenant = setup.Tenant.Id.Value;
        var agent = await world.EnrollAsync(setup);
        var baseUrl = $"/api/tenants/{tenant}/agents/{agent.AgentId}/local-disks";

        using var relative = await setup.Admin.SendAsync(HttpMethod.Post, baseUrl, new { name = "Bad", path = "srv/data" });
        Assert.Equal(HttpStatusCode.BadRequest, relative.StatusCode);

        using var unknownAgent = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{tenant}/agents/{Guid.NewGuid()}/local-disks", new { name = "Ghost", path = "/srv/data" });
        Assert.Equal(HttpStatusCode.NotFound, unknownAgent.StatusCode);

        using var create = await setup.Admin.SendAsync(HttpMethod.Post, baseUrl, new { name = "Data disk", path = "/srv/data" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = AgentWorld.ReadJson(create);
        var diskId = created.GetProperty("id").GetGuid();
        Assert.Equal("Data disk", created.GetProperty("name").GetString());
        Assert.Equal("/srv/data", created.GetProperty("path").GetString());
        Assert.Equal(agent.AgentId, created.GetProperty("agentId").GetGuid());
        var free = created.GetProperty("freeBytes");
        if (free.ValueKind == System.Text.Json.JsonValueKind.Null)
            Assert.Equal("CapacityUnavailable", created.GetProperty("capacityStatus").GetString());
        else
            Assert.True(free.GetInt64() >= 0);

        using var list = await setup.Admin.GetAsync(baseUrl);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var disk = Assert.Single(AgentWorld.ReadJson(list).EnumerateArray());
        Assert.Equal(diskId, disk.GetProperty("id").GetGuid());
        Assert.Equal("/srv/data", disk.GetProperty("path").GetString());

        var otherAgent = await world.EnrollAsync(setup);
        using var other = await setup.Admin.GetAsync($"/api/tenants/{tenant}/agents/{otherAgent.AgentId}/local-disks");
        Assert.Empty(AgentWorld.ReadJson(other).EnumerateArray());

        using var wrongDelete = await setup.Admin.SendAsync(HttpMethod.Delete, $"/api/tenants/{tenant}/agents/{Guid.NewGuid()}/local-disks/{diskId}");
        Assert.Equal(HttpStatusCode.NotFound, wrongDelete.StatusCode);

        using var delete = await setup.Admin.SendAsync(HttpMethod.Delete, $"{baseUrl}/{diskId}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using var after = await setup.Admin.GetAsync(baseUrl);
        Assert.Empty(AgentWorld.ReadJson(after).EnumerateArray());
    }
}

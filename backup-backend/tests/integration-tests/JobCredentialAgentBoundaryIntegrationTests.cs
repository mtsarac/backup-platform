using System.Net;
using BackupPlatform.Contracts.Backups;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class JobCredentialAgentBoundaryIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static object Body(Guid agentId) => new
    {
        name = "Boundary", agentId,
        configuration = new BackupExecutionConfiguration
        {
            Database = "master", Host = "sql-server", IntegratedSecurity = false, DatabaseLogin = new("sa", "Boundary-S3cret-pw"), Destinations = BackupTestDestinations.LocalBackend
        }
    };

    private async Task<int> SecretsAsync(Guid agentId)
    {
        await using var context = fixture.CreatePlatformContext();
        var prefix = $"dbc-{agentId:N}-%";
        return await context.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from platform_secrets where \"Name\" like {prefix}").SingleAsync();
    }

    [Fact]
    public async Task Updating_a_job_to_an_agent_of_another_tenant_writes_no_secret_into_that_agents_namespace()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var foreign = await scenario.World.EnrollAsync(await scenario.World.CreateTenantAsync());
        var jobId = await scenario.CreateJobAsync();

        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, $"{scenario.Root}/backup-jobs/{jobId}", Body(foreign.AgentId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await SecretsAsync(foreign.AgentId));
    }

    [Fact]
    public async Task A_refused_job_update_leaves_no_minted_login_behind()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);

        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, $"{scenario.Root}/backup-jobs/{Guid.NewGuid()}", Body(scenario.Agent.AgentId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await SecretsAsync(scenario.Agent.AgentId));
    }

    [Fact]
    public async Task Updating_an_archived_job_leaves_no_minted_login_behind()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var jobId = await scenario.CreateJobAsync();
        using (var archived = await scenario.Admin.SendAsync(HttpMethod.Delete, $"{scenario.Root}/backup-jobs/{jobId}")) Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);

        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, $"{scenario.Root}/backup-jobs/{jobId}", Body(scenario.Agent.AgentId));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await SecretsAsync(scenario.Agent.AgentId));
    }
}

using System.Net;
using BackupPlatform.Api.Databases;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

public sealed class JobCredentialAgentBoundaryIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static object Body(Guid agentId, string version = "1") => new
    {
        name = "Boundary", agentId,
        configuration = new BackupExecutionConfiguration
        {
            Database = "master", Host = "sql-server", IntegratedSecurity = false, DatabaseLogin = new("sa", "Boundary-S3cret-pw"), Destinations = BackupTestDestinations.LocalBackend,
            EncryptionPolicy = "Off"
        },
        version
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

    private static object ReferenceBody(Guid agentId, string reference) => new
    {
        name = "Boundary", agentId,
        configuration = new BackupExecutionConfiguration
        {
            Database = "master", Host = "sql-server", IntegratedSecurity = false, DatabaseCredentialReference = reference, Destinations = BackupTestDestinations.LocalBackend,
            EncryptionPolicy = "Off"
        }
    };

    private static async Task<string> ReferenceOfAsync(BackupApiScenario scenario, HttpResponseMessage response) =>
        AgentWorld.ReadJson(response).GetProperty("configuration").GetProperty("databaseCredentialReference").GetString()!;

    [Fact]
    public async Task Replacing_a_jobs_login_leaves_the_replaced_login_to_the_sweep_after_the_grace_period()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var agent = scenario.Agent.AgentId;
        using var created = await scenario.Admin.SendAsync(HttpMethod.Post, $"{scenario.Root}/backup-jobs", Body(agent));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var first = await ReferenceOfAsync(scenario, created);

        using var updated = await scenario.Admin.SendAsync(HttpMethod.Put, $"{scenario.Root}/backup-jobs/{jobId}", Body(agent));

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var second = await ReferenceOfAsync(scenario, updated);
        Assert.NotEqual(first, second);
        Assert.Equal(2, await SecretsAsync(agent));
        scenario.Clock.Advance(JobCredentialSweepWorker.Grace + TimeSpan.FromMinutes(1));
        await scenario.World.Factory.Services.GetRequiredService<JobCredentialSweepWorker>().SweepAsync(default);
        Assert.Equal(1, await SecretsAsync(agent));
        var secrets = scenario.World.Factory.Services.GetRequiredService<ISecretStore>();
        Assert.False(await secrets.ExistsAsync(new SecretReference(first), default));
        Assert.True(await secrets.ExistsAsync(new SecretReference(second), default));
    }

    [Fact]
    public async Task Replacing_a_jobs_login_keeps_the_replaced_login_while_another_job_still_uses_it()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var agent = scenario.Agent.AgentId;
        using var created = await scenario.Admin.SendAsync(HttpMethod.Post, $"{scenario.Root}/backup-jobs", Body(agent));
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var shared = await ReferenceOfAsync(scenario, created);
        using var other = await scenario.Admin.SendAsync(HttpMethod.Post, $"{scenario.Root}/backup-jobs", ReferenceBody(agent, shared));
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);

        using var updated = await scenario.Admin.SendAsync(HttpMethod.Put, $"{scenario.Root}/backup-jobs/{jobId}", Body(agent));

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.True(await scenario.World.Factory.Services.GetRequiredService<ISecretStore>().ExistsAsync(new SecretReference(shared), default));
    }

    [Fact]
    public async Task Updating_a_job_without_replacing_its_login_keeps_the_login()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var agent = scenario.Agent.AgentId;
        using var created = await scenario.Admin.SendAsync(HttpMethod.Post, $"{scenario.Root}/backup-jobs", Body(agent));
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var reference = await ReferenceOfAsync(scenario, created);

        using var updated = await scenario.Admin.SendAsync(HttpMethod.Put, $"{scenario.Root}/backup-jobs/{jobId}", ReferenceBody(agent, reference));

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.True(await scenario.World.Factory.Services.GetRequiredService<ISecretStore>().ExistsAsync(new SecretReference(reference), default));
    }
}

using System.Net;
using BackupPlatform.Api.Databases;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

public sealed class JobCredentialLifecycleIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string Password = "Lifecycle-S3cret-pw";

    private static object Body(Guid agentId) => new
    {
        name = "Lifecycle", agentId,
        configuration = new BackupExecutionConfiguration
        {
            Database = "master", Host = "sql-server", IntegratedSecurity = false, DatabaseLogin = new("sa", Password), Destinations = BackupTestDestinations.LocalBackend,
            EncryptionPolicy = "Off"
        }
    };

    private static Dictionary<string, string> Key(string key) => new() { ["Idempotency-Key"] = key };

    private async Task<int> SecretsAsync(Guid agentId)
    {
        await using var context = fixture.CreatePlatformContext();
        var prefix = $"dbc-{agentId:N}-%";
        return await context.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from platform_secrets where \"Name\" like {prefix}").SingleAsync();
    }

    private async Task ClearClaimsAsync()
    {
        await using var context = fixture.CreatePlatformContext();
        await context.Database.ExecuteSqlRawAsync("DELETE FROM job_credential_claims");
    }

    private async Task<int> ClaimsAsync()
    {
        await using var context = fixture.CreatePlatformContext();
        return await context.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from job_credential_claims").SingleAsync();
    }

    private async Task<NpgsqlConnection> LockAgentAsync(Guid agentId)
    {
        var connection = await RuntimeSession.OpenPlatformAsync(fixture.ConnectionString);
        await new NpgsqlCommand("BEGIN", connection).ExecuteNonQueryAsync();
        await new NpgsqlCommand($"SELECT \"Id\" FROM agents WHERE \"Id\" = '{agentId}' FOR UPDATE", connection).ExecuteNonQueryAsync();
        return connection;
    }

    [Fact]
    public async Task An_interrupted_creation_leaves_its_credential_claimed_and_the_same_retry_completes_with_that_one_credential()
    {
        await ClearClaimsAsync();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var agent = scenario.Agent.AgentId;
        var locked = await LockAgentAsync(agent);
        using (var abort = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Body(agent),
                headers: Key("crash-1"), cancellationToken: abort.Token));
        }
        await Task.Delay(500);
        Assert.Equal(1, await SecretsAsync(agent));
        Assert.Equal(1, await ClaimsAsync());
        await using (var context = fixture.CreatePlatformContext()) Assert.Equal(0, await context.BackupJobs.CountAsync(job => job.IdempotencyKey == "crash-1"));

        await new NpgsqlCommand("ROLLBACK", locked).ExecuteNonQueryAsync();
        await locked.DisposeAsync();
        using var retry = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Body(agent), headers: Key("crash-1"));
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(1, await SecretsAsync(agent));
        await using var check = fixture.CreatePlatformContext();
        var job = await check.BackupJobs.AsNoTracking().SingleAsync(row => row.IdempotencyKey == "crash-1");
        Assert.True(await scenario.World.Factory.Services.GetRequiredService<ISecretStore>().ExistsAsync(new SecretReference(job.Configuration.DatabaseCredentialReference!), default));
    }

    [Fact]
    public async Task A_creation_nobody_retries_loses_its_credential_to_the_sweep_after_the_grace_period_and_a_used_credential_never_does()
    {
        await ClearClaimsAsync();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var agent = scenario.Agent.AgentId;
        var locked = await LockAgentAsync(agent);
        using (var abort = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Body(agent), headers: Key("orphan"), cancellationToken: abort.Token));
        await Task.Delay(500);
        await new NpgsqlCommand("ROLLBACK", locked).ExecuteNonQueryAsync();
        await locked.DisposeAsync();
        using var used = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Body(agent), headers: Key("used"));
        Assert.Equal(HttpStatusCode.Created, used.StatusCode);
        Assert.Equal(2, await SecretsAsync(agent));

        var sweep = scenario.World.Factory.Services.GetRequiredService<JobCredentialSweepWorker>();
        Assert.Equal(0, await sweep.SweepAsync(default));
        scenario.Clock.Advance(JobCredentialSweepWorker.Grace + TimeSpan.FromMinutes(1));
        Assert.Equal(1, await sweep.SweepAsync(default));
        Assert.Equal(1, await SecretsAsync(agent));
        Assert.Equal(0, await ClaimsAsync());
        await using var context = fixture.CreatePlatformContext();
        var job = await context.BackupJobs.AsNoTracking().SingleAsync(row => row.IdempotencyKey == "used");
        Assert.True(await scenario.World.Factory.Services.GetRequiredService<ISecretStore>().ExistsAsync(new SecretReference(job.Configuration.DatabaseCredentialReference!), default));
    }

    [Fact]
    public async Task A_retry_that_arrives_while_the_sweep_holds_a_stale_claim_waits_for_the_removal_then_rewrites_the_credential_and_the_job_resolves_it()
    {
        await ClearClaimsAsync();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var services = scenario.World.Factory.Services;
        var agent = scenario.Agent.AgentId;
        var locked = await LockAgentAsync(agent);
        using (var abort = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Body(agent), headers: Key("race"), cancellationToken: abort.Token));
        await Task.Delay(500);
        await new NpgsqlCommand("ROLLBACK", locked).ExecuteNonQueryAsync();
        await locked.DisposeAsync();
        Assert.Equal(1, await ClaimsAsync());
        scenario.Clock.Advance(JobCredentialSweepWorker.Grace + TimeSpan.FromMinutes(1));

        var claims = services.GetRequiredService<IJobCredentialClaims>();
        var vault = services.GetRequiredService<DatabaseCredentialVault>();
        var selected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sweep = Task.Run(() => claims.SweepStaleAsync(scenario.Clock.GetUtcNow() - JobCredentialSweepWorker.Grace, 10, async (reference, token) =>
        {
            selected.SetResult();
            await gate.Task;
            await vault.DeleteStoredAsync(reference, token);
        }, default));
        await selected.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var retry = Task.Run(() => scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Body(agent), headers: Key("race")));
        await Task.WhenAny(retry, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.False(retry.IsCompleted, "the retry overtook the sweep's lock on the claim");

        gate.SetResult();
        Assert.Equal(1, await sweep);
        using var response = await retry.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await using var context = fixture.CreatePlatformContext();
        var job = await context.BackupJobs.AsNoTracking().SingleAsync(row => row.IdempotencyKey == "race");
        var resolved = await vault.ResolveAsync(agent, job.Configuration.DatabaseCredentialReference, default);
        Assert.Equal(("sa", Password), (resolved!.UserName, resolved.Password));
        Assert.Equal(1, await SecretsAsync(agent));

        scenario.Clock.Advance(JobCredentialSweepWorker.Grace + TimeSpan.FromMinutes(1));
        Assert.Equal(0, await services.GetRequiredService<JobCredentialSweepWorker>().SweepAsync(default));
        Assert.Equal(0, await ClaimsAsync());
        Assert.NotNull(await vault.ResolveAsync(agent, job.Configuration.DatabaseCredentialReference, default));
    }

    [Fact]
    public async Task A_login_stored_for_a_restore_form_is_swept_when_no_restore_names_it_and_kept_when_one_does()
    {
        await ClearClaimsAsync();
        await using var scenario = await RestoreApiScenario.CreateAsync(fixture);
        var accepted = await scenario.AcceptBackupAsync();
        var agent = scenario.Agent.AgentId;
        async Task<string> StoreAsync(string user)
        {
            using var response = await scenario.Admin.SendAsync(HttpMethod.Post, $"{scenario.Root}/agents/{agent}/database-logins", new { userName = user, password = Password });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return AgentWorld.ReadJson(response).GetProperty("reference").GetString()!;
        }
        var abandoned = await StoreAsync("abandoned");
        var used = await StoreAsync("used");
        await scenario.StartAsync(accepted.ArtifactId, RestoreApiScenario.Body(agent, target: new { host = "sql-target", port = 1433, integratedSecurity = false, databaseCredentialReference = used, encrypt = true, trustServerCertificate = false }));
        Assert.Equal(2, await ClaimsAsync());

        scenario.Clock.Advance(JobCredentialSweepWorker.Grace + TimeSpan.FromMinutes(1));
        Assert.Equal(1, await scenario.World.Factory.Services.GetRequiredService<JobCredentialSweepWorker>().SweepAsync(default));

        var secrets = scenario.World.Factory.Services.GetRequiredService<ISecretStore>();
        Assert.False(await secrets.ExistsAsync(new SecretReference(abandoned), default));
        Assert.True(await secrets.ExistsAsync(new SecretReference(used), default));
    }

    [Fact]
    public async Task The_fingerprint_key_is_created_once_and_every_node_and_restart_gets_the_same_bytes()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var services = scenario.World.Factory.Services;
        var secrets = services.GetRequiredService<ISecretStore>();
        var options = services.GetRequiredService<DbContextOptions<PlatformDbContext>>();
        var nodes = Enumerable.Range(0, 6).Select(_ => new IdempotencyFingerprintKey(secrets, options)).ToArray();
        var keys = await Task.WhenAll(nodes.Select(async node => Convert.ToHexString(await node.GetAsync(default))));
        Assert.Single(keys.Distinct());
        Assert.Equal(64, keys[0].Length);
        var restarted = await new IdempotencyFingerprintKey(secrets, options).GetAsync(default);
        Assert.Equal(keys[0], Convert.ToHexString(restarted));
        await using var context = fixture.CreatePlatformContext();
        Assert.Equal(1, await context.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from platform_secrets where \"Name\" = {IdempotencyFingerprintKey.SecretName}").SingleAsync());
    }

    private static object Referencing(Guid agentId, string reference) => new
    {
        name = "Lifecycle", agentId,
        configuration = new BackupExecutionConfiguration
        {
            Database = "master", Host = "sql-server", IntegratedSecurity = false, DatabaseCredentialReference = reference, Destinations = BackupTestDestinations.LocalBackend,
            EncryptionPolicy = "Off"
        }
    };

    private static async Task<string> StoreLoginAsync(BackupApiScenario scenario)
    {
        using var response = await scenario.Admin.SendAsync(HttpMethod.Post, $"{scenario.Root}/agents/{scenario.Agent.AgentId}/database-logins", new { userName = "sa", password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response).GetProperty("reference").GetString()!;
    }

    private static async Task AssertLoginExpiredAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("login_expired", AgentWorld.ReadJson(response).GetProperty("code").GetString());
    }

    private static Task<int> SweepAfterGraceAsync(BackupApiScenario scenario)
    {
        scenario.Clock.Advance(JobCredentialSweepWorker.Grace + TimeSpan.FromMinutes(1));
        return scenario.World.Factory.Services.GetRequiredService<JobCredentialSweepWorker>().SweepAsync(default);
    }

    [Fact]
    public async Task A_job_saved_after_its_login_was_swept_is_refused_and_asks_for_the_login_again()
    {
        await ClearClaimsAsync();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var reference = await StoreLoginAsync(scenario);
        Assert.Equal(1, await SweepAfterGraceAsync(scenario));

        using var response = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Referencing(scenario.Agent.AgentId, reference), headers: Key("late"));

        await AssertLoginExpiredAsync(response);
        await using var context = fixture.CreatePlatformContext();
        Assert.Equal(0, await context.BackupJobs.CountAsync(job => job.IdempotencyKey == "late"));
    }

    [Fact]
    public async Task A_save_that_meets_the_sweep_waits_for_it_and_is_refused_once_the_login_is_gone()
    {
        await ClearClaimsAsync();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var services = scenario.World.Factory.Services;
        var reference = await StoreLoginAsync(scenario);
        scenario.Clock.Advance(JobCredentialSweepWorker.Grace + TimeSpan.FromMinutes(1));
        var vault = services.GetRequiredService<DatabaseCredentialVault>();
        var selected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sweep = Task.Run(() => services.GetRequiredService<IJobCredentialClaims>().SweepStaleAsync(scenario.Clock.GetUtcNow() - JobCredentialSweepWorker.Grace, 10, async (stale, token) =>
        {
            selected.SetResult();
            await gate.Task;
            await vault.DeleteStoredAsync(stale, token);
        }, default));
        await selected.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var save = Task.Run(() => scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Referencing(scenario.Agent.AgentId, reference), headers: Key("meet")));
        await Task.WhenAny(save, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.False(save.IsCompleted, "the save overtook the sweep's lock on the claim");
        gate.SetResult();
        Assert.Equal(1, await sweep);

        using var response = await save.WaitAsync(TimeSpan.FromSeconds(60));
        await AssertLoginExpiredAsync(response);
    }

    [Fact]
    public async Task A_replaced_login_stays_while_a_run_that_has_not_ended_uses_it()
    {
        await ClearClaimsAsync();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var agent = scenario.Agent.AgentId;
        var first = await StoreLoginAsync(scenario);
        using var created = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + "/backup-jobs", Referencing(agent, first), headers: Key("run"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var runId = await scenario.StartRunAsync(jobId);
        using var updated = await scenario.Admin.SendAsync(HttpMethod.Put, $"{scenario.Root}/backup-jobs/{jobId}", Body(agent));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var secrets = scenario.World.Factory.Services.GetRequiredService<ISecretStore>();

        await SweepAfterGraceAsync(scenario);
        Assert.True(await secrets.ExistsAsync(new SecretReference(first), default));

        using var cancel = await scenario.CancelRawAsync(runId);
        Assert.True(cancel.IsSuccessStatusCode);
        await SweepAfterGraceAsync(scenario);
        Assert.False(await secrets.ExistsAsync(new SecretReference(first), default));
        Assert.Equal(1, await SecretsAsync(agent));
    }
}

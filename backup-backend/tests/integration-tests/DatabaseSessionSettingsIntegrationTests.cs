using System.Data.Common;
using System.Net;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

namespace BackupPlatform.IntegrationTests;

public sealed class DatabaseSessionSettingsIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() =>
        await fixture.ExecuteAsync("""
            DROP TRIGGER IF EXISTS session_probe ON tenants;
            DROP TRIGGER IF EXISTS session_probe ON audit_events;
            DROP TRIGGER IF EXISTS session_probe ON backup_jobs;
            DROP TRIGGER IF EXISTS session_probe ON agent_connectivity;
            DROP TRIGGER IF EXISTS session_probe ON agent_logs;
            DROP TRIGGER IF EXISTS session_probe ON agent_capabilities;
            DROP TABLE IF EXISTS session_probe;
            DROP TABLE IF EXISTS session_policy_probe;
            """);

    public enum Ending { Commit, Rollback, Cancel }

    private const string Observed =
        "COALESCE(current_setting('app.tenant_id', true), '') || '|' || COALESCE(current_setting('app.platform_operation', true), '')";

    private const string Nothing = "|";

    private DbContextOptions<PlatformDbContext> SingleConnectionOptions(out string connectionString)
    {
        connectionString = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            MaxPoolSize = 1,
            NoResetOnClose = true,
            ApplicationName = $"session-settings-{Guid.NewGuid():N}"
        }.ConnectionString;
        return new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connectionString).Options;
    }

    private static PlatformDbContext Tenant(DbContextOptions<PlatformDbContext> options, TenantId? tenant) =>
        new(options, new MutableTenantContext(tenant));

    private static Task<string> SettingsAsync(PlatformDbContext context, CancellationToken cancellationToken = default) =>
        context.Database.SqlQueryRaw<string>($"SELECT {Observed} AS \"Value\"").SingleAsync(cancellationToken);

    private static string Of(TenantId tenant) => $"{tenant.Value:D}|";

    private static async Task<(string Settings, int Backend)> DirectAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT {Observed}, pg_backend_pid()", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.GetInt32(1));
    }

    private Task CreateProbeAsync() => fixture.ExecuteAsync($"""
        CREATE TABLE IF NOT EXISTS session_probe (source text NOT NULL, settings text NOT NULL);
        GRANT SELECT, INSERT, UPDATE, DELETE ON session_probe TO {PostgreSqlFixture.RuntimeRole};
        CREATE OR REPLACE FUNCTION record_session_settings() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            INSERT INTO session_probe (source, settings) VALUES (TG_TABLE_NAME, {Observed});
            RETURN NULL;
        END $$;
        """);

    private Task ProbeAsync(string table) => fixture.ExecuteAsync($"""
        DROP TRIGGER IF EXISTS session_probe ON {table};
        CREATE TRIGGER session_probe AFTER INSERT OR UPDATE ON {table} FOR EACH ROW EXECUTE FUNCTION record_session_settings();
        """);

    private async Task<string[]> ProbedAsync(string source)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("DELETE FROM session_probe WHERE source = @source RETURNING settings", connection);
        command.Parameters.AddWithValue("source", source);
        await using var reader = await command.ExecuteReaderAsync();
        var observed = new List<string>();
        while (await reader.ReadAsync()) observed.Add(reader.GetString(0));
        return observed.Distinct().ToArray();
    }

    [Fact]
    public async Task EveryCommandCarriesTheScopeOfItsContextAndLeavesNothingBehind()
    {
        var options = SingleConnectionOptions(out var connectionString);
        var tenant = TenantId.New();

        await using (var context = Tenant(options, tenant)) Assert.Equal(Of(tenant), await SettingsAsync(context));
        Assert.Equal(Nothing, (await DirectAsync(connectionString)).Settings);
        await using (var context = PlatformOperationsDbContext.Create(options)) Assert.Equal("|on", await SettingsAsync(context));
        Assert.Equal(Nothing, (await DirectAsync(connectionString)).Settings);
        await using (var context = Tenant(options, tenant)) Assert.Equal(Of(tenant), await SettingsAsync(context));
        await using (var context = Tenant(options, null)) Assert.Equal(Nothing, await SettingsAsync(context));
    }

    private const string UserObserved =
        "COALESCE(current_setting('app.tenant_id', true), '') || '|' || COALESCE(current_setting('app.platform_operation', true), '') || '|' || COALESCE(current_setting('app.user_id', true), '')";

    private static Task<string> UserSettingsAsync(PlatformDbContext context, CancellationToken cancellationToken = default) =>
        context.Database.SqlQueryRaw<string>($"SELECT {UserObserved} AS \"Value\"").SingleAsync(cancellationToken);

    private static async Task<string> DirectUserSettingAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT COALESCE(current_setting('app.user_id', true), '')", connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task AUserScopeSetsTheUserAloneAndAReusedConnectionLeavesNothingBehind()
    {
        var options = SingleConnectionOptions(out var connectionString);
        var userA = UserId.New();
        var userB = UserId.New();
        var backend = (await DirectAsync(connectionString)).Backend;

        await using (var context = PlatformOperationsDbContext.CreateForUser(options, userA))
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.Equal($"||{userA.Value:D}", await UserSettingsAsync(context));
            await transaction.CommitAsync();
        }
        Assert.Equal((Nothing, backend), await DirectAsync(connectionString));
        Assert.Equal(string.Empty, await DirectUserSettingAsync(connectionString));

        await using (var context = PlatformOperationsDbContext.CreateForUser(options, userB))
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.Equal($"||{userB.Value:D}", await UserSettingsAsync(context));
        }
        Assert.Equal((Nothing, backend), await DirectAsync(connectionString));
        Assert.Equal(string.Empty, await DirectUserSettingAsync(connectionString));
    }

    [Theory]
    [InlineData(Ending.Commit, false)]
    [InlineData(Ending.Rollback, false)]
    [InlineData(Ending.Cancel, false)]
    [InlineData(Ending.Commit, true)]
    [InlineData(Ending.Rollback, true)]
    [InlineData(Ending.Cancel, true)]
    public async Task AReusedPhysicalConnectionKeepsNoSettingAfterATransaction(Ending ending, bool platform)
    {
        var options = SingleConnectionOptions(out var connectionString);
        var tenantA = TenantId.New();
        var tenantB = TenantId.New();
        var backend = (await DirectAsync(connectionString)).Backend;

        await using (var context = platform ? PlatformOperationsDbContext.Create(options) : Tenant(options, tenantA))
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.Equal(platform ? "|on" : Of(tenantA), await SettingsAsync(context));
            switch (ending)
            {
                case Ending.Commit: await transaction.CommitAsync(); break;
                case Ending.Rollback: await transaction.RollbackAsync(); break;
                default:
                    using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                            context.Database.ExecuteSqlRawAsync("SELECT pg_sleep(30)", cancellation.Token));
                    break;
            }
        }

        Assert.Equal((Nothing, backend), await DirectAsync(connectionString));
        await using (var context = Tenant(options, tenantB))
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.Equal(Of(tenantB), await SettingsAsync(context));
        }
        Assert.Equal((Nothing, backend), await DirectAsync(connectionString));
    }

    [Fact]
    public async Task ACancelledCommandOutsideATransactionLeavesNothingBehind()
    {
        var options = SingleConnectionOptions(out var connectionString);
        var backend = (await DirectAsync(connectionString)).Backend;
        await using (var context = PlatformOperationsDbContext.Create(options))
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                context.Database.ExecuteSqlRawAsync("SELECT pg_sleep(30)", cancellation.Token));
        }

        Assert.Equal((Nothing, backend), await DirectAsync(connectionString));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQueryThatFailsOrIsCancelledOutsideATransactionReleasesItsReader(bool cancel)
    {
        var options = SingleConnectionOptions(out var connectionString);
        var tenant = TenantId.New();
        var backend = (await DirectAsync(connectionString)).Backend;
        await using (var context = Tenant(options, tenant))
        {
            await context.Database.OpenConnectionAsync();
            using var cancellation = new CancellationTokenSource(cancel ? TimeSpan.FromMilliseconds(100) : Timeout.InfiniteTimeSpan);
            var query = context.Database.SqlQueryRaw<string>(cancel
                ? "SELECT pg_sleep(30)::text AS \"Value\""
                : "SELECT (1 / floor(random() * 0))::text AS \"Value\"");
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.ToListAsync(cancellation.Token));
            else await Assert.ThrowsAsync<PostgresException>(() => query.ToListAsync());
            Assert.Equal(Of(tenant), await SettingsAsync(context));
            await context.Database.CloseConnectionAsync();
        }

        Assert.Equal((Nothing, backend), await DirectAsync(connectionString));
    }

    [Fact]
    public async Task ACancellationWhileATransactionStartsReleasesItsConnection()
    {
        var options = SingleConnectionOptions(out var connectionString);
        using var cancellation = new CancellationTokenSource();
        var cancelling = new DbContextOptionsBuilder<PlatformDbContext>(options).AddInterceptors(new CancelOnTransactionStart(cancellation)).Options;
        var backend = (await DirectAsync(connectionString)).Backend;
        await using (var context = Tenant(cancelling, TenantId.New()))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.Database.BeginTransactionAsync(cancellation.Token));
            Assert.Null(context.Database.CurrentTransaction);
        }

        Assert.Equal((Nothing, backend), await DirectAsync(connectionString));
    }

    private sealed class CancelOnTransactionStart(CancellationTokenSource cancellation) : DbTransactionInterceptor
    {
        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task ARetryAfterAFailedTransactionSetsTheScopeAgainOnTheSameConnection()
    {
        var options = SingleConnectionOptions(out var connectionString);
        var tenant = TenantId.New();
        var backend = (await DirectAsync(connectionString)).Backend;
        await using var context = Tenant(options, tenant);
        await context.Database.OpenConnectionAsync();

        await using (await context.Database.BeginTransactionAsync())
            await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("SELECT 1 / 0"));
        await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("SELECT 1 / 0"));
        await using (var retry = await context.Database.BeginTransactionAsync())
        {
            Assert.Equal(Of(tenant), await SettingsAsync(context));
            await retry.CommitAsync();
        }
        Assert.Equal(Of(tenant), await SettingsAsync(context));
        await context.Database.CloseConnectionAsync();

        Assert.Equal((Nothing, backend), await DirectAsync(connectionString));
    }

    [Fact]
    public async Task ConcurrentTenantsOnASmallPoolOnlyEverSeeTheirOwnIdentity()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { MaxPoolSize = 3, NoResetOnClose = true, ApplicationName = "session-settings-concurrency" }.ConnectionString;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connectionString).Options;

        await Task.WhenAll(Enumerable.Range(0, 60).Select(async index =>
        {
            var tenant = TenantId.New();
            await using var context = index % 5 == 0 ? PlatformOperationsDbContext.Create(options) : Tenant(options, tenant);
            var expected = index % 5 == 0 ? "|on" : Of(tenant);
            Assert.Equal(expected, await SettingsAsync(context));
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.Equal(expected, await SettingsAsync(context));
            await (index % 2 == 0 ? transaction.CommitAsync() : transaction.RollbackAsync());
        }));
    }

    [Fact]
    public async Task WritesOutsideAnExplicitTransactionRunWithTheScopeOfTheirContext()
    {
        await CreateProbeAsync();
        await ProbeAsync("tenants");
        var tenant = new Tenant(TenantId.New(), "Probe " + Guid.NewGuid().ToString("N"));
        await using (var context = fixture.CreatePlatformContext())
        {
            context.Tenants.Add(tenant);
            Assert.Equal(1, await context.SaveChangesAsync());
        }
        Assert.Equal(["|on"], await ProbedAsync("tenants"));

        await using (var context = fixture.CreatePlatformContext())
        {
            Assert.Equal(1, await context.Tenants.Where(item => item.Id == tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Name, "Probe " + Guid.NewGuid().ToString("N"))));
        }
        Assert.Equal(["|on"], await ProbedAsync("tenants"));

        await using (var context = fixture.CreateContext(tenant.Id))
        {
            Assert.Equal(1, await context.Database.ExecuteSqlAsync($"UPDATE tenants SET \"Name\" = \"Name\" WHERE \"Id\" = {tenant.Id.Value}"));
        }
        Assert.Equal([Of(tenant.Id)], await ProbedAsync("tenants"));
    }

    [Fact]
    public async Task ThePlatformCompanionRunsWithTheTenantIdentityAndNeverWithTheBypass()
    {
        await CreateProbeAsync();
        await ProbeAsync("audit_events");
        var tenant = new Tenant(TenantId.New(), "Companion " + Guid.NewGuid().ToString("N"));
        await using (var seed = fixture.CreatePlatformContext())
        {
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();
        }

        await using (var context = fixture.CreateContext(tenant.Id))
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.Equal(Of(tenant.Id), await SettingsAsync(context.PlatformCompanion()));
            await transaction.CommitAsync();
        }

        await using (var context = fixture.CreateContext(tenant.Id))
        {
            context.RecordAudit(AuditEvent.Record(DateTimeOffset.UtcNow, UserId.New(), AuditActorKind.PlatformAdmin,
                "tenant.support_request", tenant.Id, "http_route", "probe", new Dictionary<string, object?>()));
            await context.SaveChangesAsync();
        }
        Assert.Equal([Of(tenant.Id)], await ProbedAsync("audit_events"));
    }

    [Fact]
    public async Task AMissingOrEmptySettingMatchesNoTenantAndGrantsNoPlatformAccess()
    {
        var options = SingleConnectionOptions(out var connectionString);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var probe = $"SELECT {DatabaseSessionSettings.TenantIdSql} IS NULL AND NOT {DatabaseSessionSettings.PlatformOperationSql}";

        async Task<object?> ScalarAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        Assert.Equal(true, await ScalarAsync(probe));
        await ScalarAsync("SELECT set_config('app.tenant_id', '', false), set_config('app.platform_operation', '', false)");
        Assert.Equal(true, await ScalarAsync(probe));
        await connection.CloseAsync();
        await connection.OpenAsync();
        await using (var context = Tenant(options, TenantId.New()))
        {
            context.Database.SetDbConnection(connection);
            await SettingsAsync(context);
        }
        Assert.Equal(true, await ScalarAsync(probe));
    }

    [Fact]
    public async Task APolicyOverTheSettingsIsolatesTenantsEvenWithoutAQueryFilter()
    {
        var tenantA = TenantId.New();
        var tenantB = TenantId.New();
        await fixture.ExecuteAsync($"""
            CREATE TABLE session_policy_probe (tenant_id uuid NOT NULL);
            GRANT SELECT, INSERT ON session_policy_probe TO {PostgreSqlFixture.RuntimeRole};
            INSERT INTO session_policy_probe VALUES ('{tenantA.Value}'), ('{tenantB.Value}');
            ALTER TABLE session_policy_probe ENABLE ROW LEVEL SECURITY;
            ALTER TABLE session_policy_probe FORCE ROW LEVEL SECURITY;
            CREATE POLICY isolation ON session_policy_probe
                USING (tenant_id = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql});
            """);
        static Task<Guid[]> VisibleAsync(PlatformDbContext context) =>
            context.Database.SqlQueryRaw<Guid>("SELECT tenant_id AS \"Value\" FROM session_policy_probe ORDER BY tenant_id").ToArrayAsync();

        await using (var context = fixture.CreateContext(tenantA)) Assert.Equal([tenantA.Value], await VisibleAsync(context));
        await using (var context = fixture.CreateContext(tenantB))
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            Assert.Equal([tenantB.Value], await VisibleAsync(context));
            await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlAsync($"INSERT INTO session_policy_probe VALUES ({tenantA.Value})"));
        }
        await using (var context = fixture.CreateContext((TenantId?)null)) Assert.Empty(await VisibleAsync(context));
        await using (var context = fixture.CreatePlatformContext()) Assert.Equal(2, (await VisibleAsync(context)).Length);
    }

    [Fact]
    public async Task AgentLogsWrittenAndReadOutsideEfPassTheProtectedPolicy()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var agent = scenario.Agent;
        var id = Guid.NewGuid();
        var entries = new[] { new { id, timestamp = DateTimeOffset.UtcNow, code = "agent.started", jobId = (Guid?)null, runId = (Guid?)null } };
        await CreateProbeAsync();
        await ProbeAsync("agent_logs");

        using (var accepted = await scenario.World.SendAgentAsync(HttpMethod.Post, "/api/agent/logs", agent.CredentialId, agent.Secret, body: entries))
            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.Equal([Of(new TenantId(agent.TenantId))], await ProbedAsync("agent_logs"));
        using var response = await scenario.Admin.GetAsync(scenario.Root + $"/agent-logs?agentId={agent.AgentId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, Assert.Single(AgentWorld.ReadJson(response).EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task CapabilityWritesUseTheVerifiedTenantAndNoPlatformBypass()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        await CreateProbeAsync();
        await ProbeAsync("agent_capabilities");
        var snapshot = AgentWorld.CapabilitySnapshot(AgentWorld.CapabilityReport("mssql.backup.full", "Supported"));

        using var response = await scenario.World.SyncCapabilitiesAsync(scenario.Agent, snapshot);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([Of(new TenantId(scenario.Agent.TenantId))], await ProbedAsync("agent_capabilities"));
    }

    [Fact]
    public async Task TheDatabaseReceivesTheTenantOfTheMembershipAndNothingTheClientSends()
    {
        var recorder = new CommandRecorder();
        await using var a = await BackupApiScenario.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<DbContextOptions<PlatformDbContext>>();
            services.AddSingleton(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(fixture.ConnectionString).AddInterceptors(recorder).Options);
        });
        await CreateProbeAsync();
        var b = await a.World.CreateTenantAsync();
        await ProbeAsync("backup_jobs");
        await ProbeAsync("agent_connectivity");

        var headers = new KeyValuePair<string, string>[]
        {
            new("Idempotency-Key", Guid.NewGuid().ToString("N")),
            new("app.tenant_id", b.Tenant.Id.Value.ToString()),
            new("app.platform_operation", "on")
        };
        using (var created = await a.Admin.SendAsync(HttpMethod.Post,
            $"{a.Root}/backup-jobs?app.tenant_id={b.Tenant.Id.Value}&app.platform_operation=on", BackupApiScenario.JobBody(a.Agent.AgentId), headers: headers))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }
        Assert.Equal([Of(a.Setup.Tenant.Id)], await ProbedAsync("backup_jobs"));
        Assert.Contains(recorder.Commands, command => command.Contains($"'app.tenant_id', '{a.Setup.Tenant.Id.Value:D}'", StringComparison.Ordinal));

        recorder.Commands.Clear();
        using (var foreign = await a.Admin.GetAsync(BackupApiScenario.RootOf(b) + "/backup-jobs"))
            Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.NotEmpty(recorder.Commands);
        Assert.DoesNotContain(recorder.Commands, command => command.Contains($"'app.tenant_id', '{b.Tenant.Id.Value:D}'", StringComparison.Ordinal));

        recorder.Commands.Clear();
        using (var heartbeat = await a.World.HeartbeatAsync(a.Agent)) Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        Assert.Equal(["|on"], await ProbedAsync("agent_connectivity"));
        Assert.DoesNotContain(recorder.Commands, command => command.Contains($"'app.tenant_id', '{a.Setup.Tenant.Id.Value:D}'", StringComparison.Ordinal));
    }

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public System.Collections.Concurrent.ConcurrentBag<string> Commands { get; } = [];

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}

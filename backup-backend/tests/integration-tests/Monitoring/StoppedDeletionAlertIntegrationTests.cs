using System.Data.Common;
using System.Diagnostics;
using BackupPlatform.Api.Monitoring;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Platform;
using BackupPlatform.UnitTests.Notifications.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BackupPlatform.IntegrationTests.Monitoring;

public sealed class StoppedDeletionAlertIntegrationTests
{
    private static async Task WithWorldAsync(Func<PlatformAlertWorld, Task> test)
    {
        var database = new PostgreSqlFixture();
        await database.InitializeAsync();
        try { await test(new PlatformAlertWorld(database)); }
        finally { await database.DisposeAsync(); }
    }

    private static async Task<Guid> SeedTenantAsync(PostgreSqlFixture database, string name)
    {
        await using var context = database.CreatePlatformContext();
        var tenant = new Tenant(TenantId.New(), name);
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();
        return tenant.Id.Value;
    }

    private static async Task<Guid> SeedStoppedReplicaAsync(PostgreSqlFixture database, Guid tenantId, DateTimeOffset now, string provider = "central")
    {
        await using var context = database.CreatePlatformContext();
        var tenant = new TenantId(tenantId);
        var checksum = new string('b', 64);
        var agent = new Agent(AgentId.New(), tenant, new AgentSoftware(AgentPlatform.Linux, new Version(1, 0), new AgentProtocolVersion(1, 0)));
        var job = new BackupJob(Guid.NewGuid(), tenant, "Database", agent.Id, BackupStoreHarness.Configuration(), now);
        var run = new BackupRun(Guid.NewGuid(), tenant, job.Id, agent.Id, job.Configuration, Guid.NewGuid().ToString("N"), now);
        run.QueueFirstAttempt(Guid.NewGuid(), now);
        var connection = new StorageConnection(Guid.NewGuid(), tenant, $"{provider} {Guid.NewGuid():N}"[..20], provider,
            StorageOwnership.PlatformManaged, StorageQuotaScopes.Managed, new Dictionary<string, string>(), false, now);
        var artifact = new BackupArtifact(Guid.NewGuid(), tenant, run.CurrentAttempt.Id, 1024, checksum, checksum, "sha256", now, "{}", "{}");
        var replica = new BackupReplica(Guid.NewGuid(), tenant, artifact.Id, provider, "default", $"scope/{Guid.NewGuid():N}.bak",
            1024, checksum, "sha256", "Verified", "ReadBack", now, now, BackupStorageExecutionLocation.Backend, storageConnectionId: connection.Id);
        Assert.True(replica.TakeForTeardown(now, BackupDeleteReason.TenantDeleted, TimeSpan.Zero));
        var lease = Guid.NewGuid();
        var attemptAt = now.AddSeconds(1);
        Assert.True(replica.BeginDelete(lease, "test", attemptAt, TimeSpan.FromMinutes(5)));
        Assert.True(replica.FailDelete(lease, attemptAt, BackupDeleteFailureCodes.IoError, null));
        context.Agents.Add(agent);
        context.BackupJobs.Add(job);
        context.BackupRuns.Add(run);
        context.StorageConnections.Add(connection);
        artifact.AddReplica(replica);
        context.BackupArtifacts.Add(artifact);
        await context.SaveChangesAsync();
        return replica.Id;
    }

    private static async Task ReopenAsync(PostgreSqlFixture database, Guid replicaId, DateTimeOffset now)
    {
        await using var context = database.CreatePlatformContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE backup_replicas SET "DeleteNextAttemptAt" = {now} WHERE "Id" = {replicaId}
            """);
    }

    private static async Task<FakeStatusSource> SourceAsync(PostgreSqlPlatformAdministrationStore store, DateTimeOffset now)
    {
        var counts = await store.CountStoppedDeletionsAsync(default);
        return new FakeStatusSource
        {
            Document = PlatformAlertWorld.Snapshot() with { GeneratedAt = now, StoppedDeletions = counts }
        };
    }

    private static string SubjectOf(string message) =>
        MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(message))).Subject ?? "";

    private static string BodyOf(string message) =>
        MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(message))).TextBody ?? "";

    [Fact]
    public async Task A_first_stopped_deletion_opens_one_message_and_repeated_sweeps_send_nothing()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var tenant = await SeedTenantAsync(world.Database, "Acme");
            await SeedStoppedReplicaAsync(world.Database, tenant, world.Clock.GetUtcNow());
            var store = new PostgreSqlPlatformAdministrationStore(world.Database.Options);
            var source = await SourceAsync(store, world.Clock.GetUtcNow());
            var service = world.Service(source);

            Assert.Equal(1, await service.SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-1", default));
            Assert.Single(smtp.Messages);
            Assert.Contains("silme", SubjectOf(smtp.Messages[0]), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("1 yedek kopyasının", BodyOf(smtp.Messages[0]));
            Assert.Contains("1 çalışma alanında", BodyOf(smtp.Messages[0]));
            Assert.Contains("Acme (1)", BodyOf(smtp.Messages[0]));
            var condition = Assert.Single(await world.ConditionsAsync());
            Assert.Equal("deletions:stopped", condition.Key);
            Assert.Equal(PlatformAlertKind.DeletionStopped, condition.Kind);
            Assert.Equal(PlatformAlertState.Active, condition.State);

            Assert.Equal(0, await service.SweepAsync(default));
            Assert.Equal(0, await world.Processor().ProcessAsync("owner-2", default));
            Assert.Single(smtp.Messages);
        });
    }

    [Fact]
    public async Task A_growing_count_sends_another_message_at_most_hourly()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var firstTenant = await SeedTenantAsync(world.Database, "Acme");
            var secondTenant = await SeedTenantAsync(world.Database, "Contoso");
            await SeedStoppedReplicaAsync(world.Database, firstTenant, world.Clock.GetUtcNow());
            var store = new PostgreSqlPlatformAdministrationStore(world.Database.Options);

            Assert.Equal(1, await world.Service(await SourceAsync(store, world.Clock.GetUtcNow())).SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-1", default));

            await SeedStoppedReplicaAsync(world.Database, secondTenant, world.Clock.GetUtcNow());
            Assert.Equal(0, await world.Service(await SourceAsync(store, world.Clock.GetUtcNow())).SweepAsync(default));

            world.Clock.Advance(TimeSpan.FromMinutes(59));
            Assert.Equal(0, await world.Service(await SourceAsync(store, world.Clock.GetUtcNow())).SweepAsync(default));

            world.Clock.Advance(TimeSpan.FromMinutes(2));
            Assert.Equal(1, await world.Service(await SourceAsync(store, world.Clock.GetUtcNow())).SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-2", default));
            Assert.Equal(2, smtp.Messages.Count);
            Assert.Contains("2 yedek kopyasının", BodyOf(smtp.Messages[1]));
            Assert.Contains("2 çalışma alanında", BodyOf(smtp.Messages[1]));
            Assert.Contains("Acme (1), Contoso (1)", BodyOf(smtp.Messages[1]));

            await SeedStoppedReplicaAsync(world.Database, secondTenant, world.Clock.GetUtcNow());
            Assert.Equal(0, await world.Service(await SourceAsync(store, world.Clock.GetUtcNow())).SweepAsync(default));
            Assert.Equal(2, smtp.Messages.Count);
        });
    }

    [Fact]
    public async Task Closing_at_zero_sends_one_recovery()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var tenant = await SeedTenantAsync(world.Database, "Acme");
            var replica = await SeedStoppedReplicaAsync(world.Database, tenant, world.Clock.GetUtcNow());
            var store = new PostgreSqlPlatformAdministrationStore(world.Database.Options);
            var source = await SourceAsync(store, world.Clock.GetUtcNow());

            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-1", default));

            await ReopenAsync(world.Database, replica, world.Clock.GetUtcNow());
            source = await SourceAsync(store, world.Clock.GetUtcNow());
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-2", default));
            Assert.Equal(2, smtp.Messages.Count);
            Assert.Contains("yeniden çalışıyor", SubjectOf(smtp.Messages[1]), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(PlatformAlertState.Resolved, Assert.Single(await world.ConditionsAsync()).State);

            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Equal(2, smtp.Messages.Count);
        });
    }

    [Fact]
    public async Task All_customers_are_counted_in_one_query_with_10_000_stopped_copies()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            var firstTenant = await SeedTenantAsync(world.Database, "Acme");
            var secondTenant = await SeedTenantAsync(world.Database, "Contoso");
            var now = world.Clock.GetUtcNow();
            var firstTemplate = await SeedStoppedReplicaAsync(world.Database, firstTenant, now);
            var secondTemplate = await SeedStoppedReplicaAsync(world.Database, secondTenant, now);
            var sql = new List<string>();
            var options = new DbContextOptionsBuilder<PlatformDbContext>(world.Database.Options)
                .AddInterceptors(new SqlRecorder(sql)).Options;
            var store = new PostgreSqlPlatformAdministrationStore(options);

            await using (var context = world.Database.CreatePlatformContext())
            {
                foreach (var template in new[] { firstTemplate, secondTemplate })
                {
                    await context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO backup_replicas (
                            "Id", "TenantId", "ArtifactId", "StorageProvider", "StorageTarget", "ExecutionLocation", "OwningAgentId",
                            "StorageConnectionId", "Key", "SizeBytes", "Checksum", "ChecksumAlgorithm", "VerificationState", "VerificationMethod",
                            "CreatedAt", "VerifiedAt", "Status", "DeleteRequestedAt", "DeleteReason", "DeleteAfter", "DeleteAttempts",
                            "DeleteFailureCode", "LastDeleteAttemptAt")
                        SELECT gen_random_uuid(), r."TenantId", r."ArtifactId", r."StorageProvider", r."StorageTarget", r."ExecutionLocation", r."OwningAgentId",
                            r."StorageConnectionId", r."Key" || '-' || g, r."SizeBytes", r."Checksum", r."ChecksumAlgorithm", 'Unverified', r."VerificationMethod",
                            r."CreatedAt", NULL, r."Status", r."DeleteRequestedAt", r."DeleteReason", r."DeleteAfter", r."DeleteAttempts",
                            r."DeleteFailureCode", r."LastDeleteAttemptAt"
                        FROM backup_replicas r CROSS JOIN generate_series(1, 4999) g
                        WHERE r."Id" = {template}
                        """);
                }
            }

            sql.Clear();
            var watch = Stopwatch.StartNew();
            var counts = await store.CountStoppedDeletionsAsync(default);
            watch.Stop();
            Assert.Equal(10_000, counts.Copies);
            Assert.Equal(2, counts.Tenants);
            Assert.Equal(2, counts.Customers.Count);
            var replicaQueries = sql.Where(statement => statement.Contains("backup_replicas", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Single(replicaQueries);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"10,000 stopped copies took {watch.Elapsed}");

            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot() with { StoppedDeletions = counts } };
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-1", default));
            Assert.Contains("10000 yedek kopyasının", BodyOf(smtp.Messages[0]));
            Assert.Contains("2 çalışma alanında", BodyOf(smtp.Messages[0]));
            Assert.Contains("Acme (5000), Contoso (5000)", BodyOf(smtp.Messages[0]));
        });
    }

    [Fact]
    public async Task Names_three_customers_and_counts_the_rest_in_one_query()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var now = world.Clock.GetUtcNow();
            var acme = await SeedTenantAsync(world.Database, "Acme");
            var contoso = await SeedTenantAsync(world.Database, "Contoso");
            var globex = await SeedTenantAsync(world.Database, "Globex");
            var initech = await SeedTenantAsync(world.Database, "Initech");
            await SeedStoppedReplicaAsync(world.Database, acme, now);
            await SeedStoppedReplicaAsync(world.Database, contoso, now);
            await SeedStoppedReplicaAsync(world.Database, contoso, now);
            await SeedStoppedReplicaAsync(world.Database, globex, now);
            await SeedStoppedReplicaAsync(world.Database, globex, now);
            await SeedStoppedReplicaAsync(world.Database, globex, now);
            await SeedStoppedReplicaAsync(world.Database, initech, now);

            var sql = new List<string>();
            var options = new DbContextOptionsBuilder<PlatformDbContext>(world.Database.Options)
                .AddInterceptors(new SqlRecorder(sql)).Options;
            var store = new PostgreSqlPlatformAdministrationStore(options);
            var counts = await store.CountStoppedDeletionsAsync(default);
            Assert.Equal(7, counts.Copies);
            Assert.Equal(4, counts.Tenants);
            Assert.Equal(7, counts.Retryable);
            Assert.Equal([
                new StoppedDeletionCustomer(globex, "Globex", 3),
                new StoppedDeletionCustomer(contoso, "Contoso", 2),
                new StoppedDeletionCustomer(acme, "Acme", 1)
            ], counts.Customers.ToList());
            Assert.Single(sql, statement => statement.Contains("backup_replicas", StringComparison.OrdinalIgnoreCase));

            var clean = await SeedTenantAsync(world.Database, "Clean");
            var filtered = await store.ListTenantsAsync(new BackupPlatform.Application.Lists.ListQuery(1, 20),
                new PlatformTenantFilter(StoppedDeletions: true), default);
            Assert.Equal(4, filtered.TotalCount);
            Assert.DoesNotContain(filtered.Items, item => item.TenantId.Value == clean);

            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot() with { StoppedDeletions = counts } };
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-1", default));
            Assert.Contains("4 çalışma alanında 7 yedek kopyasının silinmesi durdu: Globex (3), Contoso (2), Acme (1) ve 1 çalışma alanı daha.", BodyOf(smtp.Messages[0]));
        });
    }

    private sealed class SqlRecorder(List<string> sql) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            sql.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}

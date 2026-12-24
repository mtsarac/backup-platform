using System.Net;
using System.Text.Json;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Contracts.Discovery;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class TenantWorkflowRowLevelSecurityIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string ScansPath = "/api/agent/discovery/scans";

    [Fact]
    public async Task ACompleteTenantWorkflowPassesUnderRowLevelSecurity()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var tenantA = scenario.Setup;
        var tenantB = await scenario.World.CreateTenantAsync();
        var root = $"/api/tenants/{tenantA.Tenant.Id.Value}";
        var member = await scenario.World.SeedUserAsync();
        await scenario.World.GrantAsync(tenantA.Tenant, member);
        var memberSession = await scenario.World.SignInAsync(member);

        using (var tenants = await memberSession.GetAsync("/api/me/tenants"))
            Assert.Equal(tenantA.Tenant.Id.Value, Assert.Single(AgentWorld.ReadJson(tenants).EnumerateArray()).GetProperty("tenantId").GetGuid());
        using (var own = await memberSession.GetAsync($"{root}/context"))
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        using (var foreign = await memberSession.GetAsync($"/api/tenants/{tenantB.Tenant.Id.Value}/context"))
            Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);

        Guid channelId;
        using (var channel = await memberSession.SendAsync(HttpMethod.Post, $"{root}/notifications/channels", new { kind = "webhook", name = "Workflow", target = "https://hooks.example.com/services/T000/B000/PATHTOKEN" }))
        {
            Assert.Equal(HttpStatusCode.Created, channel.StatusCode);
            channelId = AgentWorld.ReadJson(channel).GetProperty("id").GetGuid();
        }
        using (var tested = await memberSession.SendAsync(HttpMethod.Post, $"{root}/notifications/channels/{channelId}/test"))
            Assert.Equal(HttpStatusCode.Accepted, tested.StatusCode);
        using (var storage = await memberSession.SendAsync(HttpMethod.Post, $"{root}/storage-connections", new
        {
            providerType = "s3",
            name = "Workflow storage",
            configuration = new { endpoint = "https://objects.example", bucket = "workflow", region = "us-east-1", site = "remote" },
            secret = new { accessKey = "workflow-access", secretKey = "workflow-secret" }
        }))
            Assert.Equal(HttpStatusCode.Created, storage.StatusCode);

        var discoveryAgent = await scenario.World.EnrollAsync(tenantA);
        using (var scan = await scenario.World.SyncCapabilitiesAsync(discoveryAgent, AgentWorld.CapabilitySnapshot(AgentWorld.CapabilityReport(DiscoveryProtocol.Capability))))
            Assert.Equal(HttpStatusCode.OK, scan.StatusCode);
        using (var heartbeat = await scenario.World.HeartbeatAsync(discoveryAgent))
            Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        using (var claim = await scenario.World.SendAgentAsync(HttpMethod.Post, ScansPath, discoveryAgent.CredentialId, discoveryAgent.Secret))
        {
            Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
            var plan = AgentWorld.ReadJson(claim);
            using var report = await scenario.World.SendAgentAsync(HttpMethod.Put, $"{ScansPath}/{plan.GetProperty("scanId").GetGuid()}",
                discoveryAgent.CredentialId, discoveryAgent.Secret, body: SqlServerReport());
            Assert.Equal(HttpStatusCode.NoContent, report.StatusCode);
        }
        using (var instances = await memberSession.GetAsync($"{root}/discovery/instances"))
        {
            Assert.Equal(HttpStatusCode.OK, instances.StatusCode);
            Assert.Single(AgentWorld.ReadJson(instances).GetProperty("items").EnumerateArray());
        }

        var platformAccount = await scenario.World.SeedUserAsync(platformAdmin: true);
        var platform = await scenario.World.SignInAsync(platformAccount);
        using (var create = await scenario.CreateJobRawAsync(BackupApiScenario.JobBody(scenario.Agent.AgentId), platform))
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        await using var database = fixture.CreatePlatformContext();
        Assert.NotEmpty(await database.NotificationEvents.Where(row => row.TenantId == tenantA.Tenant.Id).ToListAsync());
        Assert.Contains(await database.AuditEvents.Where(row => row.ActorUserId == platformAccount.UserId && row.TenantId == tenantA.Tenant.Id && row.Action == "tenant.support_request").ToListAsync(),
            row => row.TargetId.EndsWith("/backup-jobs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheInboxStaysRecipientLimitedAndKeepsPlatformWideEvents()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var tenant = scenario.Setup.Tenant;
        var first = await scenario.World.SeedUserAsync();
        var second = await scenario.World.SeedUserAsync();
        await scenario.World.GrantAsync(tenant, first);
        await scenario.World.GrantAsync(tenant, second);
        var firstSession = await scenario.World.SignInAsync(first);
        var secondSession = await scenario.World.SignInAsync(second);

        var tenantEvent = Guid.NewGuid();
        var globalEvent = Guid.NewGuid();
        var firstNotification = Guid.NewGuid();
        var secondNotification = Guid.NewGuid();
        var globalNotification = Guid.NewGuid();
        await fixture.ExecuteAsync($$"""
            INSERT INTO public."notification_events" ("Id", "TenantId", "Type", "Phase", "Severity", "SubjectKind", "SubjectName", "FactsJson", "DedupKey", "OccurredAt", "CreatedAt") VALUES
              ('{{tenantEvent}}', '{{tenant.Id.Value}}', 'backup_failed', 'Raised', 'Warning', 'backup', 'tenant event', '{}', 'inbox-tenant-{{tenantEvent:N}}', now(), now()),
              ('{{globalEvent}}', NULL, 'security_alert', 'Raised', 'Warning', 'user', 'global event', '{}', 'inbox-global-{{globalEvent:N}}', now(), now());
            INSERT INTO public."user_notifications" ("Id", "EventId", "UserId", "TenantId") VALUES
              ('{{firstNotification}}', '{{tenantEvent}}', '{{first.UserId.Value}}', '{{tenant.Id.Value}}'),
              ('{{secondNotification}}', '{{tenantEvent}}', '{{second.UserId.Value}}', '{{tenant.Id.Value}}'),
              ('{{globalNotification}}', '{{globalEvent}}', '{{first.UserId.Value}}', NULL);
            """);

        using (var inbox = await firstSession.GetAsync("/api/notifications/in-app"))
        {
            var ids = AgentWorld.ReadJson(inbox).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToHashSet();
            Assert.Contains(firstNotification, ids);
            Assert.Contains(globalNotification, ids);
            Assert.DoesNotContain(secondNotification, ids);
        }
        using (var inbox = await secondSession.GetAsync("/api/notifications/in-app"))
        {
            var ids = AgentWorld.ReadJson(inbox).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToHashSet();
            Assert.NotEmpty(ids);
            Assert.Contains(secondNotification, ids);
            Assert.DoesNotContain(firstNotification, ids);
            Assert.DoesNotContain(globalNotification, ids);
        }

        using (var read = await firstSession.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{firstNotification}/read"))
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        using (var foreign = await secondSession.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{firstNotification}/read"))
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        await using (var database = fixture.CreatePlatformContext())
            await database.TenantMemberships.Where(row => row.TenantId == tenant.Id && row.UserId == first.UserId).ExecuteDeleteAsync();
        using (var removed = await firstSession.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{firstNotification}/read"))
            Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    }

    [Fact]
    public async Task TheDeletionLookupOfATenantRequestReadsInTheTenantScope()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var tenant = scenario.Setup.Tenant;
        var account = await scenario.World.SeedUserAsync();
        await scenario.World.GrantAsync(tenant, account);
        await scenario.World.GrantAsync((await scenario.World.CreateTenantAsync()).Tenant, account);
        var session = await scenario.World.SignInAsync(account);
        var path = $"{scenario.Root}/context";
        using (var before = await session.GetAsync(path))
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        await fixture.ExecuteAsync($"""
            UPDATE public."tenants" SET "DeletionRequestedAt" = now() WHERE "Id" = '{tenant.Id.Value}';
            CREATE POLICY test_refuses_platform_scope ON public."tenants" AS RESTRICTIVE FOR SELECT TO backup_platform_runtime
                USING ("Id" <> '{tenant.Id.Value}' OR COALESCE(current_setting('app.platform_operation', true), '') <> 'on');
            """);
        try
        {
            using var deleting = await session.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, deleting.StatusCode);
        }
        finally
        {
            await fixture.ExecuteAsync("""DROP POLICY test_refuses_platform_scope ON public."tenants";""");
        }
    }

    private static AgentDiscoveryReport SqlServerReport() => new()
    {
        Outcome = DiscoveryOutcomes.Completed,
        Sources = [new AgentDiscoverySourceStatus { Source = DiscoverySources.Service, Status = DiscoverySourceStates.Scanned }],
        Instances =
        [
            new AgentDiscoveredInstance
            {
                InstanceKey = "mssql|service|default", Engine = DiscoveryEngines.MsSql, Source = DiscoverySources.Service, DisplayName = "SQL Server (default)",
                Port = 1433, Version = "16.0.1000", Reachability = DiscoveryReachability.Reachable, Access = DiscoveryAccess.CredentialsRequired, Databases = []
            }
        ]
    };
}

using System.Net;
using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Security;
using BackupPlatform.Contracts.Files;
using BackupPlatform.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests.Backup;

public sealed class FileBrowseDirectoryIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static string DirectoryPath(TenantSetup setup, Guid agentId) =>
        $"/api/tenants/{setup.Tenant.Id.Value}/file-browses/agents/{agentId}/directories";

    private static Task<HttpResponseMessage> CreateDirectoryAsync(BrowserSession session, TenantSetup setup, EnrolledAgent agent, object body) =>
        session.SendAsync(HttpMethod.Post, DirectoryPath(setup, agent.AgentId), body);

    private static async Task<(AgentWorld World, TenantSetup Setup, EnrolledAgent Agent)> StartAsync(
        PostgreSqlFixture fixture, bool capability = true, AgentRateLimitOptions? limits = null, MutableClock? clock = null)
    {
        var world = await AgentWorld.CreateAsync(fixture, limits: limits, clock: clock);
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        using (var heartbeat = await world.HeartbeatAsync(agent)) Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        if (capability)
        {
            using var sync = await world.SyncCapabilitiesAsync(agent, AgentWorld.CapabilitySnapshot(
                AgentWorld.CapabilityReport(FileBrowseProtocol.CreateDirectoryCapability)));
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }
        return (world, setup, agent);
    }

    private static async Task<JsonElement> PollBrowseTaskAsync(AgentWorld world, EnrolledAgent agent)
    {
        using var response = await world.PollAsync(agent);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tasks = AgentWorld.ReadJson(response).GetProperty("tasks");
        var browse = tasks.EnumerateArray().Single(task => task.GetProperty("type").GetString() == FileBrowseProtocol.TaskType);
        return browse.GetProperty("fileBrowse");
    }

    private static Task<HttpResponseMessage> CompleteAsync(AgentWorld world, EnrolledAgent agent, Guid taskId, object completion) =>
        world.SendAgentAsync(HttpMethod.Post, $"/api/agent/file-browses/{taskId}/complete",
            agent.CredentialId, agent.Secret, body: completion);

    private static async Task<JsonElement> StatusAsync(BrowserSession session, TenantSetup setup, Guid taskId)
    {
        using var response = await session.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/file-browses/{taskId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response);
    }

    [Fact]
    public async Task Create_directory_audits_actor_computer_and_source_reference_without_folder_details()
    {
        var (world, setup, agent) = await StartAsync(fixture);
        await using var _ = world;
        using var response = await CreateDirectoryAsync(setup.Admin, setup, agent,
            new { reference = "files", relativePath = "docs", name = "Reports" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        await using var context = fixture.CreatePlatformContext();
        var audit = Assert.Single(await context.AuditEvents.AsNoTracking()
            .Where(row => row.Action == AuditActions.FileBrowseDirectoryCreated && row.TenantId == setup.Tenant.Id)
            .ToListAsync());
        Assert.Equal(setup.Account.UserId, audit.ActorUserId);
        Assert.Equal(agent.AgentId.ToString("D"), audit.TargetId);
        using var details = JsonDocument.Parse(audit.DetailsJson);
        Assert.Equal("integration-host", details.RootElement.GetProperty("computer").GetString());
        Assert.Equal("files", details.RootElement.GetProperty("reference").GetString());
        Assert.False(details.RootElement.TryGetProperty("name", out var ignoredName));
        Assert.False(details.RootElement.TryGetProperty("relativePath", out var ignoredPath));
        Assert.DoesNotContain("Reports", audit.DetailsJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("docs", audit.DetailsJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", audit.DetailsJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Create_directory_is_rate_limited_and_deduplicated_per_tenant_and_agent()
    {
        var (world, setup, agent) = await StartAsync(fixture, limits: new AgentRateLimitOptions { DiscoveryPerAgent = 2 });
        await using var _ = world;
        var body = new { reference = "files", relativePath = "", name = "Reports" };
        using var first = await CreateDirectoryAsync(setup.Admin, setup, agent, body);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var firstId = AgentWorld.ReadJson(first).GetProperty("id").GetGuid();

        using var duplicate = await CreateDirectoryAsync(setup.Admin, setup, agent, body);
        Assert.Equal(HttpStatusCode.Accepted, duplicate.StatusCode);
        Assert.Equal(firstId, AgentWorld.ReadJson(duplicate).GetProperty("id").GetGuid());

        using var limited = await CreateDirectoryAsync(setup.Admin, setup, agent, body);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        var other = await world.EnrollAsync(setup);
        using (var sync = await world.SyncCapabilitiesAsync(other, AgentWorld.CapabilitySnapshot(
            AgentWorld.CapabilityReport(FileBrowseProtocol.CreateDirectoryCapability))))
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        using var otherReply = await CreateDirectoryAsync(setup.Admin, setup, other, body);
        Assert.Equal(HttpStatusCode.Accepted, otherReply.StatusCode);
    }

    [Fact]
    public async Task Create_directory_refuses_missing_capability_and_invalid_names()
    {
        var (withoutCapability, setup, agent) = await StartAsync(fixture, capability: false);
        await using var _ = withoutCapability;
        using (var refusal = await CreateDirectoryAsync(setup.Admin, setup, agent,
            new { reference = "files", relativePath = "", name = "Reports" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, refusal.StatusCode);
            Assert.Equal("capability_missing", AgentWorld.ReadJson(refusal).GetProperty("error").GetString());
        }

        var (world, capableSetup, capableAgent) = await StartAsync(fixture);
        await using var __ = world;
        using (var bidi = await CreateDirectoryAsync(capableSetup.Admin, capableSetup, capableAgent,
            new { reference = "files", relativePath = "", name = "\u202EReports" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bidi.StatusCode);
            Assert.Equal("invalid_name", AgentWorld.ReadJson(bidi).GetProperty("error").GetString());
        }
        if (!OperatingSystem.IsWindows())
        {
            var turkish = new string('ç', 130);
            using var tooLong = await CreateDirectoryAsync(capableSetup.Admin, capableSetup, capableAgent,
                new { reference = "files", relativePath = "", name = turkish });
            Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
            Assert.Equal("invalid_name", AgentWorld.ReadJson(tooLong).GetProperty("error").GetString());

            using var reserved = await CreateDirectoryAsync(capableSetup.Admin, capableSetup, capableAgent,
                new { reference = "files", relativePath = "", name = "Con" });
            Assert.Equal(HttpStatusCode.Accepted, reserved.StatusCode);
        }
    }

    [Fact]
    public async Task Create_directory_rejects_mismatched_completion_and_reports_already_exists_on_retry()
    {
        var (world, setup, agent) = await StartAsync(fixture);
        await using var _ = world;
        using var response = await CreateDirectoryAsync(setup.Admin, setup, agent,
            new { reference = "files", relativePath = "docs", name = "Reports" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = AgentWorld.ReadJson(response).GetProperty("id").GetGuid();

        var claimed = await PollBrowseTaskAsync(world, agent);
        Assert.Equal(id, claimed.GetProperty("taskId").GetGuid());
        Assert.Equal("Reports", claimed.GetProperty("directoryName").GetString());

        using (var mismatch = await CompleteAsync(world, agent, id, new
        {
            succeeded = true,
            entries = new[] { new { name = "Other", relativePath = "docs/Other", isDirectory = true } }
        }))
            Assert.Equal(HttpStatusCode.OK, mismatch.StatusCode);
        var failed = await StatusAsync(setup.Admin, setup, id);
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal(FileBrowseFailureCodes.InvalidPath, failed.GetProperty("errorCode").GetString());

        using var retry = await CreateDirectoryAsync(setup.Admin, setup, agent,
            new { reference = "files", relativePath = "docs", name = "Reports" });
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        var retryId = AgentWorld.ReadJson(retry).GetProperty("id").GetGuid();
        Assert.NotEqual(id, retryId);
        var retryClaim = await PollBrowseTaskAsync(world, agent);
        Assert.Equal(retryId, retryClaim.GetProperty("taskId").GetGuid());
        using (var complete = await CompleteAsync(world, agent, retryId, new { succeeded = false, errorCode = FileBrowseFailureCodes.AlreadyExists }))
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        var duplicate = await StatusAsync(setup.Admin, setup, retryId);
        Assert.Equal("failed", duplicate.GetProperty("status").GetString());
        Assert.Equal(FileBrowseFailureCodes.AlreadyExists, duplicate.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Create_directory_expires_before_the_agent_can_claim_after_timeout()
    {
        var clock = new MutableClock();
        var (world, setup, agent) = await StartAsync(fixture, clock: clock);
        await using var _ = world;
        using var response = await CreateDirectoryAsync(setup.Admin, setup, agent,
            new { reference = "files", relativePath = "", name = "Reports" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = AgentWorld.ReadJson(response).GetProperty("id").GetGuid();

        clock.Advance(FileBrowseStore.CreateDirectoryPendingLifetime + TimeSpan.FromSeconds(1));
        var expired = await StatusAsync(setup.Admin, setup, id);
        Assert.Equal("failed", expired.GetProperty("status").GetString());
        Assert.Equal(FileBrowseFailureCodes.Timeout, expired.GetProperty("errorCode").GetString());
        using var poll = await world.PollAsync(agent);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        Assert.Empty(AgentWorld.ReadJson(poll).GetProperty("tasks").EnumerateArray());
    }
}

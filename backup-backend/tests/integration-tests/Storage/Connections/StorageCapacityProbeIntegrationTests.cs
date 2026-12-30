extern alias AgentCore;
extern alias AgentTransport;

using System.Net;
using AgentCore::BackupPlatform.Agent.Core.Storage;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentCore::BackupPlatform.Agent.Core.Tasks;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentTransport::BackupPlatform.Agent.Transport;
using BackupPlatform.Contracts.Agents;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using BackupPlatform.Contracts.Storage;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage.Connections;

public sealed class StorageCapacityProbeIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private sealed class FakeGoogleDriveCapacityClient(long totalBytes, long usedBytes, long freeBytes) : IGoogleDriveCapacityClient
    {
        public Task<(long? TotalBytes, long? UsedBytes, long? FreeBytes)> QueryCapacityAsync(StorageConnection connection, CancellationToken cancellationToken) =>
            Task.FromResult<(long?, long?, long?)>((totalBytes, usedBytes, freeBytes));
    }

    private sealed class FakeSftpCapacityProbeExecutor(long totalBytes, long usedBytes, long freeBytes) : ISftpCapacityProbeExecutor
    {
        public Task<CapacityProbeTaskResult> ProbeAsync(CapacityProbeTaskRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(CapacityProbeTaskResult.Success(request.TaskId, request.ConnectionId, totalBytes, usedBytes, freeBytes));
    }

    [Fact]
    public async Task BackendGoogleDriveProbe_QueriesDirectAndPersistsSnapshot()
    {
        const long total = 107_374_182_400;
        const long used = 26_843_545_600;
        const long free = 80_530_636_800;

        await using var world = await AgentWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<IGoogleDriveCapacityClient>();
            services.AddSingleton<IGoogleDriveCapacityClient>(new FakeGoogleDriveCapacityClient(total, used, free));
        });

        var setup = await world.CreateTenantAsync();
        var connectionId = Guid.NewGuid();

        await using (var context = fixture.CreatePlatformContext())
        {
            var connection = new StorageConnection(
                connectionId,
                setup.Tenant.Id,
                "Google Drive Primary",
                StorageProviderTypes.GoogleDrive,
                StorageOwnership.TenantManaged,
                StorageQuotaScopes.Tenant,
                new Dictionary<string, string> { ["folderId"] = "folder-123" },
                false,
                DateTimeOffset.UtcNow);
            connection.AttachSecret("ref-gdrive-1", ["refreshToken"], DateTimeOffset.UtcNow);
            context.StorageConnections.Add(connection);
            await context.SaveChangesAsync();
        }

        using var probeResponse = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(HttpStatusCode.OK, probeResponse.StatusCode);

        var probeJson = AgentWorld.ReadJson(probeResponse);
        Assert.Equal("Available", probeJson.GetProperty("status").GetString());
        Assert.Equal(total, probeJson.GetProperty("totalBytes").GetInt64());
        Assert.Equal(used, probeJson.GetProperty("usedBytes").GetInt64());
        Assert.Equal(free, probeJson.GetProperty("freeBytes").GetInt64());

        using var getResponse = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

        var getJson = AgentWorld.ReadJson(getResponse);
        Assert.Equal("Available", getJson.GetProperty("status").GetString());
        Assert.Equal(total, getJson.GetProperty("totalBytes").GetInt64());
        Assert.Equal(used, getJson.GetProperty("usedBytes").GetInt64());
        Assert.Equal(free, getJson.GetProperty("freeBytes").GetInt64());

        await using (var context = fixture.CreatePlatformContext())
        {
            var snapshot = await context.StorageCapacitySnapshots
                .Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId)
                .OrderByDescending(s => s.ReportedAt)
                .FirstOrDefaultAsync();

            Assert.NotNull(snapshot);
            Assert.Equal("Available", snapshot.Status);
            Assert.Equal(total, snapshot.TotalBytes);
            Assert.Equal(used, snapshot.UsedBytes);
            Assert.Equal(free, snapshot.FreeBytes);
        }
    }

    [Theory]
    [InlineData("s3")]
    [InlineData("smb")]
    public async Task S3AndSmbProbe_ReportNotMeasurableAndStoreNothing(string provider)
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var connectionId = await AddConnectionAsync(world, setup, provider, new());

        using var probe = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(HttpStatusCode.OK, probe.StatusCode);
        Assert.Equal("NotMeasurable", AgentWorld.ReadJson(probe).GetProperty("status").GetString());
        using var read = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        Assert.Equal("NotMeasurable", AgentWorld.ReadJson(read).GetProperty("status").GetString());

        await using var db = fixture.CreatePlatformContext();
        Assert.Empty(await db.StorageCapacitySnapshots.Where(snapshot => snapshot.ConnectionId == connectionId).ToListAsync());
    }

    [Fact]
    public async Task SavingASnapshot_PrunesOldOnesButKeepsTheLatestAndTheLatestMeasured()
    {
        await using var world = await AgentWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<IGoogleDriveCapacityClient>();
            services.AddSingleton<IGoogleDriveCapacityClient>(new FakeGoogleDriveCapacityClient(100, 10, 90));
        });
        var setup = await world.CreateTenantAsync();
        var connectionId = await AddConnectionAsync(world, setup, StorageProviderTypes.GoogleDrive, new() { ["folderId"] = "folder-123" });
        var now = world.Clock.GetUtcNow();
        var tooOldMeasured = StorageCapacitySnapshot.AvailableResult(setup.Tenant.Id, connectionId, 100, 1, 99, now.AddDays(-200));
        var tooOldUnavailable = StorageCapacitySnapshot.UnavailableResult(setup.Tenant.Id, connectionId, now.AddDays(-150), "old");
        var recent = StorageCapacitySnapshot.AvailableResult(setup.Tenant.Id, connectionId, 100, 2, 98, now.AddDays(-5));
        await using (var db = fixture.CreatePlatformContext())
        {
            db.StorageCapacitySnapshots.AddRange(tooOldMeasured, tooOldUnavailable, recent);
            await db.SaveChangesAsync();
        }

        using var probe = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(HttpStatusCode.OK, probe.StatusCode);

        await using var check = fixture.CreatePlatformContext();
        var kept = await check.StorageCapacitySnapshots.Where(snapshot => snapshot.ConnectionId == connectionId).Select(snapshot => snapshot.Id).ToListAsync();
        Assert.DoesNotContain(tooOldMeasured.Id, kept);
        Assert.DoesNotContain(tooOldUnavailable.Id, kept);
        Assert.Contains(recent.Id, kept);
        Assert.Equal(2, kept.Count);
    }

    [Fact]
    public async Task PruningNeverRemovesTheOnlyMeasuredSnapshotWhenTheLatestProbeFailed()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var connectionId = await AddConnectionAsync(world, setup, StorageProviderTypes.GoogleDrive, new() { ["folderId"] = "folder-123" });
        var now = world.Clock.GetUtcNow();
        var oldMeasured = StorageCapacitySnapshot.AvailableResult(setup.Tenant.Id, connectionId, 100, 95, 5, now.AddDays(-200));
        await using (var db = fixture.CreatePlatformContext())
        {
            db.StorageCapacitySnapshots.Add(oldMeasured);
            await db.SaveChangesAsync();
        }

        using var probe = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(probe).GetProperty("status").GetString());

        await using var check = fixture.CreatePlatformContext();
        var kept = await check.StorageCapacitySnapshots.Where(snapshot => snapshot.ConnectionId == connectionId).ToListAsync();
        Assert.Equal(2, kept.Count);
        Assert.Contains(kept, snapshot => snapshot.Id == oldMeasured.Id);
    }

    [Fact]
    public async Task AgentLocalDiskProbe_QueuesAuthenticatedTask_RealWorkerMeasuresRequestedFilesystem()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var agent = await ReadyAgentAsync(world, setup);
        var root = Path.GetPathRoot(Environment.CurrentDirectory)!;
        var connectionId = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "test-disk" });
        using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        var pending = AgentWorld.ReadJson(queued);
        Assert.Equal("Pending", pending.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("totalBytes").ValueKind);
        using var duplicate = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(pending.GetProperty("taskId").GetGuid(), AgentWorld.ReadJson(duplicate).GetProperty("taskId").GetGuid());
        var measured = await ExecuteWorkerAsync(world, setup, agent, connectionId, new CapacityProbeTaskHandler(localVolumeDirectories: new Dictionary<string, string> { ["test-disk"] = root }));
        Assert.Contains(measured.GetProperty("status").GetString(), new[] { "Available", "Warning", "Critical" });
        Assert.Equal(new DriveInfo(root).TotalSize, measured.GetProperty("totalBytes").GetInt64());
        Assert.True(measured.GetProperty("freeBytes").GetInt64() > 0);
        await using var db = fixture.CreatePlatformContext();
        var snapshot = Assert.Single(await db.StorageCapacitySnapshots.Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId).ToListAsync());
        Assert.Equal(measured.GetProperty("totalBytes").GetInt64(), snapshot.TotalBytes);
        world.Clock.Advance(TimeSpan.FromSeconds(121));
        using var offline = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        var unavailable = AgentWorld.ReadJson(offline);
        Assert.Equal("CapacityUnavailable", unavailable.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, unavailable.GetProperty("totalBytes").ValueKind);
        Assert.Equal(snapshot.TotalBytes, Assert.Single(unavailable.GetProperty("history").EnumerateArray()).GetProperty("totalBytes").GetInt64());
    }

    [Fact]
    public async Task AgentSftpProbe_UsesDurableHttpTaskAndRealWorkerWithProviderMeasurement()
    {
        const long total = 500_000_000_000, used = 100_000_000_000, free = 400_000_000_000;
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var agent = await ReadyAgentAsync(world, setup);
        var connectionId = await AddConnectionAsync(world, setup, "sftp", new()
        {
            ["host"] = "sftp.lan", ["port"] = "22", ["username"] = "backupuser",
            ["remoteBaseDirectory"] = "/backups", ["hostKeyFingerprint"] = "SHA256:abcd"
        });
        using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        var measured = await ExecuteWorkerAsync(world, setup, agent, connectionId,
            new CapacityProbeTaskHandler(new FakeSftpCapacityProbeExecutor(total, used, free)));
        Assert.Equal("Available", measured.GetProperty("status").GetString());
        Assert.Equal(total, measured.GetProperty("totalBytes").GetInt64());
        Assert.Equal(used, measured.GetProperty("usedBytes").GetInt64());
        Assert.Equal(free, measured.GetProperty("freeBytes").GetInt64());
        await using var db = fixture.CreatePlatformContext();
        Assert.Equal(total, (await db.StorageCapacitySnapshots.SingleAsync(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId)).TotalBytes);
    }

    [Fact]
    public async Task WhenNoActiveAgentOnline_ReportsCapacityUnavailableWithoutFakeData()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);

        var setup = await world.CreateTenantAsync();
        var connectionId = Guid.NewGuid();

        await using (var context = fixture.CreatePlatformContext())
        {
            var connection = new StorageConnection(
                connectionId,
                setup.Tenant.Id,
                "Orphan Local",
                StorageProviderTypes.Local,
                StorageOwnership.TenantManaged,
                StorageQuotaScopes.Tenant,
                new Dictionary<string, string> { ["volume"] = "C:" },
                false,
                DateTimeOffset.UtcNow);
            context.StorageConnections.Add(connection);
            await context.SaveChangesAsync();
        }

        using var probeResponse = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(HttpStatusCode.OK, probeResponse.StatusCode);

        var probeJson = AgentWorld.ReadJson(probeResponse);
        Assert.Equal("CapacityUnavailable", probeJson.GetProperty("status").GetString());
        Assert.True(probeJson.GetProperty("totalBytes").ValueKind == System.Text.Json.JsonValueKind.Null);
        Assert.True(probeJson.GetProperty("usedBytes").ValueKind == System.Text.Json.JsonValueKind.Null);
        Assert.True(probeJson.GetProperty("freeBytes").ValueKind == System.Text.Json.JsonValueKind.Null);

        await using (var context = fixture.CreatePlatformContext())
        {
            var snapshot = await context.StorageCapacitySnapshots
                .Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId)
                .OrderByDescending(s => s.ReportedAt)
                .FirstOrDefaultAsync();

            Assert.NotNull(snapshot);
            Assert.Equal("CapacityUnavailable", snapshot.Status);
            Assert.Null(snapshot.TotalBytes);
            Assert.Null(snapshot.UsedBytes);
            Assert.Null(snapshot.FreeBytes);
        }
    }

    [Fact]
    public async Task CapacityRead_BeforeAnyMeasurement_ReportsUnavailableWhileNoAgentIsOnline()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var connectionId = Guid.NewGuid();
        await using (var context = fixture.CreatePlatformContext())
        {
            context.StorageConnections.Add(new StorageConnection(connectionId, setup.Tenant.Id, "Unmeasured", StorageProviderTypes.Local,
                StorageOwnership.TenantManaged, StorageQuotaScopes.Tenant, new Dictionary<string, string>(), false, DateTimeOffset.UtcNow));
            await context.SaveChangesAsync();
        }

        using var unmeasured = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        using var tenantRoute = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        using var missing = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{Guid.NewGuid()}/capacity");

        Assert.Equal(HttpStatusCode.OK, unmeasured.StatusCode);
        Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(unmeasured).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, tenantRoute.StatusCode);
        Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(tenantRoute).GetProperty("status").GetString());
        await ReadyAgentAsync(world, setup);
        using var withAgent = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        Assert.Equal(HttpStatusCode.NoContent, withAgent.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task CapacityProbe_EnforcesTenantIsolation()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);

        var tenantA = await world.CreateTenantAsync();
        var tenantB = await world.CreateTenantAsync();

        var connectionAId = Guid.NewGuid();
        await using (var context = fixture.CreatePlatformContext())
        {
            var connectionA = new StorageConnection(
                connectionAId,
                tenantA.Tenant.Id,
                "Tenant A Storage",
                StorageProviderTypes.Local,
                StorageOwnership.TenantManaged,
                StorageQuotaScopes.Tenant,
                new Dictionary<string, string>(),
                false,
                DateTimeOffset.UtcNow);
            context.StorageConnections.Add(connectionA);
            await context.SaveChangesAsync();
        }

        using var probeResponse = await tenantB.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{tenantB.Tenant.Id.Value}/storage-connections/{connectionAId}/probe");
        Assert.Equal(HttpStatusCode.NotFound, probeResponse.StatusCode);

        using var getResponse = await tenantB.Admin.GetAsync($"/api/tenants/{tenantB.Tenant.Id.Value}/storage-connections/{connectionAId}/capacity");
        Assert.Equal(HttpStatusCode.NotFound, getResponse.StatusCode);

        var platform = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        using var platformProbe = await platform.SendAsync(HttpMethod.Post, $"/api/tenants/{tenantA.Tenant.Id.Value}/storage-connections/{connectionAId}/probe");
        Assert.Contains(platformProbe.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Accepted });
        using var platformCapacity = await platform.GetAsync($"/api/tenants/{tenantA.Tenant.Id.Value}/storage-connections/{connectionAId}/capacity");
        Assert.Equal(HttpStatusCode.OK, platformCapacity.StatusCode);

        var memberAccount = await world.SeedUserAsync();
        await world.GrantAsync(tenantA.Tenant, memberAccount);
        var member = await world.SignInAsync(memberAccount);
        using var memberCapacity = await member.GetAsync($"/api/tenants/{tenantA.Tenant.Id.Value}/storage-connections/{connectionAId}/capacity");
        Assert.Equal(HttpStatusCode.OK, memberCapacity.StatusCode);
        await using (var context = fixture.CreatePlatformContext())
        {
            var membership = await context.TenantMemberships.SingleAsync(row => row.TenantId == tenantA.Tenant.Id && row.UserId == memberAccount.UserId);
            context.TenantMemberships.Remove(membership);
            await context.SaveChangesAsync();
        }
        using var revokedProbe = await member.SendAsync(HttpMethod.Post, $"/api/tenants/{tenantA.Tenant.Id.Value}/storage-connections/{connectionAId}/probe");
        using var revokedCapacity = await member.GetAsync($"/api/tenants/{tenantA.Tenant.Id.Value}/storage-connections/{connectionAId}/capacity");
        Assert.Equal(HttpStatusCode.Forbidden, revokedProbe.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, revokedCapacity.StatusCode);
    }

    [Fact]
    public async Task ClaimsAreDurable_ReclaimedAfterExpiry_AndCompletionsAreFencedAndIdempotent()
    {
        TenantSetup setup;
        EnrolledAgent agent;
        EnrolledAgent foreign;
        Guid connectionId;
        CapacityProbeTaskRequest first;
        var clock = new MutableClock();
        await using (var original = await AgentWorld.CreateAsync(fixture, clock: clock))
        {
            using var originalStop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await original.Factory.Services.GetRequiredService<StorageCapacityPeriodicProbeWorker>().StopAsync(originalStop.Token);
            setup = await original.CreateTenantAsync();
            agent = await ReadyAgentAsync(original, setup);
            foreign = await ReadyAgentAsync(original, await original.CreateTenantAsync());
            connectionId = await AddConnectionAsync(original, setup, "local", new() { ["volume"] = "local" });
            await AddWriterAsync(original, setup, agent, connectionId);
            using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            first = await ClaimAsync(original, agent);
            using var empty = await original.PollAsync(agent);
            Assert.Empty(AgentWorld.ReadJson(empty).GetProperty("tasks").EnumerateArray());
            using var foreignPoll = await original.PollAsync(foreign);
            Assert.Empty(AgentWorld.ReadJson(foreignPoll).GetProperty("tasks").EnumerateArray());
            using var denied = await CompleteAsync(original, foreign, first);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            var sibling = await original.EnrollAsync(setup, installationId: Guid.NewGuid());
            await DeclareCapacityAsync(original, sibling);
            using var wrongOwner = await CompleteAsync(original, sibling, first);
            Assert.Equal(HttpStatusCode.Conflict, wrongOwner.StatusCode);
            using var siblingPoll = await original.PollAsync(sibling);
            Assert.Empty(AgentWorld.ReadJson(siblingPoll).GetProperty("tasks").EnumerateArray());
        }

        clock.Advance(TimeSpan.FromSeconds(121));
        await using var restarted = await AgentWorld.CreateAsync(fixture, clock: clock);
        using var restartedStop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await restarted.Factory.Services.GetRequiredService<StorageCapacityPeriodicProbeWorker>().StopAsync(restartedStop.Token);
        using (await restarted.HeartbeatAsync(agent, AgentWorld.Heartbeat(capabilityRevision: AgentWorld.CapabilitySnapshot(AgentWorld.CapabilityReport(CapacityProbeProtocol.Capability)).Revision))) { }
        var second = await ClaimAsync(restarted, agent);
        Assert.Equal(first.TaskId, second.TaskId);
        Assert.NotEqual(first.LeaseToken, second.LeaseToken);
        using var stale = await CompleteAsync(restarted, agent, first);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var completed = await CompleteAsync(restarted, agent, second);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        using var replay = await CompleteAsync(restarted, agent, second);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var altered = await restarted.SendAgentAsync(HttpMethod.Post, $"/api/agent/capacity-probes/{second.TaskId}/complete",
            agent.CredentialId, agent.Secret, body: new CapacityProbeCompletionRequest
            {
                LeaseToken = second.LeaseToken,
                Result = CapacityProbeTaskResult.Success(second.TaskId, connectionId, 100, 91, 9)
            });
        Assert.Equal(HttpStatusCode.Conflict, altered.StatusCode);
        var admin = await restarted.SignInAsync(setup.Account);
        using var capacity = await admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        Assert.Equal("Available", AgentWorld.ReadJson(capacity).GetProperty("status").GetString());
        Assert.Equal(20, AgentWorld.ReadJson(capacity).GetProperty("usedBytes").GetInt64());
        await using var db = fixture.CreatePlatformContext();
        Assert.Single(await db.StorageCapacitySnapshots.Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId).ToListAsync());
    }

    [Fact]
    public async Task ARevokedAgentTaskClosesAndItsFinishedSiblingIsReported()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var first = await ReadyAgentAsync(world, setup);
        var second = await world.EnrollAsync(setup, installationId: Guid.NewGuid());
        await DeclareCapacityAsync(world, second);
        var connectionId = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "local" });
        await AddWriterAsync(world, setup, first, connectionId);
        await AddWriterAsync(world, setup, second, connectionId);
        using (var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe"))
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        var firstTask = await ClaimAsync(world, first);
        var secondTask = await ClaimAsync(world, second);
        using (await CompleteAsync(world, second, secondTask, free: 40)) { }
        using (var revoke = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/agents/{first.AgentId}/revoke"))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        await world.Factory.Services.GetRequiredService<StorageCapacityPeriodicProbeWorker>().RunPeriodicSweepAsync(default);

        using var capacity = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        Assert.Equal(HttpStatusCode.OK, capacity.StatusCode);
        var json = AgentWorld.ReadJson(capacity);
        Assert.Equal("Available", json.GetProperty("status").GetString());
        Assert.Equal(40, json.GetProperty("freeBytes").GetInt64());
        await using (var db = fixture.CreatePlatformContext())
        {
            Assert.NotNull((await db.StorageCapacityTasks.SingleAsync(t => t.Id == firstTask.TaskId)).CompletedAt);
            Assert.Equal(40, (await db.StorageCapacitySnapshots.SingleAsync(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId)).FreeBytes);
        }

        using var next = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(HttpStatusCode.Accepted, next.StatusCode);
        Assert.Equal(second.AgentId, (await ClaimAsync(world, second)).AgentId);
    }

    [Fact]
    public async Task ASecondAgentBeforeTheClaimLeavesTheConfigurationWithNobody()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var first = await ReadyAgentAsync(world, setup);
        var connectionId = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "local" });
        using (var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe"))
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        var second = await world.EnrollAsync(setup, installationId: Guid.NewGuid());
        await DeclareCapacityAsync(world, second);

        using (var capacity = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity"))
        {
            Assert.Equal(HttpStatusCode.OK, capacity.StatusCode);
            Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(capacity).GetProperty("status").GetString());
        }
        using (var manual = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe"))
            Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(manual).GetProperty("status").GetString());
        using (var poll = await world.PollAsync(first))
            Assert.Empty(AgentWorld.ReadJson(poll).GetProperty("tasks").EnumerateArray());
        await using (var db = fixture.CreatePlatformContext())
        {
            var task = await db.StorageCapacityTasks.SingleAsync(t => t.ConnectionId == connectionId);
            Assert.Null(task.CompletedAt);
            Assert.Equal(0, task.Attempts);
            Assert.Null(task.LeaseToken);
        }
    }

    [Fact]
    public async Task AnExpiredRoundWithoutResultKeepsTheLastMeasurement()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var agent = await ReadyAgentAsync(world, setup);
        var connectionId = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "local" });
        await AddWriterAsync(world, setup, agent, connectionId);
        await using (var db = fixture.CreatePlatformContext())
        {
            db.StorageCapacitySnapshots.Add(StorageCapacitySnapshot.AvailableResult(
                setup.Tenant.Id, connectionId, 100, 90, 10, world.Clock.GetUtcNow().AddHours(-1)));
            await db.SaveChangesAsync();
        }
        using (var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe"))
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await ClaimAsync(world, agent);
        world.Clock.Advance(TimeSpan.FromMinutes(11));
        await world.Factory.Services.GetRequiredService<StorageCapacityPeriodicProbeWorker>().RunPeriodicSweepAsync(default);
        using var capacity = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
        Assert.Equal(HttpStatusCode.OK, capacity.StatusCode);
        Assert.Single(AgentWorld.ReadJson(capacity).GetProperty("history").EnumerateArray());
        await using var read = fixture.CreatePlatformContext();
        var snapshot = Assert.Single(await read.StorageCapacitySnapshots.Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId).ToListAsync());
        Assert.Equal(10, snapshot.FreeBytes);
    }

    [Fact]
    public async Task AClaimedProbeSurvivesASweepWhileItsAgentIsOnlyOffline()
    {
        var clock = new MutableClock();
        TenantSetup setup;
        EnrolledAgent agent;
        Guid connectionId;
        CapacityProbeTaskRequest task;
        await using (var original = await AgentWorld.CreateAsync(fixture, clock: clock))
        {
            setup = await original.CreateTenantAsync();
            agent = await ReadyAgentAsync(original, setup);
            connectionId = await AddConnectionAsync(original, setup, "local", new() { ["volume"] = "local" });
            await AddWriterAsync(original, setup, agent, connectionId);
            using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            task = await ClaimAsync(original, agent);
        }

        clock.Advance(TimeSpan.FromSeconds(121));
        await using var restarted = await AgentWorld.CreateAsync(fixture, clock: clock);
        await restarted.Factory.Services.GetRequiredService<StorageCapacityPeriodicProbeWorker>().RunPeriodicSweepAsync(default);
        var admin = await restarted.SignInAsync(setup.Account);
        await using (var db = fixture.CreatePlatformContext())
            Assert.Null((await db.StorageCapacityTasks.SingleAsync(t => t.Id == task.TaskId)).CompletedAt);

        using (var capacity = await admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity"))
        {
            Assert.Equal(HttpStatusCode.OK, capacity.StatusCode);
            Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(capacity).GetProperty("status").GetString());
        }
        using (var manual = await admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe"))
        {
            Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
            Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(manual).GetProperty("status").GetString());
        }
        await using (var db = fixture.CreatePlatformContext())
            Assert.Null((await db.StorageCapacityTasks.SingleAsync(t => t.Id == task.TaskId)).CompletedAt);

        using (await restarted.HeartbeatAsync(agent, AgentWorld.Heartbeat(capabilityRevision: AgentWorld.CapabilitySnapshot(AgentWorld.CapabilityReport(CapacityProbeProtocol.Capability)).Revision))) { }
        Assert.Equal(task.TaskId, (await ClaimAsync(restarted, agent)).TaskId);
    }

    [Fact]
    public async Task ATargetOfflineForHoursIsMeasuredByTheNextSweepAfterItComesBack()
    {
        var clock = new MutableClock();
        TenantSetup setup;
        EnrolledAgent agent;
        Guid connectionId;
        await using (var original = await AgentWorld.CreateAsync(fixture, clock: clock))
        {
            setup = await original.CreateTenantAsync();
            agent = await ReadyAgentAsync(original, setup);
            await using var db = fixture.CreatePlatformContext();
            connectionId = await db.StorageConnections.Where(c => c.TenantId == setup.Tenant.Id && c.ProviderType == StorageProviderTypes.Local)
                .Select(c => c.Id).SingleAsync();
            db.StorageCapacitySnapshots.Add(StorageCapacitySnapshot.UnavailableResult(
                setup.Tenant.Id, connectionId, clock.GetUtcNow().AddHours(-1)));
            await db.SaveChangesAsync();
        }

        clock.Advance(TimeSpan.FromHours(3));
        await using var restarted = await AgentWorld.CreateAsync(fixture, clock: clock);
        var worker = new StorageCapacityPeriodicProbeWorker(restarted.Factory.Services.GetRequiredService<IServiceScopeFactory>(), clock,
            NullLogger<StorageCapacityPeriodicProbeWorker>.Instance, TimeSpan.FromMilliseconds(250));
        await worker.StartAsync(default);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            await using (var db = fixture.CreatePlatformContext())
            {
                Assert.False(await db.StorageCapacityTasks.AnyAsync(t => t.TenantId == setup.Tenant.Id && t.ConnectionId == connectionId));
                var latest = await db.StorageCapacitySnapshots.Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId)
                    .OrderByDescending(s => s.ReportedAt).ThenByDescending(s => s.Id).FirstAsync();
                Assert.Equal(StorageCapacityStatus.CapacityUnavailable, latest.Status);
            }

            using (await restarted.HeartbeatAsync(agent, AgentWorld.Heartbeat(capabilityRevision: AgentWorld.CapabilitySnapshot(AgentWorld.CapabilityReport(CapacityProbeProtocol.Capability)).Revision))) { }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                await using var db = fixture.CreatePlatformContext();
                if (await db.StorageCapacityTasks.AnyAsync(t => t.TenantId == setup.Tenant.Id && t.ConnectionId == connectionId && t.CompletedAt == null)) break;
                await Task.Delay(100, timeout.Token);
            }
        }
        finally { await worker.StopAsync(default); }
        var claimed = await ClaimAsync(restarted, agent);
        Assert.Equal(connectionId, claimed.ConnectionId);
        using (var completed = await CompleteAsync(restarted, agent, claimed, free: 70))
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        await using (var db = fixture.CreatePlatformContext())
        {
            var latest = await db.StorageCapacitySnapshots.Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId)
                .OrderByDescending(s => s.ReportedAt).ThenByDescending(s => s.Id).FirstAsync();
            Assert.Equal(StorageCapacityStatus.Available, latest.Status);
            Assert.Equal(70, latest.FreeBytes);
        }
    }

    [Fact]
    public async Task AStartupSweepKeepsTheNewestMeasurementAndDoesNotSuppressTheNextProbe()
    {
        var clock = new MutableClock();
        TenantSetup setup;
        EnrolledAgent agent;
        Guid connectionId;
        await using (var original = await AgentWorld.CreateAsync(fixture, clock: clock))
        {
            setup = await original.CreateTenantAsync();
            agent = await ReadyAgentAsync(original, setup);
            connectionId = await AddConnectionAsync(original, setup, "local", new() { ["volume"] = "local" });
            await AddWriterAsync(original, setup, agent, connectionId);
            await using var db = fixture.CreatePlatformContext();
            db.StorageCapacitySnapshots.Add(StorageCapacitySnapshot.AvailableResult(
                setup.Tenant.Id, connectionId, 100, 90, 10, clock.GetUtcNow().AddHours(-25)));
            await db.SaveChangesAsync();
        }

        clock.Advance(TimeSpan.FromSeconds(121));
        await using var restarted = await AgentWorld.CreateAsync(fixture, clock: clock);
        var worker = restarted.Factory.Services.GetRequiredService<StorageCapacityPeriodicProbeWorker>();
        await worker.RunPeriodicSweepAsync(default);
        await using (var db = fixture.CreatePlatformContext())
        {
            var latest = await db.StorageCapacitySnapshots.Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == connectionId)
                .OrderByDescending(s => s.ReportedAt).ThenByDescending(s => s.Id).FirstAsync();
            Assert.Equal(StorageCapacityStatus.Available, latest.Status);
            Assert.Equal(10, latest.FreeBytes);
        }

        using (await restarted.HeartbeatAsync(agent, AgentWorld.Heartbeat(capabilityRevision: AgentWorld.CapabilitySnapshot(AgentWorld.CapabilityReport(CapacityProbeProtocol.Capability)).Revision))) { }
        Assert.True(await worker.RunPeriodicSweepAsync(default) >= 1);
    }

    [Fact]
    public async Task OldAgentCannotReceiveTasks_AndInvalidLocalTargetNeverReportsAnotherVolume()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var old = await world.EnrollAsync(setup);
        using (await world.HeartbeatAsync(old)) { }
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var connectionId = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "missing-disk" });
        using var refused = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(refused).GetProperty("status").GetString());
        using var oldPoll = await world.PollAsync(old);
        Assert.Empty(AgentWorld.ReadJson(oldPoll).GetProperty("tasks").EnumerateArray());
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        await DeclareCapacityAsync(world, old);
        using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/probe");
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        var measured = await ExecuteWorkerAsync(world, setup, old, connectionId, new CapacityProbeTaskHandler(localVolumeDirectories: new Dictionary<string, string> { ["missing-disk"] = missing }));
        Assert.Equal("CapacityUnavailable", measured.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, measured.GetProperty("totalBytes").ValueKind);
        Assert.Equal("TargetNotFound", measured.GetProperty("errorMessage").GetString());
    }

    [Fact]
    public async Task CentralCapacity_IsHiddenFromTenantRoutes()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-capacity-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(root, "tenants", "capacity-test");
        Directory.CreateDirectory(target);
        try
        {
            await using var world = await AgentWorld.CreateAsync(fixture);
            var setup = await world.CreateTenantAsync();
            var foreign = await world.CreateTenantAsync();
            var options = world.Factory.Services.GetRequiredService<BackupStorageOptions>();
            options.Central = new BackupCentralStorageSettings
            {
                TenantScopes = new() { [setup.Tenant.Id.Value.ToString()] = "capacity-test" }
            };
            await StorageAreaFixture.BindAsync(fixture, setup.Tenant.Id.Value, root);
            await world.Factory.Services.GetRequiredService<StorageAreaCatalog>().RefreshAsync(CancellationToken.None);
            var id = await AddConnectionAsync(world, setup, "central", new());
            using var probed = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/probe");
            Assert.Equal(HttpStatusCode.OK, probed.StatusCode);
            AssertNoCentralNumbers(AgentWorld.ReadJson(probed));
            await using (var db = fixture.CreatePlatformContext())
            {
                for (var index = 1; index <= 35; index++)
                    db.StorageCapacitySnapshots.Add(StorageCapacitySnapshot.AvailableResult(setup.Tenant.Id, id, 100, index, 100 - index, world.Clock.GetUtcNow().AddSeconds(index)));
                await db.SaveChangesAsync();
            }
            using var tenantView = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/capacity");
            AssertNoCentralNumbers(AgentWorld.ReadJson(tenantView));
            using var denied = await foreign.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/capacity");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void AssertNoCentralNumbers(JsonElement json)
    {
        foreach (var field in new[] { "totalBytes", "usedBytes", "freeBytes" })
            Assert.True(!json.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null, field);
        Assert.True(!json.TryGetProperty("history", out var history) || history.GetArrayLength() == 0);
    }

    [Fact]
    public async Task CriticalAgentCompletion_CommitsSnapshotOutboxAndAuditAtomically_AndRetriesAfterDatabaseFailure()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var agent = await ReadyAgentAsync(world, setup);
        var notifications = new BackupPlatform.IntegrationTests.Notifications.NotificationWorld(fixture);
        await notifications.EnableAsync(setup.Tenant.Id, eventTypes: [BackupPlatform.Domain.Notifications.NotificationEventTypes.StorageCapacityCritical], severity: "warning");
        await notifications.AddWebhookAsync(setup.Tenant.Id, "https://webhook.example.com/capacity", "Capacity webhook");
        var id = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "local" });
        using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/probe");
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        var task = await ClaimAsync(world, agent);
        var body = new CapacityProbeCompletionRequest
        {
            LeaseToken = task.LeaseToken,
            Result = CapacityProbeTaskResult.Success(task.TaskId, id, 100, 92, 8)
        };
        await using (var db = fixture.CreateOwnerContext())
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE notification_events ADD CONSTRAINT p5a_capacity_atomic_failure
                CHECK ("Type" <> 'storage_capacity_critical') NOT VALID
                """);
        try
        {
            var failure = await Record.ExceptionAsync(async () =>
            {
                using var response = await world.SendAgentAsync(HttpMethod.Post, $"/api/agent/capacity-probes/{task.TaskId}/complete",
                    agent.CredentialId, agent.Secret, body: body);
                Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            });
            if (failure is not null) Assert.Contains("p5a_capacity_atomic_failure", failure.ToString());
            await using var db = fixture.CreatePlatformContext();
            Assert.Empty(await db.StorageCapacitySnapshots.Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == id).ToListAsync());
            Assert.Empty(await db.NotificationEvents.Where(e => e.TenantId == setup.Tenant.Id).ToListAsync());
            Assert.Empty(await db.AuditEvents.Where(e => e.TenantId == setup.Tenant.Id && e.Action == "storage_capacity_critical").ToListAsync());
            Assert.Null((await db.StorageCapacityTasks.SingleAsync(t => t.Id == task.TaskId)).CompletedAt);
        }
        finally
        {
            await using var db = fixture.CreateOwnerContext();
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE notification_events DROP CONSTRAINT p5a_capacity_atomic_failure");
        }
        using var accepted = await world.SendAgentAsync(HttpMethod.Post, $"/api/agent/capacity-probes/{task.TaskId}/complete",
            agent.CredentialId, agent.Secret, body: body);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var replay = await world.SendAgentAsync(HttpMethod.Post, $"/api/agent/capacity-probes/{task.TaskId}/complete",
            agent.CredentialId, agent.Secret, body: body);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var capacity = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/capacity");
        Assert.Equal("Critical", AgentWorld.ReadJson(capacity).GetProperty("status").GetString());
        await using (var db = fixture.CreatePlatformContext())
        {
            var measurement = Assert.Single(await db.StorageCapacitySnapshots.Where(s => s.TenantId == setup.Tenant.Id && s.ConnectionId == id).ToListAsync());
            Assert.Equal(92, measurement.UsedBytes);
            var notification = Assert.Single(await db.NotificationEvents.Where(e => e.TenantId == setup.Tenant.Id).ToListAsync());
            Assert.Equal("storage_capacity_critical", notification.Type);
            Assert.NotEmpty(await db.NotificationDeliveries.Where(d => d.EventId == notification.Id).ToListAsync());
            Assert.Single(await db.AuditEvents.Where(e => e.TenantId == setup.Tenant.Id && e.Action == "storage_capacity_critical").ToListAsync());
        }
    }

    [Fact]
    public async Task AbandonedTaskExpires_ReportsUnavailable_AndNextProbeGetsNewDurableTask()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var agent = await ReadyAgentAsync(world, setup);
        var id = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "local" });
        using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/probe");
        var task = await ClaimAsync(world, agent);
        world.Clock.Advance(TimeSpan.FromMinutes(11));
        await DeclareCapacityAsync(world, agent);
        using var capacity = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/capacity");
        Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(capacity).GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, AgentWorld.ReadJson(capacity).GetProperty("totalBytes").ValueKind);
        using var stale = await CompleteAsync(world, agent, task);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var next = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/probe");
        Assert.Equal(HttpStatusCode.Accepted, next.StatusCode);
        Assert.NotEqual(task.TaskId, AgentWorld.ReadJson(next).GetProperty("taskId").GetGuid());
    }

    [Fact]
    public async Task CapacityCapabilityUsesValidNamespacedIdentifierThroughAuthenticatedHttpSync()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        using var invalid = await world.SyncCapabilitiesAsync(agent, AgentWorld.CapabilitySnapshot(AgentWorld.CapabilityReport("capacity-probe")));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("storage.capacity-probe", CapacityProbeProtocol.Capability);
        await DeclareCapacityAsync(world, agent);
        var id = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "local" });
        using var probe = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{id}/probe");
        Assert.Equal(HttpStatusCode.Accepted, probe.StatusCode);
        Assert.Equal("capacity-probe", CapacityProbeProtocol.TaskType);
        Assert.Equal(agent.AgentId, (await ClaimAsync(world, agent)).AgentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalProbeUsesUniqueWriter_NotLowestGuidOrAnotherOnlineHost(bool defaultConnection)
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-writer-capacity-" + Guid.NewGuid().ToString("N"));
        var otherRoot = Path.Combine(Path.GetTempPath(), "bp-other-capacity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(otherRoot);
        try
        {
            await using var world = await AgentWorld.CreateAsync(fixture);
            var setup = await world.CreateTenantAsync();
            var first = await ReadyAgentAsync(world, setup);
            var second = await world.EnrollAsync(setup, installationId: Guid.NewGuid());
            await DeclareCapacityAsync(world, second);
            var writer = first.AgentId.CompareTo(second.AgentId) > 0 ? first : second;
            var other = writer == first ? second : first;
            var connection = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "writer-disk" }, defaultConnection);
            using (var ambiguous = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/probe"))
                Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(ambiguous).GetProperty("status").GetString());
            await AddWriterAsync(world, setup, writer, defaultConnection ? null : connection);
            world.Clock.Advance(TimeSpan.FromSeconds(1));
            using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/probe");
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            using (var wrongHost = await world.PollAsync(other))
                Assert.Empty(AgentWorld.ReadJson(wrongHost).GetProperty("tasks").EnumerateArray());
            var task = await ClaimAsync(world, writer);
            Assert.Equal(writer.AgentId, task.AgentId);
            var wrongHandler = new CapacityProbeTaskHandler(localVolumeDirectories: new Dictionary<string, string> { ["other-disk"] = otherRoot });
            Assert.Equal(CapacityProbeFailureCodes.InvalidConfiguration, (await wrongHandler.ExecuteAsync(task)).ErrorCode);
            var measured = await ExecuteWorkerAsync(world, setup, writer, connection,
                new CapacityProbeTaskHandler(localVolumeDirectories: new Dictionary<string, string> { ["writer-disk"] = root }), task);
            Assert.Contains(measured.GetProperty("status").GetString(), new[] { "Available", "Warning", "Critical" });
            world.Clock.Advance(TimeSpan.FromSeconds(121));
            await DeclareCapacityAsync(world, other);
            using (var unavailable = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/probe"))
                Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(unavailable).GetProperty("status").GetString());
            using (var wrongHost = await world.PollAsync(other))
                Assert.Empty(AgentWorld.ReadJson(wrongHost).GetProperty("tasks").EnumerateArray());
            await DeclareCapacityAsync(world, writer);
            await AddWriterAsync(world, setup, other, defaultConnection ? null : connection);
            using var multipleWriters = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/probe");
            Assert.Equal("Pending", AgentWorld.ReadJson(multipleWriters).GetProperty("status").GetString());
            Assert.Equal(writer.AgentId, (await ClaimAsync(world, writer)).AgentId);
            Assert.Equal(other.AgentId, (await ClaimAsync(world, other)).AgentId);
        }
        finally { Directory.Delete(root, recursive: true); Directory.Delete(otherRoot, recursive: true); }
    }

    [Fact]
    public async Task LocalProbeOfSeveralWriters_ReportsTheLowestFreeSpaceOfTheOnlineOnes()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var first = await ReadyAgentAsync(world, setup);
        var second = await world.EnrollAsync(setup, installationId: Guid.NewGuid());
        await DeclareCapacityAsync(world, second);
        var connection = await AddConnectionAsync(world, setup, "local", new() { ["volume"] = "local" }, isDefault: true);
        await AddWriterAsync(world, setup, first, null);
        await AddWriterAsync(world, setup, second, null);

        using (var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/probe"))
            Assert.Equal("Pending", AgentWorld.ReadJson(queued).GetProperty("status").GetString());
        var firstTask = await ClaimAsync(world, first);
        var secondTask = await ClaimAsync(world, second);
        using (await CompleteAsync(world, second, secondTask, free: 30)) { }
        using (var waiting = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/capacity"))
            Assert.Equal("Pending", AgentWorld.ReadJson(waiting).GetProperty("status").GetString());
        using (await CompleteAsync(world, first, firstTask, free: 80)) { }
        using (var done = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/capacity"))
        {
            var capacity = AgentWorld.ReadJson(done);
            Assert.Equal("Available", capacity.GetProperty("status").GetString());
            Assert.Equal(30, capacity.GetProperty("freeBytes").GetInt64());
        }

        world.Clock.Advance(TimeSpan.FromSeconds(121));
        await DeclareCapacityAsync(world, first);
        using (var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/probe"))
            Assert.Equal("Pending", AgentWorld.ReadJson(queued).GetProperty("status").GetString());
        using (await CompleteAsync(world, first, await ClaimAsync(world, first), free: 80)) { }
        using var final = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/capacity");
        Assert.Equal(80, AgentWorld.ReadJson(final).GetProperty("freeBytes").GetInt64());
    }

    private static async Task AddWriterAsync(AgentWorld world, TenantSetup setup, EnrolledAgent agent, Guid? connectionId)
    {
        var configuration = new BackupPlatform.Domain.Backups.BackupConfiguration("mssql", "db", "sql", null, true, null, true, true, "default", "", true, "Required", "Preferred")
        {
            Destinations = [new("local", connectionId, true)]
        };
        await using var db = world.Database.CreatePlatformContext();
        db.BackupJobs.Add(new BackupPlatform.Domain.Backups.BackupJob(Guid.NewGuid(), setup.Tenant.Id, "Capacity writer", new AgentId(agent.AgentId), configuration, world.Clock.GetUtcNow()));
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("{invalid-json")]
    public async Task MissingOrMalformedCredentialDocumentNeverBecomesAgentWork(string? document)
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var agent = await ReadyAgentAsync(world, setup);
        var connection = await AddConnectionAsync(world, setup, "sftp", new() { ["host"] = "sftp.example.test" });
        var reference = "capacity-test-" + Guid.NewGuid().ToString("N");
        await using (var db = fixture.CreatePlatformContext())
        {
            (await db.StorageConnections.SingleAsync(c => c.Id == connection)).AttachSecret(reference, ["password"], world.Clock.GetUtcNow());
            await db.SaveChangesAsync();
        }
        if (document is not null)
            await world.Factory.Services.GetRequiredService<BackupPlatform.SecretProviders.Abstractions.ISecretStore>()
                .SetAsync(new BackupPlatform.SecretProviders.Abstractions.SecretReference(reference), new BackupPlatform.SecretProviders.Abstractions.SecretValue(document), default);
        using var queued = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/probe");
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        using var poll = await world.PollAsync(agent);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        Assert.Empty(AgentWorld.ReadJson(poll).GetProperty("tasks").EnumerateArray());
        using var capacity = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connection}/capacity");
        Assert.Equal("CapacityUnavailable", AgentWorld.ReadJson(capacity).GetProperty("status").GetString());
        Assert.Equal(CapacityProbeFailureCodes.AuthenticationFailed, AgentWorld.ReadJson(capacity).GetProperty("errorMessage").GetString());
    }

    private static async Task<EnrolledAgent> ReadyAgentAsync(AgentWorld world, TenantSetup setup)
    {
        var agent = await world.EnrollAsync(setup);
        await DeclareCapacityAsync(world, agent);
        return agent;
    }

    private static async Task DeclareCapacityAsync(AgentWorld world, EnrolledAgent agent)
    {
        var capabilities = AgentWorld.CapabilitySnapshot(AgentWorld.CapabilityReport(CapacityProbeProtocol.Capability));
        using var sync = await world.SyncCapabilitiesAsync(agent, capabilities);
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        using var heartbeat = await world.HeartbeatAsync(agent, AgentWorld.Heartbeat(capabilityRevision: capabilities.Revision));
        Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
    }

    internal static async Task<Guid> AddConnectionAsync(AgentWorld world, TenantSetup setup, string provider, Dictionary<string, string> configuration, bool isDefault = false)
    {
        var id = Guid.NewGuid();
        await using var db = world.Database.CreatePlatformContext();
        if (isDefault)
            await db.StorageConnections.Where(row => row.TenantId == setup.Tenant.Id && row.ProviderType == provider && row.IsDefault)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsDefault, false));
        db.StorageConnections.Add(new StorageConnection(id, setup.Tenant.Id, "Capacity " + id, provider,
            StorageOwnership.TenantManaged, StorageQuotaScopes.Tenant, configuration, isDefault, world.Clock.GetUtcNow()));
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<CapacityProbeTaskRequest> ClaimAsync(AgentWorld world, EnrolledAgent agent)
    {
        using var response = await world.PollAsync(agent);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var envelope = Assert.Single(AgentWorld.ReadJson(response).GetProperty("tasks").EnumerateArray());
        Assert.Equal(CapacityProbeProtocol.TaskType, envelope.GetProperty("type").GetString());
        return envelope.GetProperty("capacityProbe").Deserialize<CapacityProbeTaskRequest>(JsonSerializerOptions.Web)!;
    }

    private static Task<HttpResponseMessage> CompleteAsync(AgentWorld world, EnrolledAgent agent, CapacityProbeTaskRequest task, long free = 80) =>
        world.SendAgentAsync(HttpMethod.Post, $"/api/agent/capacity-probes/{task.TaskId}/complete",
            agent.CredentialId, agent.Secret, body: new CapacityProbeCompletionRequest
            {
                LeaseToken = task.LeaseToken,
                Result = CapacityProbeTaskResult.Success(task.TaskId, task.ConnectionId, 100, 100 - free, free)
            });

    private static async Task<JsonElement> ExecuteWorkerAsync(AgentWorld world, TenantSetup setup, EnrolledAgent agent,
        Guid connectionId, CapacityProbeTaskHandler handler, CapacityProbeTaskRequest? claimed = null)
    {
        var task = claimed ?? await ClaimAsync(world, agent);
        var identity = new AgentLocalIdentity(agent.AgentId, new Uri("https://localhost/"), agent.InstallationId,
            new AgentStoredCredential(agent.CredentialId, agent.Secret, 1));
        var client = new HttpCapacityProbeTaskClient(world.Anonymous, new AgentBackendEndpoint(identity.ServerUri), world.Clock);
        var worker = new CapacityProbeTaskWorker(client, new Credentials(identity), handler, world.Clock, NullLogger<CapacityProbeTaskWorker>.Instance);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var running = worker.RunAsync(stop.Token);
        try
        {
            Assert.True(worker.TryPublish(new AgentTaskEnvelope { Id = task.TaskId.ToString(), Type = CapacityProbeProtocol.TaskType, CapacityProbe = task }));
            Assert.False(worker.TryPublish(new AgentTaskEnvelope { Id = task.TaskId.ToString(), Type = CapacityProbeProtocol.TaskType, CapacityProbe = task }));
            while (true)
            {
                stop.Token.ThrowIfCancellationRequested();
                using var response = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/storage-connections/{connectionId}/capacity");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var capacity = AgentWorld.ReadJson(response);
                if (capacity.GetProperty("status").GetString() != "Pending") return capacity;
                await Task.Delay(25, stop.Token);
            }
        }
        finally { await stop.CancelAsync(); await running; }
    }

    private sealed class Credentials(AgentLocalIdentity identity) : IAgentCredentialStore
    {
        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(identity);
        public Task SaveAsync(AgentLocalIdentity value, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

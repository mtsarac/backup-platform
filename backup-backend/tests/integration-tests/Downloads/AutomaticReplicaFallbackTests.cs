using System.Net;
using BackupPlatform.Contracts.Downloads;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Downloads;
using BackupPlatform.Domain.Storage;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;
public sealed class AutomaticReplicaFallbackTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string Sdp = DownloadAgentApiTests.Sdp;
    private static async Task<(Guid FirstId, Guid SecondId)> TwoDirectReplicasAsync(DownloadApiScenario scenario, bool agentOwnedSecond = false)
    {
        var tenant = scenario.Backup.Backup.Setup.Tenant.Id;
        var firstConnection = new StorageConnection(Guid.NewGuid(), tenant, "Automatic fallback SFTP A", StorageProviderTypes.Sftp,
            StorageOwnership.TenantManaged, new Dictionary<string, string>(), false, scenario.Backup.Clock.GetUtcNow());
        var secondProvider = agentOwnedSecond ? StorageProviderTypes.Local : StorageProviderTypes.S3;
        var secondConnection = new StorageConnection(Guid.NewGuid(), tenant, "Automatic fallback B", secondProvider,
            StorageOwnership.TenantManaged, new Dictionary<string, string>(), false, scenario.Backup.Clock.GetUtcNow());
        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            context.StorageConnections.AddRange(firstConnection, secondConnection);
            await context.SaveChangesAsync();
        }
        var secondId = Guid.NewGuid();
        Guid? owner = agentOwnedSecond ? scenario.Backup.Agent.AgentId : null;
        var executionLocation = agentOwnedSecond ? "Agent" : "Backend";
        var secondTarget = agentOwnedSecond ? StorageProviderTypes.Local : secondConnection.Id.ToString("D");
        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE backup_replicas SET "StorageProvider" = 'sftp', "StorageTarget" = {firstConnection.Id.ToString("D")},
                    "StorageConnectionId" = {firstConnection.Id}, "Key" = 'automatic-a'
                WHERE "Id" = {scenario.ReplicaId}
                """);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO backup_replicas ("Id", "TenantId", "ArtifactId", "StorageProvider", "StorageTarget", "StorageConnectionId", "Key",
                    "SizeBytes", "Checksum", "ChecksumAlgorithm", "VerificationState", "VerificationMethod", "Status", "ExecutionLocation",
                    "OwningAgentId", "VerifiedAt", "CreatedAt", "DeleteAttempts")
                SELECT {secondId}, "TenantId", "ArtifactId", {secondProvider}, {secondTarget}, {secondConnection.Id}, 'automatic-b',
                    "SizeBytes", "Checksum", "ChecksumAlgorithm", 'Verified', 'ServerSideChecksum', 'Available', {executionLocation},
                    {owner}, "VerifiedAt", "CreatedAt", 0
                FROM backup_replicas WHERE "Id" = {scenario.ReplicaId}
                """);
        }
        using var heartbeat = await scenario.World.HeartbeatAsync(scenario.Backup.Agent);
        Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        return (scenario.ReplicaId, secondId);
    }

    private static Task<HttpResponseMessage> AgentAsync(DownloadApiScenario scenario, Guid sessionId, string operation, object body) =>
        scenario.World.SendAgentAsync(HttpMethod.Post, $"/api/agent/downloads/{sessionId}/{operation}",
            scenario.Backup.Agent.CredentialId, scenario.Backup.Agent.Secret, body: body);

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AutomaticDownloadSwitchesToHealthyCopyWhenAgentReportsMissingObject(bool agentOwnedSecond, bool offerBeforeFailure)
    {
        await using var scenario = await DownloadApiScenario.CreateAsync(fixture);
        var (firstId, secondId) = await TwoDirectReplicasAsync(scenario, agentOwnedSecond);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var created = AgentWorld.ReadJson(prepared);
        Assert.True(created.GetProperty("direct").GetBoolean());
        var sessionId = created.GetProperty("sessionId").GetGuid();
        var url = created.GetProperty("downloadUrl").GetString()!;
        if (offerBeforeFailure)
        {
            using var offer = await scenario.Admin.SendAsync(HttpMethod.Post, url, new { sdp = Sdp });
            Assert.Equal(HttpStatusCode.OK, offer.StatusCode);
        }

        var firstTask = await DownloadAgentApiTests.ClaimAsync(scenario);
        Assert.Equal("automatic-a", firstTask.GetProperty("storageKey").GetString());
        var firstLease = firstTask.GetProperty("leaseToken").GetGuid();
        using var queuedPreparation = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { });
        Assert.Equal(HttpStatusCode.OK, queuedPreparation.StatusCode);
        var queuedId = AgentWorld.ReadJson(queuedPreparation).GetProperty("sessionId").GetGuid();
        var tenant = scenario.Backup.Backup.Setup.Tenant.Id;
        Assert.Equal(firstId, (await scenario.Store().GetAsync(tenant, queuedId, default))!.ReplicaId);
        using var failed = await AgentAsync(scenario, sessionId, "complete", new { leaseToken = firstLease, status = "Failed", failureCode = DownloadAgentFailureCodes.SourceMissing });
        Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);

        var session = await scenario.Store().GetAsync(scenario.Backup.Backup.Setup.Tenant.Id, sessionId, default);
        Assert.NotNull(session);
        Assert.Equal(secondId, session.ReplicaId);
        Assert.Equal("automatic-b", session.Key);
        Assert.Equal(DownloadState.Preparing, session.State);
        Assert.Null(session.LeaseOwner);

        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            var first = await context.BackupReplicas.SingleAsync(r => r.Id == firstId);
            Assert.Equal("Failed", first.VerificationState);
            Assert.Equal("ObjectMissing", first.VerificationMethod);
        }
        using var browserAfterSwitch = await scenario.Admin.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, browserAfterSwitch.StatusCode);
        Assert.Null(AgentWorld.ReadJson(browserAfterSwitch).GetProperty("sdp").GetString());

        var secondTask = await DownloadAgentApiTests.ClaimAsync(scenario);
        Assert.Equal(sessionId, secondTask.GetProperty("sessionId").GetGuid());
        Assert.Equal("automatic-b", secondTask.GetProperty("storageKey").GetString());
        var secondLease = secondTask.GetProperty("leaseToken").GetGuid();
        Assert.NotEqual(firstLease, secondLease);
        if (!offerBeforeFailure)
        {
            using var offer = await scenario.Admin.SendAsync(HttpMethod.Post, url, new { sdp = Sdp });
            Assert.Equal(HttpStatusCode.OK, offer.StatusCode);
        }
        using var answer = await AgentAsync(scenario, sessionId, "signal", new { leaseToken = secondLease, sdp = Sdp });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        using var browserAnswer = await scenario.Admin.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, browserAnswer.StatusCode);
        Assert.Equal(Sdp, AgentWorld.ReadJson(browserAnswer).GetProperty("sdp").GetString());
        using var completed = await AgentAsync(scenario, sessionId, "complete", new
        {
            leaseToken = secondLease, status = "Completed", transferredBytes = scenario.Bytes.Length, checksum = scenario.Checksum
        });
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        Assert.Equal(DownloadState.Completed, (await scenario.Store().GetAsync(scenario.Backup.Backup.Setup.Tenant.Id, sessionId, default))!.State);
        using var pollAfterCompletion = await scenario.World.PollAsync(scenario.Backup.Agent);
        Assert.Equal(HttpStatusCode.OK, pollAfterCompletion.StatusCode);
        var queued = (await scenario.Store().GetAsync(tenant, queuedId, default))!;
        Assert.Equal(secondId, queued.ReplicaId);
    }

    [Fact]
    public async Task ExplicitlyChosenReplicaIsNotReplacedSilently()
    {
        await using var scenario = await DownloadApiScenario.CreateAsync(fixture);
        var (firstId, _) = await TwoDirectReplicasAsync(scenario);
        using var prepared = await scenario.CreateRawAsync(replicaId: firstId);
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var created = AgentWorld.ReadJson(prepared);
        var sessionId = created.GetProperty("sessionId").GetGuid();
        var url = created.GetProperty("downloadUrl").GetString()!;
        using var offer = await scenario.Admin.SendAsync(HttpMethod.Post, url, new { sdp = Sdp });
        Assert.Equal(HttpStatusCode.OK, offer.StatusCode);
        var task = await DownloadAgentApiTests.ClaimAsync(scenario);
        var lease = task.GetProperty("leaseToken").GetGuid();
        using var failed = await AgentAsync(scenario, sessionId, "complete", new { leaseToken = lease, status = "Failed", failureCode = DownloadAgentFailureCodes.SourceMissing });
        Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);
        var session = (await scenario.Store().GetAsync(scenario.Backup.Backup.Setup.Tenant.Id, sessionId, default))!;
        Assert.Equal(DownloadState.Failed, session.State);
        Assert.Equal(firstId, session.ReplicaId);
        Assert.Equal(DownloadAgentFailureCodes.SourceMissing, session.FailureCode);
        using var browser = await scenario.Admin.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, browser.StatusCode);
        Assert.Equal(DownloadAgentFailureCodes.SourceMissing, AgentWorld.ReadJson(browser).GetProperty("error").GetString());
    }

    [Fact]
    public async Task AutomaticDownloadTriesEachCopyOnceAndShowsExactMessageWhenNoneIsLeft()
    {
        await using var scenario = await DownloadApiScenario.CreateAsync(fixture);
        var (_, secondId) = await TwoDirectReplicasAsync(scenario);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var created = AgentWorld.ReadJson(prepared);
        var sessionId = created.GetProperty("sessionId").GetGuid();
        var url = created.GetProperty("downloadUrl").GetString()!;
        using var offer = await scenario.Admin.SendAsync(HttpMethod.Post, url, new { sdp = Sdp });
        Assert.Equal(HttpStatusCode.OK, offer.StatusCode);

        var firstTask = await DownloadAgentApiTests.ClaimAsync(scenario);
        Assert.Equal("automatic-a", firstTask.GetProperty("storageKey").GetString());
        using var firstFailure = await AgentAsync(scenario, sessionId, "complete", new
        {
            leaseToken = firstTask.GetProperty("leaseToken").GetGuid(), status = "Failed", failureCode = DownloadAgentFailureCodes.SourceMissing
        });
        Assert.Equal(HttpStatusCode.NoContent, firstFailure.StatusCode);

        var secondTask = await DownloadAgentApiTests.ClaimAsync(scenario);
        Assert.Equal("automatic-b", secondTask.GetProperty("storageKey").GetString());
        using var secondFailure = await AgentAsync(scenario, sessionId, "complete", new
        {
            leaseToken = secondTask.GetProperty("leaseToken").GetGuid(), status = "Failed", failureCode = DownloadAgentFailureCodes.IntegrityMismatch
        });
        Assert.Equal(HttpStatusCode.NoContent, secondFailure.StatusCode);

        var session = (await scenario.Store().GetAsync(scenario.Backup.Backup.Setup.Tenant.Id, sessionId, default))!;
        Assert.Equal(DownloadState.Failed, session.State);
        Assert.Equal(DownloadAgentFailureCodes.IntegrityMismatch, session.FailureCode);
        Assert.Equal(secondId, session.ReplicaId);
        using var browser = await scenario.Admin.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, browser.StatusCode);
        Assert.Equal(DownloadAgentFailureCodes.IntegrityMismatch, AgentWorld.ReadJson(browser).GetProperty("error").GetString());
        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            var replicas = await context.BackupReplicas.Where(r => r.TenantId == scenario.Backup.Backup.Setup.Tenant.Id && r.ArtifactId == scenario.Accepted.ArtifactId).ToListAsync();
            Assert.All(replicas, replica => Assert.Equal("Failed", replica.VerificationState));
            Assert.Equal(BackupReplica.MissingVerificationMethod, replicas.Single(r => r.Id == scenario.ReplicaId).VerificationMethod);
            Assert.Equal(BackupReplica.DamagedVerificationMethod, replicas.Single(r => r.Id == secondId).VerificationMethod);
        }
    }

    [Fact]
    public async Task AutomaticDownloadFallsBackToHealthyCentralCopyWhenAgentCopyIsMissing()
    {
        await using var scenario = await DownloadApiScenario.CreateAsync(fixture);
        var tenant = scenario.Backup.Backup.Setup.Tenant.Id;
        var connection = new StorageConnection(Guid.NewGuid(), tenant, "Automatic fallback external S3", StorageProviderTypes.S3,
            StorageOwnership.TenantManaged, new Dictionary<string, string>(), false, scenario.Backup.Clock.GetUtcNow());
        var externalReplicaId = Guid.NewGuid();
        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            context.StorageConnections.Add(connection);
            await context.SaveChangesAsync();
        }
        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO backup_replicas ("Id", "TenantId", "ArtifactId", "StorageProvider", "StorageTarget", "StorageConnectionId", "Key",
                    "SizeBytes", "Checksum", "ChecksumAlgorithm", "VerificationState", "VerificationMethod", "Status", "ExecutionLocation",
                    "OwningAgentId", "VerifiedAt", "CreatedAt", "DeleteAttempts")
                SELECT {externalReplicaId}, "TenantId", "ArtifactId", 's3', {connection.Id.ToString("D")}, {connection.Id}, 'automatic-external',
                    "SizeBytes", "Checksum", "ChecksumAlgorithm", 'Verified', 'ServerSideChecksum', 'Available', 'Backend',
                    NULL, "VerifiedAt", "CreatedAt", 0
                FROM backup_replicas WHERE "Id" = {scenario.ReplicaId}
                """);
        }
        await DownloadAgentApiTests.MakeOnlineAsync(scenario);

        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_replicas SET \"VerificationState\" = 'Failed', \"VerificationMethod\" = 'ReadBack', \"VerifiedAt\" = NULL WHERE \"Id\" = {scenario.ReplicaId}");
        }
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var created = AgentWorld.ReadJson(prepared);
        Assert.True(created.GetProperty("direct").GetBoolean());
        var sessionId = created.GetProperty("sessionId").GetGuid();
        var url = created.GetProperty("downloadUrl").GetString()!;
        using var offer = await scenario.Admin.SendAsync(HttpMethod.Post, url, new { sdp = Sdp });
        Assert.Equal(HttpStatusCode.OK, offer.StatusCode);
        var task = await DownloadAgentApiTests.ClaimAsync(scenario);
        Assert.Equal("automatic-external", task.GetProperty("storageKey").GetString());

        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_replicas SET \"VerificationState\" = 'Verified', \"VerifiedAt\" = now() WHERE \"Id\" = {scenario.ReplicaId}");
        }
        using var failed = await AgentAsync(scenario, sessionId, "complete", new
        {
            leaseToken = task.GetProperty("leaseToken").GetGuid(), status = "Failed", failureCode = DownloadAgentFailureCodes.SourceMissing
        });
        Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);

        var session = (await scenario.Store().GetAsync(tenant, sessionId, default))!;
        Assert.Equal(DownloadState.Ready, session.State);
        Assert.Null(session.AgentId);
        Assert.Equal(scenario.ReplicaId, session.ReplicaId);
        using var lateOffer = await scenario.Admin.SendAsync(HttpMethod.Post, url, new { sdp = Sdp }, headers: [new("X-Download-Signal", "1")]);
        Assert.Equal(HttpStatusCode.OK, lateOffer.StatusCode);
        Assert.Null(AgentWorld.ReadJson(lateOffer).GetProperty("sdp").GetString());
        using var poll = await scenario.Admin.SendAsync(HttpMethod.Get, url, headers: [new("X-Download-Signal", "1")]);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        Assert.Null(AgentWorld.ReadJson(poll).GetProperty("sdp").GetString());
        Assert.Equal(DownloadState.Ready, (await scenario.Store().GetAsync(tenant, sessionId, default))!.State);
        using var browser = await scenario.Admin.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, browser.StatusCode);
        Assert.Equal("application/octet-stream", browser.Content.Headers.ContentType!.MediaType);
        Assert.Equal(scenario.Bytes, await browser.Content.ReadAsByteArrayAsync());
        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            Assert.Equal(BackupReplica.MissingVerificationMethod, (await context.BackupReplicas.SingleAsync(r => r.Id == externalReplicaId)).VerificationMethod);
        }
    }
}

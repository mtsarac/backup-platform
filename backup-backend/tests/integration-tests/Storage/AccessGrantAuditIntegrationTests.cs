using System.Net;
using System.Text.Json;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class AccessGrantAuditIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private sealed record Arrangement(BackupApiScenario Scenario, Guid ConnectionId, Guid RunId, TaskClaim Claim);

    private async Task<Arrangement> ArrangeAsync(string provider)
    {
        var scenario = await BackupApiScenario.CreateAsync(fixture);
        var connectionId = Guid.NewGuid();
        await using (var db = fixture.CreatePlatformContext())
        {
            var connection = new StorageConnection(connectionId, scenario.Setup.Tenant.Id, $"Direct {provider}", provider,
                StorageOwnership.TenantManaged, "tenant", new Dictionary<string, string>
                {
                    ["share"] = "backups",
                    ["host"] = "sftp.example.internal",
                    ["port"] = "22",
                    ["username"] = "backup-user",
                    ["authenticationType"] = "password",
                    ["remoteBaseDirectory"] = "/backups",
                    ["hostKeyFingerprint"] = "SHA256:dGVzdC1maW5nZXJwcmludC1mb3ItZGlyZWN0"
                }, false, DateTimeOffset.UtcNow);
            db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), new TenantId(scenario.Agent.TenantId),
                $"storage.{provider}", CapabilitySupport.Supported, null, "test", DateTimeOffset.UtcNow));
            connection.AttachSecret($"sc-{connectionId:N}-{provider}", ["password"], DateTimeOffset.UtcNow);
            db.StorageConnections.Add(connection);
            await db.SaveChangesAsync();
        }

        var secrets = scenario.World.Factory.Services.GetRequiredService<ISecretStore>();
        await secrets.SetAsync(new SecretReference($"sc-{connectionId:N}-{provider}"),
            new SecretValue("{\"password\":\"sftp-direct-pass\"}"), default);

        using var created = await scenario.CreateJobRawAsync(new
        {
            name = $"Grant audit {provider}", agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Database = "master", Host = "sql-server", IntegratedSecurity = true,
                Destinations = [BackupTestDestinations.Direct(provider, connectionId, primary: true)],
                EncryptionPolicy = "Off"
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var runId = await scenario.StartRunAsync(jobId);
        var claim = await scenario.ClaimAsync();
        return new Arrangement(scenario, connectionId, runId, claim);
    }

    private static async Task<HttpResponseMessage> AccessAsync(Arrangement arrangement, Guid lease, Guid? destination)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/tasks/{arrangement.Claim.AttemptId}/storage/access");
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(arrangement.Scenario.Agent.CredentialId, arrangement.Scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.DestinationHeader, (destination ?? arrangement.ConnectionId).ToString("D"));
        return await arrangement.Scenario.World.Anonymous.SendAsync(request);
    }

    private async Task<IReadOnlyList<AuditEvent>> AuditsAsync(Arrangement arrangement, string action)
    {
        await using var db = fixture.CreatePlatformContext();
        return await db.AuditEvents.AsNoTracking()
            .Where(entry => entry.TenantId == arrangement.Scenario.Setup.Tenant.Id && entry.Action == action)
            .OrderBy(entry => entry.At).ToListAsync();
    }

    private static JsonElement Details(AuditEvent entry) => JsonDocument.Parse(entry.DetailsJson).RootElement;

    [Fact]
    public async Task AccessIssuanceAndRefusalsAreAuditedWithAttributionAndNoBearerMaterial()
    {
        var arrangement = await ArrangeAsync("sftp");
        await using var scenario = arrangement.Scenario;

        using (var issued = await AccessAsync(arrangement, arrangement.Claim.LeaseToken, null))
        {
            Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
            Assert.Equal("sftp-direct-pass", AgentWorld.ReadJson(issued).GetProperty("password").GetString());
        }

        using (var wrongLease = await AccessAsync(arrangement, Guid.NewGuid(), null))
            Assert.Equal(HttpStatusCode.Conflict, wrongLease.StatusCode);
        using (var wrongDestination = await AccessAsync(arrangement, arrangement.Claim.LeaseToken, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Conflict, wrongDestination.StatusCode);

        await using (var db = fixture.CreatePlatformContext())
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE backup_run_attempts SET \"LeaseExpiresAt\" = {DateTimeOffset.UtcNow.AddMinutes(-1)} WHERE \"Id\" = {arrangement.Claim.AttemptId}");
        using (var expired = await AccessAsync(arrangement, arrangement.Claim.LeaseToken, null))
            Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);

        var issuedRecords = await AuditsAsync(arrangement, AuditActions.AgentAccessGrantIssued);
        var issuedRecord = Assert.Single(issuedRecords);
        var issuedDetails = Details(issuedRecord);
        Assert.Equal("Backup", issuedDetails.GetProperty("operation").GetString());
        Assert.Equal(arrangement.Scenario.Agent.AgentId.ToString("D"), issuedDetails.GetProperty("agentId").GetString());
        Assert.Equal(arrangement.ConnectionId.ToString("D"), issuedDetails.GetProperty("destinationConnectionId").GetString());
        Assert.Equal(arrangement.RunId.ToString("D"), issuedDetails.GetProperty("runId").GetString());
        Assert.NotEqual(JsonValueKind.Null, issuedDetails.GetProperty("expiresAt").ValueKind);
        Assert.DoesNotContain("sftp-direct-pass", issuedRecord.DetailsJson);
        Assert.DoesNotContain("password", issuedRecord.DetailsJson);
        Assert.DoesNotContain("http", issuedRecord.DetailsJson);

        var refusalReasons = (await AuditsAsync(arrangement, AuditActions.AgentAccessGrantRefused))
            .Select(entry => Details(entry).GetProperty("reason").GetString()).ToList();
        Assert.Equal(new string?[] { "LeaseConflict", "DestinationMismatch", "Expiry" }, refusalReasons);
    }

    [Fact]
    public async Task SmbFeatureDisabledRefusalIsAuditedBeforeAnyCredentialIsResolved()
    {
        var arrangement = await ArrangeAsync("smb");
        await using var scenario = arrangement.Scenario;
        scenario.World.Factory.Services.GetRequiredService<IConfiguration>()["Features:smb"] = "false";

        using var response = await AccessAsync(arrangement, arrangement.Claim.LeaseToken, null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("feature_disabled", AgentWorld.ReadJson(response).GetProperty("error").GetString());
        var refusal = Assert.Single(await AuditsAsync(arrangement, AuditActions.AgentAccessGrantRefused));
        Assert.Equal("FeatureDisabled", Details(refusal).GetProperty("reason").GetString());
        Assert.Empty(await AuditsAsync(arrangement, AuditActions.AgentAccessGrantIssued));
    }
}

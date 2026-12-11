using System.Net;
using System.Text.Json;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupShareApiIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static async Task<(BackupApiScenario Scenario, Guid ArtifactId)> SetupScenarioWithArtifactAsync(PostgreSqlFixture fixture)
    {
        var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);
        var claim = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(claim);

        using var completed = await scenario.CompleteRawAsync(claim, scenario.SuccessRequest(claim));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);

        await using var context = fixture.CreatePlatformContext();
        var artifact = await context.BackupArtifacts
            .Include(a => a.Replicas)
            .SingleAsync(a => a.TenantId == scenario.Setup.Tenant.Id && a.AttemptId == claim.AttemptId);

        return (scenario, artifact.Id);
    }

    [Fact]
    public async Task CreateShare_DefaultDuration24Hours_AndAuditRecorded()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            var requestBody = new { reason = "Investigate production anomaly" };
            using var response = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                requestBody);

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var share = AgentWorld.ReadJson(response);

            var shareId = share.GetProperty("id").GetGuid();
            Assert.NotEqual(Guid.Empty, shareId);
            Assert.Equal(scenario.Setup.Tenant.Id.Value, share.GetProperty("tenantId").GetGuid());
            Assert.Equal(artifactId, share.GetProperty("artifactId").GetGuid());
            Assert.Equal(scenario.Setup.Account.UserId.Value, share.GetProperty("createdByUserId").GetGuid());
            Assert.Equal("UserAdmin", share.GetProperty("createdByRole").GetString());
            Assert.Equal("Investigate production anomaly", share.GetProperty("reason").GetString());
            Assert.Equal("Active", share.GetProperty("status").GetString());

            var createdAt = share.GetProperty("createdAtUtc").GetDateTimeOffset();
            var expiresAt = share.GetProperty("expiresAtUtc").GetDateTimeOffset();
            Assert.Equal(TimeSpan.FromHours(24), expiresAt - createdAt);

            await using var context = fixture.CreatePlatformContext();
            var audit = await context.AuditEvents
                .AsNoTracking()
                .SingleOrDefaultAsync(e => e.Action == AuditActions.BackupShareCreated && e.TargetId == shareId.ToString("D"));

            Assert.NotNull(audit);
            Assert.Equal(scenario.Setup.Tenant.Id, audit.TenantId);
            Assert.Equal(scenario.Setup.Account.UserId, audit.ActorUserId);
            Assert.Equal(AuditActorKind.UserAdmin, audit.ActorKind);

            using var details = JsonDocument.Parse(audit.DetailsJson);
            Assert.Equal(scenario.Setup.Account.UserId.ToString(), details.RootElement.GetProperty("actor").GetString());
            Assert.Equal("UserAdmin", details.RootElement.GetProperty("role").GetString());
            Assert.Equal(scenario.Setup.Tenant.Id.Value.ToString("D"), details.RootElement.GetProperty("tenant").GetString());
            Assert.Equal(artifactId.ToString("D"), details.RootElement.GetProperty("artifact").GetString());
            Assert.Equal("Investigate production anomaly", details.RootElement.GetProperty("reason").GetString());
            Assert.Equal(expiresAt.ToString("o"), details.RootElement.GetProperty("expiry").GetString());
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(73)]
    [InlineData(100)]
    public async Task CreateShare_RejectsInvalidDuration(int hours)
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            var requestBody = new { durationHours = hours };
            using var response = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                requestBody);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var body = AgentWorld.ReadJson(response);
            Assert.Equal("invalid_duration", body.GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task CreateShare_PreconditionCheck_RejectsWhenNoDownloadableReplica()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            await using (var context = fixture.CreatePlatformContext())
            {
                var replica = await context.BackupReplicas.SingleAsync(r => r.ArtifactId == artifactId);
                replica.RequestDelete(scenario.Clock.GetUtcNow(), BackupDeleteReason.RetentionExpired, TimeSpan.Zero, null);
                await context.SaveChangesAsync();
            }

            using var response = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 48 });

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = AgentWorld.ReadJson(response);
            Assert.Equal("no_downloadable_replica", body.GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task TenantIsolation_ForeignArtifactAndShareReturnNotFound()
    {
        var (scenarioA, artifactA) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenarioA)
        {
            var tenantB = await scenarioA.World.CreateTenantAsync();

            using var foreignArtifactProbe = await tenantB.Admin.SendAsync(
                HttpMethod.Post,
                $"{BackupApiScenario.RootOf(tenantB)}/backup-artifacts/{artifactA}/shares",
                new { durationHours = 24 });
            Assert.Equal(HttpStatusCode.NotFound, foreignArtifactProbe.StatusCode);

            using var createShareResponse = await scenarioA.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenarioA.Root}/backup-artifacts/{artifactA}/shares",
                new { durationHours = 24 });
            Assert.Equal(HttpStatusCode.Created, createShareResponse.StatusCode);
            var shareId = AgentWorld.ReadJson(createShareResponse).GetProperty("id").GetGuid();

            using var foreignShareProbe = await tenantB.Admin.GetAsync(
                $"{BackupApiScenario.RootOf(tenantB)}/backup-shares/{shareId}");
            Assert.Equal(HttpStatusCode.NotFound, foreignShareProbe.StatusCode);

            using var missingShareProbe = await tenantB.Admin.GetAsync(
                $"{BackupApiScenario.RootOf(tenantB)}/backup-shares/{Guid.NewGuid()}");
            Assert.Equal(HttpStatusCode.NotFound, missingShareProbe.StatusCode);

            var nonMember = await scenarioA.SessionAsync(member: false);
            using var forbiddenList = await nonMember.GetAsync($"{scenarioA.Root}/backup-shares");
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenList.StatusCode);
        }
    }

    [Fact]
    public async Task MultipleSharesPerArtifact_CoexistAndListCorrectly()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            using var response1 = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 12, reason = "Share 1" });
            Assert.Equal(HttpStatusCode.Created, response1.StatusCode);
            var shareId1 = AgentWorld.ReadJson(response1).GetProperty("id").GetGuid();

            using var response2 = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 48, reason = "Share 2" });
            Assert.Equal(HttpStatusCode.Created, response2.StatusCode);
            var shareId2 = AgentWorld.ReadJson(response2).GetProperty("id").GetGuid();

            Assert.NotEqual(shareId1, shareId2);

            using var artifactSharesResponse = await scenario.Admin.GetAsync(
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares");
            Assert.Equal(HttpStatusCode.OK, artifactSharesResponse.StatusCode);
            var artifactSharesDoc = AgentWorld.ReadJson(artifactSharesResponse);
            var listForArtifact = artifactSharesDoc.EnumerateArray().ToList();
            Assert.Equal(2, listForArtifact.Count);

            using var tenantSharesResponse = await scenario.Admin.GetAsync(
                $"{scenario.Root}/backup-shares");
            Assert.Equal(HttpStatusCode.OK, tenantSharesResponse.StatusCode);
            var tenantSharesDoc = AgentWorld.ReadJson(tenantSharesResponse);
            var listForTenant = tenantSharesDoc.EnumerateArray().ToList();
            Assert.True(listForTenant.Count >= 2);

            using var detailResponse = await scenario.Admin.GetAsync(
                $"{scenario.Root}/backup-shares/{shareId1}");
            Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
            var detailDoc = AgentWorld.ReadJson(detailResponse);
            Assert.Equal(shareId1, detailDoc.GetProperty("id").GetGuid());
            Assert.Equal("Share 1", detailDoc.GetProperty("reason").GetString());
            Assert.Equal("Active", detailDoc.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task PlatformAdmin_CanCreateShareAcrossTenants_WithAuditMarking_AndVisibleToTenantUserAdmin()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            var platformAccount = await scenario.World.SeedUserAsync(platformAdmin: true);
            var platformSession = await scenario.World.SignInAsync(platformAccount);

            using var userAdminListAttempt = await scenario.Admin.GetAsync("/api/platform/backup-shares");
            Assert.Equal(HttpStatusCode.Forbidden, userAdminListAttempt.StatusCode);

            using var userAdminCreateAttempt = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                "/api/platform/backup-shares",
                new
                {
                    tenantId = scenario.Setup.Tenant.Id.Value,
                    artifactId,
                    durationHours = 24,
                    reason = "Unauthorized creation attempt"
                });
            Assert.Equal(HttpStatusCode.Forbidden, userAdminCreateAttempt.StatusCode);

            var createRequest = new
            {
                tenantId = scenario.Setup.Tenant.Id.Value,
                artifactId,
                durationHours = 24,
                reason = "Platform investigation"
            };
            using var createResponse = await platformSession.SendAsync(
                HttpMethod.Post,
                "/api/platform/backup-shares",
                createRequest);

            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var createdShare = AgentWorld.ReadJson(createResponse);
            var shareId = createdShare.GetProperty("id").GetGuid();
            Assert.NotEqual(Guid.Empty, shareId);
            Assert.Equal(scenario.Setup.Tenant.Id.Value, createdShare.GetProperty("tenantId").GetGuid());
            Assert.Equal(artifactId, createdShare.GetProperty("artifactId").GetGuid());
            Assert.Equal(platformAccount.UserId.Value, createdShare.GetProperty("createdByUserId").GetGuid());
            Assert.Equal("PlatformAdmin", createdShare.GetProperty("createdByRole").GetString());
            Assert.Equal("Active", createdShare.GetProperty("status").GetString());
            Assert.Equal("Platform investigation", createdShare.GetProperty("reason").GetString());

            await using var context = fixture.CreatePlatformContext();
            var audit = await context.AuditEvents
                .AsNoTracking()
                .SingleOrDefaultAsync(e => e.Action == AuditActions.BackupShareCreated && e.TargetId == shareId.ToString("D"));

            Assert.NotNull(audit);
            Assert.Equal(AuditActorKind.PlatformAdmin, audit.ActorKind);
            Assert.Equal(platformAccount.UserId, audit.ActorUserId);
            Assert.Equal(scenario.Setup.Tenant.Id, audit.TenantId);

            using var details = JsonDocument.Parse(audit.DetailsJson);
            Assert.Equal("PlatformAdmin", details.RootElement.GetProperty("role").GetString());
            Assert.Equal("PlatformAdmin", details.RootElement.GetProperty("actorRole").GetString());
            Assert.Equal(platformAccount.UserId.ToString(), details.RootElement.GetProperty("actor").GetString());
            Assert.Equal(scenario.Setup.Tenant.Id.Value.ToString("D"), details.RootElement.GetProperty("tenant").GetString());

            using var listAllResponse = await platformSession.GetAsync("/api/platform/backup-shares");
            Assert.Equal(HttpStatusCode.OK, listAllResponse.StatusCode);
            var allShares = AgentWorld.ReadJson(listAllResponse).EnumerateArray().ToList();
            Assert.Contains(allShares, s => s.GetProperty("id").GetGuid() == shareId);

            using var listTenantResponse = await platformSession.GetAsync($"/api/platform/backup-shares?tenantId={scenario.Setup.Tenant.Id.Value}");
            Assert.Equal(HttpStatusCode.OK, listTenantResponse.StatusCode);
            var tenantShares = AgentWorld.ReadJson(listTenantResponse).EnumerateArray().ToList();
            Assert.All(tenantShares, s => Assert.Equal(scenario.Setup.Tenant.Id.Value, s.GetProperty("tenantId").GetGuid()));
            Assert.Contains(tenantShares, s => s.GetProperty("id").GetGuid() == shareId);

            using var emptyTenantResponse = await platformSession.GetAsync($"/api/platform/backup-shares?tenantId={Guid.NewGuid()}");
            Assert.Equal(HttpStatusCode.OK, emptyTenantResponse.StatusCode);
            Assert.Empty(AgentWorld.ReadJson(emptyTenantResponse).EnumerateArray());

            using var listActiveResponse = await platformSession.GetAsync("/api/platform/backup-shares?status=Active");
            Assert.Equal(HttpStatusCode.OK, listActiveResponse.StatusCode);
            var activeShares = AgentWorld.ReadJson(listActiveResponse).EnumerateArray().ToList();
            Assert.Contains(activeShares, s => s.GetProperty("id").GetGuid() == shareId);

            using var listExpiredResponse = await platformSession.GetAsync("/api/platform/backup-shares?status=Expired");
            Assert.Equal(HttpStatusCode.OK, listExpiredResponse.StatusCode);
            var expiredShares = AgentWorld.ReadJson(listExpiredResponse).EnumerateArray().ToList();
            Assert.DoesNotContain(expiredShares, s => s.GetProperty("id").GetGuid() == shareId);

            using var platformDetailResponse = await platformSession.GetAsync($"/api/platform/backup-shares/{shareId}");
            Assert.Equal(HttpStatusCode.OK, platformDetailResponse.StatusCode);
            var platformDetail = AgentWorld.ReadJson(platformDetailResponse);
            Assert.Equal(shareId, platformDetail.GetProperty("id").GetGuid());
            Assert.Equal("PlatformAdmin", platformDetail.GetProperty("createdByRole").GetString());

            using var tenantUserAdminListResponse = await scenario.Admin.GetAsync($"{scenario.Root}/backup-shares");
            Assert.Equal(HttpStatusCode.OK, tenantUserAdminListResponse.StatusCode);
            var visibleShares = AgentWorld.ReadJson(tenantUserAdminListResponse).EnumerateArray().ToList();
            var platformCreatedInTenantView = Assert.Single(visibleShares, s => s.GetProperty("id").GetGuid() == shareId);
            Assert.Equal("PlatformAdmin", platformCreatedInTenantView.GetProperty("createdByRole").GetString());
            Assert.Equal(platformAccount.UserId.Value, platformCreatedInTenantView.GetProperty("createdByUserId").GetGuid());
        }
    }

    [Fact]
    public async Task ExtendShare_Within72Hours_AuditedAndUpdated()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            using var createResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 24, reason = "Initial share" });
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var shareId = AgentWorld.ReadJson(createResponse).GetProperty("id").GetGuid();

            using var extendResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/extend",
                new { durationHours = 48 });
            Assert.Equal(HttpStatusCode.OK, extendResponse.StatusCode);
            var extended = AgentWorld.ReadJson(extendResponse);

            var createdAt = extended.GetProperty("createdAtUtc").GetDateTimeOffset();
            var newExpiry = extended.GetProperty("expiresAtUtc").GetDateTimeOffset();
            Assert.Equal(TimeSpan.FromHours(48), newExpiry - createdAt);
            Assert.Equal("Active", extended.GetProperty("status").GetString());

            await using var context = fixture.CreatePlatformContext();
            var audit = await context.AuditEvents
                .AsNoTracking()
                .SingleOrDefaultAsync(e => e.Action == AuditActions.BackupShareExtended && e.TargetId == shareId.ToString("D"));

            Assert.NotNull(audit);
            Assert.Equal(scenario.Setup.Tenant.Id, audit.TenantId);
            Assert.Equal(scenario.Setup.Account.UserId, audit.ActorUserId);
            Assert.Equal(AuditActorKind.UserAdmin, audit.ActorKind);

            using var details = JsonDocument.Parse(audit.DetailsJson);
            Assert.Equal("UserAdmin", details.RootElement.GetProperty("role").GetString());
            Assert.Equal(newExpiry.ToString("o"), details.RootElement.GetProperty("newExpiry").GetString());
            Assert.Equal("extended", details.RootElement.GetProperty("result").GetString());
        }
    }

    [Fact]
    public async Task ExtendShare_CannotShortenOrExceed72Hours()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            using var createResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 24 });
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var shareId = AgentWorld.ReadJson(createResponse).GetProperty("id").GetGuid();

            using var shortenResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/extend",
                new { durationHours = 12 });
            Assert.Equal(HttpStatusCode.BadRequest, shortenResponse.StatusCode);
            var shortenErr = AgentWorld.ReadJson(shortenResponse);
            Assert.Equal("cannot_shorten", shortenErr.GetProperty("error").GetString());

            using var exceedResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/extend",
                new { durationHours = 80 });
            Assert.Equal(HttpStatusCode.BadRequest, exceedResponse.StatusCode);
        }
    }

    [Theory]
    [InlineData("{\"additionalHours\":2000000000}")]
    [InlineData("{\"extension\":\"10675199.02:48:05.4775807\"}")]
    public async Task ExtendShare_HugeExtensionIsRefusedNotServerError(string body)
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            using var createResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 24 });
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var shareId = AgentWorld.ReadJson(createResponse).GetProperty("id").GetGuid();

            using var response = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/extend",
                JsonDocument.Parse(body).RootElement);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("duration_exceeded", AgentWorld.ReadJson(response).GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task RevokeShare_DurableState_AuditedAndCannotReactivate()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            using var createResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 24 });
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var shareId = AgentWorld.ReadJson(createResponse).GetProperty("id").GetGuid();

            using var revokeResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/revoke",
                new { reason = "Inspection complete" });
            Assert.Equal(HttpStatusCode.OK, revokeResponse.StatusCode);
            var revoked = AgentWorld.ReadJson(revokeResponse);

            Assert.Equal("Revoked", revoked.GetProperty("status").GetString());
            Assert.NotNull(revoked.GetProperty("revokedAtUtc").GetString());
            Assert.Equal(scenario.Setup.Account.UserId.Value, revoked.GetProperty("revokedByUserId").GetGuid());

            await using var context = fixture.CreatePlatformContext();
            var audit = await context.AuditEvents
                .AsNoTracking()
                .SingleOrDefaultAsync(e => e.Action == AuditActions.BackupShareRevoked && e.TargetId == shareId.ToString("D"));

            Assert.NotNull(audit);
            Assert.Equal(scenario.Setup.Tenant.Id, audit.TenantId);
            Assert.Equal(scenario.Setup.Account.UserId, audit.ActorUserId);
            Assert.Equal(AuditActorKind.UserAdmin, audit.ActorKind);

            using var details = JsonDocument.Parse(audit.DetailsJson);
            Assert.Equal("Inspection complete", details.RootElement.GetProperty("reason").GetString());
            Assert.Equal("revoked", details.RootElement.GetProperty("result").GetString());

            using var extendRevokedResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/extend",
                new { durationHours = 48 });
            Assert.Equal(HttpStatusCode.Conflict, extendRevokedResponse.StatusCode);

            using var revokeAgainResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/revoke",
                new { });
            Assert.Equal(HttpStatusCode.Conflict, revokeAgainResponse.StatusCode);
        }
    }

    [Fact]
    public async Task AuthorizationMatrix_CreatorRole_ActorRole_Action()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            using var uaCreateResp = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 24, reason = "UA created" });
            Assert.Equal(HttpStatusCode.Created, uaCreateResp.StatusCode);
            var uaShareId = AgentWorld.ReadJson(uaCreateResp).GetProperty("id").GetGuid();

            var paAccount = await scenario.World.SeedUserAsync(platformAdmin: true);
            var paSession = await scenario.World.SignInAsync(paAccount);

            var paShareId = Guid.NewGuid();
            await using (var context = fixture.CreatePlatformContext())
            {
                var paShare = new BackupShare(
                    paShareId,
                    scenario.Setup.Tenant.Id,
                    artifactId,
                    paAccount.UserId,
                    UserRole.PlatformAdmin,
                    scenario.Clock.GetUtcNow(),
                    scenario.Clock.GetUtcNow() + TimeSpan.FromHours(24),
                    "PA created");
                context.BackupShares.Add(paShare);
                await context.SaveChangesAsync();
            }

            using var getPaShareResp = await scenario.Admin.GetAsync($"{scenario.Root}/backup-shares/{paShareId}");
            Assert.Equal(HttpStatusCode.OK, getPaShareResp.StatusCode);

            using var uaExtendPaResp = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{paShareId}/extend",
                new { durationHours = 48 });
            Assert.Equal(HttpStatusCode.Forbidden, uaExtendPaResp.StatusCode);

            using var uaRevokePaResp = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{paShareId}/revoke",
                new { });
            Assert.Equal(HttpStatusCode.Forbidden, uaRevokePaResp.StatusCode);

            var otherTenant = await scenario.World.CreateTenantAsync();
            using var crossTenantExtendResp = await otherTenant.Admin.SendAsync(
                HttpMethod.Post,
                $"{BackupApiScenario.RootOf(otherTenant)}/backup-shares/{uaShareId}/extend",
                new { durationHours = 48 });
            Assert.Equal(HttpStatusCode.NotFound, crossTenantExtendResp.StatusCode);

            using var crossTenantRevokeResp = await otherTenant.Admin.SendAsync(
                HttpMethod.Post,
                $"{BackupApiScenario.RootOf(otherTenant)}/backup-shares/{uaShareId}/revoke",
                new { });
            Assert.Equal(HttpStatusCode.NotFound, crossTenantRevokeResp.StatusCode);

            using var paExtendUaResp = await paSession.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{uaShareId}/extend",
                new { durationHours = 48 });
            Assert.Equal(HttpStatusCode.OK, paExtendUaResp.StatusCode);

            using var paExtendPaResp = await paSession.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{paShareId}/extend",
                new { durationHours = 48 });
            Assert.Equal(HttpStatusCode.OK, paExtendPaResp.StatusCode);

            using var paRevokePaResp = await paSession.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{paShareId}/revoke",
                new { reason = "Revoked by platform admin" });
            Assert.Equal(HttpStatusCode.OK, paRevokePaResp.StatusCode);
            Assert.Equal("Revoked", AgentWorld.ReadJson(paRevokePaResp).GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task Revoke_LeavesOtherSharesOfSameArtifactUnchanged()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            using var resp1 = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 24, reason = "Share 1" });
            Assert.Equal(HttpStatusCode.Created, resp1.StatusCode);
            var shareId1 = AgentWorld.ReadJson(resp1).GetProperty("id").GetGuid();

            using var resp2 = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 48, reason = "Share 2" });
            Assert.Equal(HttpStatusCode.Created, resp2.StatusCode);
            var shareId2 = AgentWorld.ReadJson(resp2).GetProperty("id").GetGuid();

            using var revokeResp = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId1}/revoke",
                new { });
            Assert.Equal(HttpStatusCode.OK, revokeResp.StatusCode);

            using var check1 = await scenario.Admin.GetAsync($"{scenario.Root}/backup-shares/{shareId1}");
            Assert.Equal("Revoked", AgentWorld.ReadJson(check1).GetProperty("status").GetString());

            using var check2 = await scenario.Admin.GetAsync($"{scenario.Root}/backup-shares/{shareId2}");
            var share2Doc = AgentWorld.ReadJson(check2);
            Assert.Equal("Active", share2Doc.GetProperty("status").GetString());
            Assert.Null(share2Doc.GetProperty("revokedAtUtc").GetString());
        }
    }

    [Fact]
    public async Task ExtendVsRevoke_RaceCondition_EndsRevokedAndNeverActiveAfterRevoke()
    {
        var (scenario, artifactId) = await SetupScenarioWithArtifactAsync(fixture);
        await using (scenario)
        {
            using var createResponse = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-artifacts/{artifactId}/shares",
                new { durationHours = 24 });
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var shareId = AgentWorld.ReadJson(createResponse).GetProperty("id").GetGuid();

            var extendTask = scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/extend",
                new { durationHours = 48 });

            var revokeTask = scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/revoke",
                new { reason = "Concurrent race revocation" });

            await Task.WhenAll(extendTask, revokeTask);

            using var extendResult = await extendTask;
            using var revokeResult = await revokeTask;

            Assert.Equal(HttpStatusCode.OK, revokeResult.StatusCode);

            using var finalGet = await scenario.Admin.GetAsync($"{scenario.Root}/backup-shares/{shareId}");
            Assert.Equal(HttpStatusCode.OK, finalGet.StatusCode);
            var finalDoc = AgentWorld.ReadJson(finalGet);
            Assert.Equal("Revoked", finalDoc.GetProperty("status").GetString());
            Assert.NotNull(finalDoc.GetProperty("revokedAtUtc").GetString());

            using var postRevokeExtend = await scenario.Admin.SendAsync(
                HttpMethod.Post,
                $"{scenario.Root}/backup-shares/{shareId}/extend",
                new { durationHours = 72 });
            Assert.Equal(HttpStatusCode.Conflict, postRevokeExtend.StatusCode);
        }
    }
}

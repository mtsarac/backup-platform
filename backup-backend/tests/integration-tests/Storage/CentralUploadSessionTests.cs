using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Backups;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Backups;
using System.Net;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Api.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using BackupPlatform.IntegrationTests.Quota;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.ManagedService.Quota;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class CentralUploadSessionTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task OneReservationCannotHaveTwoActiveSessions()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);
        var attempt = await scenario.ClaimAsync();
        var now = DateTimeOffset.UtcNow;
        await AdmissionTestKit.InsertReservationAsync(fixture, scenario.Setup.Tenant.Id, run, 100, now, now.AddHours(1));
        await using var db = fixture.CreatePlatformContext();
        var tenant = scenario.Setup.Tenant.Id.Value;
        var first = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "CreatedAt", "UpdatedAt")
            VALUES ({first}, {tenant}, {attempt.AttemptId}, {run}, 'Open', 'partial', 'final', {now.AddMinutes(1)}, {now}, {now})
            """);
        var second = Guid.NewGuid();
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "CreatedAt", "UpdatedAt")
            VALUES ({second}, {tenant}, {attempt.AttemptId}, {run}, 'Publishing', 'partial2', 'final2', {now.AddMinutes(1)}, {now}, {now})
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
    }


    [Fact]
    public async Task SessionKeepsReservationUntilItIsTerminal()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);
        var attempt = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(attempt);
        var now = DateTimeOffset.UtcNow;
        var tenant = scenario.Setup.Tenant.Id;
        await AdmissionTestKit.InsertReservationAsync(fixture, tenant, run, 100, now, now.AddHours(1));
        await using var db = fixture.CreatePlatformContext();
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "CreatedAt", "UpdatedAt")
            VALUES ({id}, {tenant.Value}, {attempt.AttemptId}, {run}, 'Open', 'partial', 'final', {now.AddHours(1)}, {now}, {now})
            """);
        await using (var expiryScope = scenario.World.Factory.Services.CreateAsyncScope())
        {
            await expiryScope.ServiceProvider.GetRequiredService<IBackupRunPlatformStore>().ExpireStaleAsync(now.AddMinutes(10), CancellationToken.None);
            var current = await db.BackupRunAttempts.AsNoTracking().SingleAsync(row => row.Id == attempt.AttemptId);
            Assert.Equal(BackupStatus.Running, current.Status);
        }
        using var failed = await scenario.FailRawAsync(attempt, "InternalError");
        Assert.True(failed.IsSuccessStatusCode);
        Assert.Null((await db.QuotaReservations.AsNoTracking().SingleAsync(r => r.RunId == run)).ReleasedAt);

        await using var scope = scenario.World.Factory.Services.CreateAsyncScope();
        var usage = scope.ServiceProvider.GetRequiredService<IStorageUsageService>();
        await usage.ReconcileAsync(tenant, null, now.AddHours(2), CancellationToken.None);
        Assert.Null((await db.QuotaReservations.AsNoTracking().SingleAsync(r => r.RunId == run)).ReleasedAt);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE central_upload_sessions SET \"State\" = 'Expired' WHERE \"Id\" = {id}");
        await usage.ReconcileAsync(tenant, null, now.AddHours(2), CancellationToken.None);
        Assert.NotNull((await db.QuotaReservations.AsNoTracking().SingleAsync(r => r.RunId == run)).ReleasedAt);
    }
    [Fact]
    public async Task AnActiveCentralUploadBlocksAttemptExpiryAtClaimAndAtTheStaleWorker()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);
        var attempt = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(attempt);
        var now = scenario.Clock.GetUtcNow();
        var tenant = scenario.Setup.Tenant.Id;
        await AdmissionTestKit.InsertReservationAsync(fixture, tenant, run, 100, now, now.AddHours(1));
        await using var db = fixture.CreatePlatformContext();
        var sessionId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "CreatedAt", "UpdatedAt")
            VALUES ({sessionId}, {tenant.Value}, {attempt.AttemptId}, {run}, 'Open', 'partial', 'final', {now.AddHours(1)}, {now}, {now})
            """);
        db.Set<TransferCheckpoint>().Add(new TransferCheckpoint(tenant, attempt.AttemptId, "central", Guid.NewGuid(), 10, null, now));
        await db.SaveChangesAsync();
        var leaseExpiresAt = (await db.BackupRunAttempts.AsNoTracking().SingleAsync(row => row.Id == attempt.AttemptId)).LeaseExpiresAt!.Value;
        scenario.Clock.Advance(leaseExpiresAt + TimeSpan.FromMinutes(1) - scenario.Clock.GetUtcNow());

        await scenario.ExpireStaleAsync();
        Assert.Equal(BackupStatus.Running, (await db.BackupRunAttempts.AsNoTracking().SingleAsync(row => row.Id == attempt.AttemptId)).Status);

        Assert.Null(await scenario.PollAsync());
        Assert.Equal(BackupStatus.Running, (await db.BackupRunAttempts.AsNoTracking().SingleAsync(row => row.Id == attempt.AttemptId)).Status);
        Assert.True(await db.Set<TransferCheckpoint>().AnyAsync(row => row.TenantId == tenant && row.AttemptId == attempt.AttemptId));
        Assert.Equal("Open", await db.Database.SqlQuery<string>($"SELECT \"State\" AS \"Value\" FROM central_upload_sessions WHERE \"Id\" = {sessionId}").SingleAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExpiredAttemptWithACheckpointIsPausedByEachExpiryEntranceWithoutLosingIt(bool throughClaim)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        _ = await scenario.StartRunAsync(job);
        var attempt = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(attempt);
        var now = scenario.Clock.GetUtcNow();
        await using var db = fixture.CreatePlatformContext();
        db.Set<TransferCheckpoint>().Add(new TransferCheckpoint(scenario.Setup.Tenant.Id, attempt.AttemptId, "central", Guid.NewGuid(), 10, null, now));
        await db.SaveChangesAsync();
        var leaseExpiresAt = (await db.BackupRunAttempts.AsNoTracking().SingleAsync(row => row.Id == attempt.AttemptId)).LeaseExpiresAt!.Value;
        scenario.Clock.Advance(leaseExpiresAt + TimeSpan.FromMinutes(1) - scenario.Clock.GetUtcNow());

        if (throughClaim) Assert.Null(await scenario.PollAsync());
        else await scenario.ExpireStaleAsync();

        Assert.Equal(BackupStatus.Paused, (await db.BackupRunAttempts.AsNoTracking().SingleAsync(row => row.Id == attempt.AttemptId)).Status);
        Assert.True(await db.Set<TransferCheckpoint>().AnyAsync(row => row.TenantId == scenario.Setup.Tenant.Id && row.AttemptId == attempt.AttemptId));
    }

    [Theory]
    [InlineData("Open")]
    [InlineData("Publishing")]
    [InlineData("PublishingMissing")]
    public async Task RecoveryHandlesExpiredSession(string state)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);
        var attempt = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(attempt);
        var now = DateTimeOffset.UtcNow;
        var tenant = scenario.Setup.Tenant.Id;
        await AdmissionTestKit.InsertReservationAsync(fixture, tenant, run, 100, now, now.AddHours(1));
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var options = new BackupStorageOptions
            {
                Central = new BackupCentralStorageSettings { TenantScopes = { [tenant.Value.ToString()] = "scope" } }
            };
            var catalog = new TestAreaCatalog();
            catalog.Add(root, tenant.Value);
            var resolver = new ConfiguredBackupStorageResolver(options, new StorageAreaWorkspaceResolver(catalog, options), catalog);
            var storage = resolver.Resolve(tenant, "central", "central")!;
            var temporary = new StorageObjectKey("run/partial");
            var final = new StorageObjectKey("run/final");
            var content = new byte[] { 1, 2, 3 };
            if (state != "PublishingMissing")
                await storage.PutAsync(state == "Open" ? temporary : final, new MemoryStream(content),
                    new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None);
            await using var db = fixture.CreatePlatformContext();
            var id = Guid.NewGuid();
            var storedState = state == "PublishingMissing" ? "Publishing" : state;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "BytesWritten", "LeaseUntil", "CreatedAt", "UpdatedAt")
                VALUES ({id}, {tenant.Value}, {attempt.AttemptId}, {run}, {storedState}, {temporary.Value}, {final.Value}, 3, {now.AddMinutes(-1)}, {now.AddHours(-1)}, {now.AddHours(-1)})
                """);
            using (var failed = await scenario.FailRawAsync(attempt, "InternalError"))
                Assert.True(failed.IsSuccessStatusCode);
            await using var scope = scenario.World.Factory.Services.CreateAsyncScope();
            var usage = scope.ServiceProvider.GetRequiredService<IStorageUsageService>();
            await usage.ReconcileAsync(tenant, null, now, CancellationToken.None);
            Assert.Null((await db.QuotaReservations.AsNoTracking().SingleAsync(r => r.RunId == run)).ReleasedAt);
            var worker = new CentralUploadRecoveryWorker(fixture.Options, resolver, TimeProvider.System, NullLogger<CentralUploadRecoveryWorker>.Instance);
            await worker.RunOnceAsync(CancellationToken.None);
            await worker.RunOnceAsync(CancellationToken.None);
            var actual = await db.Database.SqlQuery<string>($"SELECT \"State\" AS \"Value\" FROM central_upload_sessions WHERE \"Id\" = {id}").SingleAsync();
            Assert.Equal(state switch { "Open" => "Expired", "Publishing" => "Published", _ => "Aborted" }, actual);
            await usage.ReconcileAsync(tenant, null, now, CancellationToken.None);
            Assert.NotNull((await db.QuotaReservations.AsNoTracking().SingleAsync(r => r.RunId == run)).ReleasedAt);
            Assert.False(await storage.ExistsAsync(temporary, CancellationToken.None));
            if (state == "Publishing")
            {
                var checksum = await db.Database.SqlQuery<string>($"SELECT \"Checksum\" AS \"Value\" FROM central_upload_sessions WHERE \"Id\" = {id}").SingleAsync();
                Assert.Equal("039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81", checksum);
                Assert.True(await storage.ExistsAsync(final, CancellationToken.None));
                await storage.DeleteAsync(final, CancellationToken.None);
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(QuotaEnforcementMode.None)]
    [InlineData(QuotaEnforcementMode.WarnOnly)]
    public async Task FinitePackageRejectsOversizeCentralUploadDespitePolicy(QuotaEnforcementMode mode)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var quota = new QuotaWorld(fixture);
        var scopes = QuotaScopeRule.Create([new QuotaScopeSelector(QuotaScopeKind.ProviderType, ["sftp"])]);
        var key = await AdmissionTestKit.CreatePolicyAsync(quota, mode, scopes: scopes);
        await quota.AssignAsync(scenario.Setup.Tenant.Id, await quota.PlanAsync(100, key));
        scenario.Clock.Advance(TimeSpan.FromSeconds(2));
        await using var db = fixture.CreatePlatformContext();
        db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
            BackupTaskProtocol.QuotaBoundedUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
        db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
            BackupTaskProtocol.QuotaDecisionCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
        db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
            BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
        await db.SaveChangesAsync();
        using var created = await scenario.CreateJobRawAsync(new
        {
            name = "Central upload", agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Central()],
                EncryptionPolicy = "Off"
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var job = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var run = await scenario.StartRunAsync(job);
        var attempt = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(attempt);
        var now = scenario.Clock.GetUtcNow();
        await AdmissionTestKit.InsertReservationAsync(fixture, scenario.Setup.Tenant.Id, run, 100, now, now.AddHours(1));
        var final = ManagedBackupLayout.AttemptScope(scenario.Setup.Tenant.Id.Value, job, run, attempt.AttemptId)
            + "/" + ManagedBackupLayout.StagedFileName("master", now, Guid.NewGuid());
        var slash = final.LastIndexOf('/');
        var temporary = final[..(slash + 1)] + TemporaryObjectName.Unique(final[(slash + 1)..]);
        var command = new BackupLeaseCommand(scenario.Setup.Tenant.Id, new AgentId(scenario.Agent.AgentId), attempt.AttemptId, attempt.LeaseToken, now);
        var sessions = new CentralUploadSessionStore(fixture.Options);
        Assert.Equal(CentralUploadOpen.QuotaExceeded, await sessions.TryOpenAsync(command, Guid.NewGuid(), temporary, final, 101, TimeSpan.FromMinutes(5), CancellationToken.None));
    }

    [Fact]
    public async Task NewProtocolRequiresPublishedEvidenceAndUsesItsChecksumAndSize()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var quota = new QuotaWorld(fixture);
        await quota.AssignAsync(scenario.Setup.Tenant.Id, await quota.PlanAsync(null));
        scenario.Clock.Advance(TimeSpan.FromSeconds(2));
        await using var db = fixture.CreatePlatformContext();
        db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
            BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
        await db.SaveChangesAsync();
        using var created = await scenario.CreateJobRawAsync(new
        {
            name = "Central upload", agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Central()],
                EncryptionPolicy = "Off"
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var job = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var run = await scenario.StartRunAsync(job);
        var attempt = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(attempt);
        var request = scenario.SuccessRequest(attempt);
        var replica = request.Artifact!.Replicas.Single() with { StorageProvider = "central", StorageTarget = "central" };
        request = request with { Artifact = request.Artifact with { Replicas = [replica] } };
        using (var missing = await scenario.CompleteRawAsync(attempt, request))
            Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);

        var now = scenario.Clock.GetUtcNow();
        var id = Guid.NewGuid();
        var key = ManagedBackupLayout.AttemptScope(scenario.Setup.Tenant.Id.Value, job, run, attempt.AttemptId)
            + "/" + ManagedBackupLayout.StagedFileName("master", now, Guid.NewGuid());
        var slash = key.LastIndexOf('/');
        var temporary = key[..(slash + 1)] + TemporaryObjectName.Unique(key[(slash + 1)..]);
        var command = new BackupLeaseCommand(scenario.Setup.Tenant.Id, new AgentId(scenario.Agent.AgentId), attempt.AttemptId, attempt.LeaseToken, now);
        var sessions = new CentralUploadSessionStore(fixture.Options);
        Assert.Equal(CentralUploadOpen.Refused, await sessions.TryOpenAsync(command with { TenantId = TenantId.New() }, Guid.NewGuid(), temporary, key, 1024, TimeSpan.FromMinutes(5), CancellationToken.None));
        var otherId = Guid.NewGuid();
        var opened = await Task.WhenAll(
            sessions.TryOpenAsync(command, id, temporary, key, 1024, TimeSpan.FromMinutes(5), CancellationToken.None),
            sessions.TryOpenAsync(command, otherId, temporary, key, 1024, TimeSpan.FromMinutes(5), CancellationToken.None));
        Assert.Equal([CentralUploadOpen.Opened, CentralUploadOpen.Busy], opened.Order());
        if (opened[0] != CentralUploadOpen.Opened) id = otherId;
        Assert.True(await sessions.ExtendAsync(command, id, 3, TimeSpan.FromMinutes(5), CancellationToken.None));
        Assert.False(await sessions.ExtendAsync(command, id, 2, TimeSpan.FromMinutes(5), CancellationToken.None));
        await using (var scope = scenario.World.Factory.Services.CreateAsyncScope())
        {
            var usage = await scope.ServiceProvider.GetRequiredService<IStorageUsageService>().GetUsageAsync(scenario.Setup.Tenant.Id, CancellationToken.None);
            Assert.Equal(0, usage!.ReservedBytes);
        }
        var hash = new string('c', 64);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE central_upload_sessions SET "State" = 'Published', "BytesWritten" = 3, "Checksum" = {hash}, "SizeBytes" = 3
            WHERE "Id" = {id}
            """);
        using var completed = await scenario.CompleteRawAsync(attempt, request);
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        var artifact = await db.BackupArtifacts.AsNoTracking().SingleAsync(a => a.AttemptId == attempt.AttemptId);
        Assert.Equal(3, artifact.SizeBytes);
        Assert.Equal(hash, artifact.ArtifactChecksum);
        var stored = await db.BackupReplicas.AsNoTracking().SingleAsync(r => r.ArtifactId == artifact.Id);
        Assert.Equal(key, stored.Key);
        Assert.Equal(hash, stored.Checksum);
        await using var finalScope = scenario.World.Factory.Services.CreateAsyncScope();
        var finalUsage = await finalScope.ServiceProvider.GetRequiredService<IStorageUsageService>().GetUsageAsync(scenario.Setup.Tenant.Id, CancellationToken.None);
        Assert.Equal(3, finalUsage!.UsedBytes);
    }
}
extern alias AgentCore;
extern alias AgentTransport;

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentTransport::BackupPlatform.Agent.Transport;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.ManagedService.Subscriptions;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static BackupPlatform.IntegrationTests.ManagedService.ManagedServiceTestSupport;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class CentralCapacityAndDiskGuardIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const long MiB = 1024 * 1024;
    private const long Gb = QuotaWorld.Gb;

    private sealed class TenantCentral(string root) : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
            storageProvider == "central" ? new CentralStorageProvider(new CentralStorageOptions(root, tenantId.Value.ToString("N"))) : null;

        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private sealed class StaticCredentialStore(AgentLocalIdentity identity) : IAgentCredentialStore
    {
        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(identity);
        public Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PausingContent(byte[] first, byte[] rest, Func<Task> between) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = first.Length + rest.Length;
            return true;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(first);
            await stream.FlushAsync();
            await between();
            await stream.WriteAsync(rest);
        }
    }

    private static byte[] Content(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 29 + 11)).ToArray();
    private static string ExpectedCentralStatus(long totalBytes, long backupBytes)
    {
        var ratio = (double)backupBytes / totalBytes;
        return ratio >= 0.90 ? "Critical" : ratio >= 0.80 ? "Warning" : "Available";
    }


    private static long DirectoryUsedBytes(string root) =>
        Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(path =>
            {
                try { return new FileInfo(path).Length; }
                catch (FileNotFoundException) { return 0L; }
            })
            : 0L;

    private static (string Root, bool OwnsDirectory, Func<string, (long TotalBytes, long UsedBytes, long FreeBytes)>? Probe) PrepareSmallVolume(long totalBytes)
    {
        var external = Environment.GetEnvironmentVariable("BACKUP_PLATFORM_TEST_SMALL_VOLUME_ROOT");
        if (!string.IsNullOrWhiteSpace(external))
        {
            var subdir = Path.Combine(external, "run-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(subdir);
            return (subdir, true, null);
        }

        var temp = Path.Combine(Path.GetTempPath(), "bp-small-vol-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        return (temp, true, _ =>
        {
            var used = DirectoryUsedBytes(temp);
            var free = Math.Max(0L, totalBytes - used);
            return (totalBytes, totalBytes - free, free);
        });
    }

    private static Task<HttpResponseMessage> PutCentralAsync(BackupApiScenario scenario, Guid attemptId, Guid leaseToken, HttpContent content, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/agent/tasks/{attemptId}/central-upload") { Content = content };
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, leaseToken.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.KeyHeader, key);
        return scenario.World.Anonymous.SendAsync(request);
    }

    [Fact]
    public async Task StorageUsageReportsSoldFinitePackagesOversubscriptionAndCentralVolumeThresholds()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-cap-summary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var measured = (Total: 10 * MiB, Used: 5 * MiB, Free: 5 * MiB);
        try
        {
            await using var world = await AgentWorld.CreateAsync(fixture, configureServices: services =>
            {
                services.RemoveAll<BackupStorageOptions>();
                services.AddSingleton(new BackupStorageOptions { Central = new BackupCentralStorageSettings { RootDirectory = root } });
                services.RemoveAll<CentralStorageCapacityClient>();
                services.AddSingleton(provider => new CentralStorageCapacityClient(
                    provider.GetRequiredService<BackupStorageOptions>(),
                    provider.GetService<IBackupStorageResolver>(),
                    provider.GetService<TimeProvider>(),
                    null,
                    _ => measured));
            });

            var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
            var quota = new QuotaWorld(fixture);
            var baseline = (await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage")).Json.GetProperty("soldBytes").GetInt64();

            var activeFive = await world.AddTenantAsync();
            await quota.AssignAsync(activeFive.Id, await quota.PlanAsync(5 * Gb));

            var activeTwenty = await world.AddTenantAsync();
            await quota.AssignAsync(activeTwenty.Id, await quota.PlanAsync(20 * Gb));

            var suspendedTwo = await world.AddTenantAsync();
            await quota.AssignAsync(suspendedTwo.Id, await quota.PlanAsync(2 * Gb));
            Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Post, SubscriptionPath(suspendedTwo.Id.Value, "/suspend"))).Status);

            var overriddenOne = await world.AddTenantAsync();
            await quota.AssignAsync(overriddenOne.Id, await quota.PlanAsync(50 * Gb), StorageLimitOverride.Limited(1 * Gb));

            var unlimitedPlan = await world.AddTenantAsync();
            await quota.AssignAsync(unlimitedPlan.Id, await quota.PlanAsync(null));

            var unlimitedOverride = await world.AddTenantAsync();
            await quota.AssignAsync(unlimitedOverride.Id, await quota.PlanAsync(20 * Gb), StorageLimitOverride.Unlimited);

            await world.AddTenantAsync();

            var expired = await world.AddTenantAsync();
            await quota.AssignAsync(expired.Id, await quota.PlanAsync(5 * Gb));
            await using (var db = fixture.CreatePlatformContext())
            {
                var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                var end = start.AddDays(1);
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenant_subscriptions SET \"StartsAt\" = {start}, \"EndsAt\" = {end} WHERE \"TenantId\" = {expired.Id.Value}");
            }

            var removable = await world.AddTenantAsync();
            await quota.AssignAsync(removable.Id, await quota.PlanAsync(20 * Gb));

            var withRemovable = (await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage")).Json;
            Assert.Equal(48 * Gb, withRemovable.GetProperty("soldBytes").GetInt64() - baseline);

            Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Delete, SubscriptionPath(removable.Id.Value))).Status);

            measured = (10_000_000, 7_999_999, 2_000_001);
            var available = (await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage?search=no-matching-tenant-xyz")).Json;
            Assert.Equal(28 * Gb, available.GetProperty("soldBytes").GetInt64() - baseline);
            var capAvailable = available.GetProperty("centralCapacity");
            Assert.True(capAvailable.GetProperty("configured").GetBoolean());
            var backupBytes = capAvailable.GetProperty("backupBytes").GetInt64();
            Assert.True(backupBytes >= 0);
            Assert.Equal(ExpectedCentralStatus(10_000_000, backupBytes), capAvailable.GetProperty("status").GetString());
            Assert.Equal(10_000_000, capAvailable.GetProperty("totalBytes").GetInt64());
            Assert.Equal(7_999_999, capAvailable.GetProperty("usedBytes").GetInt64());
            Assert.Equal(2_000_001, capAvailable.GetProperty("freeBytes").GetInt64());
            Assert.Equal(500_000, capAvailable.GetProperty("reservedFreeBytes").GetInt64());
            Assert.True(capAvailable.GetProperty("uploadsAccepted").GetBoolean());
            Assert.True(available.GetProperty("soldBytes").GetInt64() > capAvailable.GetProperty("totalBytes").GetInt64());

            measured = (10_000_000, 8_000_000, 2_000_000);
            var warning = (await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage")).Json.GetProperty("centralCapacity");
            Assert.Equal(backupBytes, warning.GetProperty("backupBytes").GetInt64());
            Assert.Equal(ExpectedCentralStatus(10_000_000, backupBytes), warning.GetProperty("status").GetString());
            Assert.True(warning.GetProperty("uploadsAccepted").GetBoolean());

            measured = (10_000_000, 9_000_000, 1_000_000);
            var critical = (await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage")).Json.GetProperty("centralCapacity");
            Assert.Equal(backupBytes, critical.GetProperty("backupBytes").GetInt64());
            Assert.Equal(ExpectedCentralStatus(10_000_000, backupBytes), critical.GetProperty("status").GetString());
            Assert.True(critical.GetProperty("uploadsAccepted").GetBoolean());

            measured = (10_000_000, 9_500_000, 500_000);
            var stopped = (await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage")).Json.GetProperty("centralCapacity");
            Assert.Equal(ExpectedCentralStatus(10_000_000, backupBytes), stopped.GetProperty("status").GetString());
            Assert.False(stopped.GetProperty("uploadsAccepted").GetBoolean());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SmallVolumeShowsWarningAtEightyPercentAndRefusesUploadsBeforeFullWhileSystemKeepsWorking()
    {
        const long volumeBytes = 20 * MiB;
        var (root, ownsDir, customProbe) = PrepareSmallVolume(volumeBytes);
        try
        {
            await using var scenario = await BackupApiScenario.CreateAsync(fixture, kestrel: true, configureServices: services =>
            {
                services.RemoveAll<BackupStorageOptions>();
                services.AddSingleton(new BackupStorageOptions { Central = new BackupCentralStorageSettings { RootDirectory = root } });
                services.RemoveAll<IBackupStorageResolver>();
                services.AddSingleton<IBackupStorageResolver>(new TenantCentral(root));
                services.RemoveAll<CentralStorageCapacityClient>();
                services.AddSingleton(provider => new CentralStorageCapacityClient(
                    provider.GetRequiredService<BackupStorageOptions>(),
                    provider.GetService<IBackupStorageResolver>(),
                    provider.GetService<TimeProvider>(),
                    null,
                    customProbe));
            });

            var platformAdmin = await scenario.World.SignInAsync(await scenario.World.SeedUserAsync(platformAdmin: true));
            var quota = new QuotaWorld(fixture);
            await quota.AssignAsync(scenario.Setup.Tenant.Id, await quota.PlanAsync(50 * Gb));
            scenario.Clock.Advance(TimeSpan.FromSeconds(2));

            await using (var db = fixture.CreatePlatformContext())
            {
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                    BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                    BackupTaskProtocol.QuotaBoundedUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                    BackupTaskProtocol.QuotaDecisionCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                await db.SaveChangesAsync();
            }

            using var createdJob = await scenario.CreateJobRawAsync(new
            {
                name = "Central small volume job",
                agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration
                {
                    Database = "master",
                    Host = "sql-server",
                    IntegratedSecurity = true,
                    Destinations = [BackupTestDestinations.Central()],
                    EncryptionPolicy = "Off"
                }
            });
            Assert.Equal(HttpStatusCode.Created, createdJob.StatusCode);
            var centralJob = AgentWorld.ReadJson(createdJob).GetProperty("id").GetGuid();

            var initialCap = (await CallAsync(platformAdmin, HttpMethod.Get, "/api/platform/storage-usage")).Json.GetProperty("centralCapacity");
            var actualTotal = initialCap.GetProperty("totalBytes").GetInt64();
            var eightyPercentTarget = (long)Math.Ceiling(actualTotal * 0.81);

            var firstRun = await scenario.StartRunAsync(centralJob);
            var firstClaim = await scenario.ClaimAsync();
            await scenario.StartAttemptAsync(firstClaim);
            var now = DateTimeOffset.UtcNow;
            var firstBytes = Content((int)eightyPercentTarget);
            await AdmissionTestKit.InsertReservationAsync(fixture, scenario.Setup.Tenant.Id, firstRun, firstBytes.Length, now, now.AddHours(6));
            var firstKey = ManagedBackupLayout.AttemptScope(scenario.Setup.Tenant.Id.Value, centralJob, firstRun, firstClaim.AttemptId)
                + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid());
            using (var firstUpload = await PutCentralAsync(scenario, firstClaim.AttemptId, firstClaim.LeaseToken, new ByteArrayContent(firstBytes), firstKey))
            {
                Assert.Equal(HttpStatusCode.OK, firstUpload.StatusCode);
            }
            var firstReq = scenario.SuccessRequest(firstClaim);
            var firstReplica = firstReq.Artifact!.Replicas.Single() with { StorageProvider = "central", StorageTarget = "central" };
            using (var completedFirst = await scenario.CompleteRawAsync(firstClaim, firstReq with { Artifact = firstReq.Artifact with { Replicas = [firstReplica] } }))
            {
                Assert.Equal(HttpStatusCode.NoContent, completedFirst.StatusCode);
            }

            var atWarning = (await CallAsync(platformAdmin, HttpMethod.Get, "/api/platform/storage-usage")).Json.GetProperty("centralCapacity");
            Assert.Equal(firstBytes.Length, atWarning.GetProperty("backupBytes").GetInt64());
            Assert.Equal("Warning", atWarning.GetProperty("status").GetString());
            var freeAtWarning = atWarning.GetProperty("freeBytes").GetInt64();
            var reservedBytes = atWarning.GetProperty("reservedFreeBytes").GetInt64();
            Assert.True(freeAtWarning > reservedBytes);
            Assert.True(atWarning.GetProperty("uploadsAccepted").GetBoolean());

            var secondRun = await scenario.StartRunAsync(centralJob);
            var secondClaim = await scenario.ClaimAsync();
            await scenario.StartAttemptAsync(secondClaim);
            var tooLargeLength = (int)(freeAtWarning - reservedBytes + 256 * 1024);
            Assert.True(tooLargeLength < freeAtWarning);
            var tooLargeData = Content(tooLargeLength);
            var refusedKey = ManagedBackupLayout.AttemptScope(scenario.Setup.Tenant.Id.Value, centralJob, secondRun, secondClaim.AttemptId)
                + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid());

            using (var refused = await PutCentralAsync(scenario, secondClaim.AttemptId, secondClaim.LeaseToken, new ByteArrayContent(tooLargeData), refusedKey))
            {
                Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                var body = AgentWorld.ReadJson(refused);
                Assert.Equal("insufficient_space", body.GetProperty("error").GetString());
                Assert.Contains("free space", body.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
            }

            var address = scenario.World.ServerAddress!;
            var identity = new AgentLocalIdentity(scenario.Agent.AgentId, address, Guid.NewGuid(),
                new AgentStoredCredential(scenario.Agent.CredentialId, scenario.Agent.Secret, 1));
            using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = address };
            var destination = new BackupDestinationContract { StorageProvider = "central", StorageExecutionLocation = "Backend", IsPrimary = true };
            var snapshot = new BackupTaskSnapshot
            {
                AttemptId = secondClaim.AttemptId,
                TenantId = scenario.Setup.Tenant.Id.Value,
                JobId = centralJob,
                RunId = secondRun,
                LeaseToken = secondClaim.LeaseToken,
                LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
                Configuration = new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [destination], EncryptionPolicy = "Off" }
            };
            var agentProvider = new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(address), new StaticCredentialStore(identity))
                .CreateBackup(snapshot, destination);
            var agentFailure = await Assert.ThrowsAsync<StorageException>(() => agentProvider.PutAsync(
                new StorageObjectKey(refusedKey),
                new MemoryStream(tooLargeData),
                new StoragePutOptions(StorageOverwritePolicy.Fail, ContentChecksum.Sha256(SHA256.HashData(tooLargeData)), tooLargeData.Length),
                null,
                CancellationToken.None));
            Assert.Equal(StorageFailureKind.InsufficientSpace, agentFailure.Kind);

            var refusedPath = Path.Combine(root, "tenants", scenario.Setup.Tenant.Id.Value.ToString("N"), refusedKey);
            Assert.False(File.Exists(refusedPath));
            Assert.DoesNotContain(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories), path => path.Contains(".partial", StringComparison.Ordinal));

            using (var failedSecond = await scenario.FailRawAsync(secondClaim, "StorageInsufficientSpace"))
            {
                Assert.Equal(HttpStatusCode.NoContent, failedSecond.StatusCode);
            }
            var failedRunView = await scenario.RunAsync(secondRun);
            Assert.Equal("Failed", failedRunView.GetProperty("status").GetString());
            Assert.Equal("NotRetryable", failedRunView.GetProperty("retry").GetProperty("state").GetString());

            var afterRefusalCap = (await CallAsync(platformAdmin, HttpMethod.Get, "/api/platform/storage-usage")).Json.GetProperty("centralCapacity");
            Assert.True(afterRefusalCap.GetProperty("freeBytes").GetInt64() >= reservedBytes);

            Assert.Equal(HttpStatusCode.OK, (await CallAsync(platformAdmin, HttpMethod.Get, "/api/platform/summary")).Status);
            using (var tenantQuota = await scenario.Setup.Admin.GetAsync($"/api/tenants/{scenario.Setup.Tenant.Id.Value}/storage-quota"))
            {
                Assert.Equal(HttpStatusCode.OK, tenantQuota.StatusCode);
            }
            var storedFirstPath = Path.Combine(root, "tenants", scenario.Setup.Tenant.Id.Value.ToString("N"), firstKey);
            Assert.Equal(firstBytes, await File.ReadAllBytesAsync(storedFirstPath));

            var localJob = await scenario.CreateJobAsync();
            var localRun = await scenario.StartRunAsync(localJob);
            var localClaim = await scenario.ClaimAsync();
            await scenario.StartAttemptAsync(localClaim);
            using var localComplete = await scenario.CompleteRawAsync(localClaim, scenario.SuccessRequest(localClaim));
            Assert.Equal(HttpStatusCode.NoContent, localComplete.StatusCode);
            Assert.Equal("Succeeded", (await scenario.RunAsync(localRun)).GetProperty("status").GetString());
        }
        finally
        {
            if (ownsDir && Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentAndStreamingUploadsStopBeforeBreachingCentralVolumeReserve()
    {
        const long volumeBytes = 20 * MiB;
        var (root, _, customProbe) = PrepareSmallVolume(volumeBytes);
        await File.WriteAllBytesAsync(Path.Combine(root, "preexisting.bin"), new byte[16 * MiB]);
        try
        {
            await using var scenario = await BackupApiScenario.CreateAsync(fixture, configureServices: services =>
            {
                services.RemoveAll<BackupStorageOptions>();
                services.AddSingleton(new BackupStorageOptions { Central = new BackupCentralStorageSettings { RootDirectory = root } });
                services.RemoveAll<IBackupStorageResolver>();
                services.AddSingleton<IBackupStorageResolver>(new TenantCentral(root));
                services.RemoveAll<CentralStorageCapacityClient>();
                services.AddSingleton(provider => new CentralStorageCapacityClient(
                    provider.GetRequiredService<BackupStorageOptions>(),
                    provider.GetService<IBackupStorageResolver>(),
                    provider.GetService<TimeProvider>(),
                    null,
                    customProbe));
            });

            var secondAgent = await scenario.World.DeclareBackupCapabilityAsync(await scenario.World.EnrollAsync(scenario.Setup));
            await using (var db = fixture.CreatePlatformContext())
            {
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                    BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(secondAgent.AgentId), scenario.Setup.Tenant.Id,
                    BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                await db.SaveChangesAsync();
            }

            using var job1Resp = await scenario.CreateJobRawAsync(new
            {
                name = "Central concurrent 1",
                agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Central()], EncryptionPolicy = "Off" }
            });
            var job1 = AgentWorld.ReadJson(job1Resp).GetProperty("id").GetGuid();
            var run1 = await scenario.StartRunAsync(job1);
            var claim1 = await scenario.ClaimAsync(scenario.Agent);
            await scenario.StartAttemptAsync(claim1, scenario.Agent);

            using var job2Resp = await scenario.CreateJobRawAsync(new
            {
                name = "Central concurrent 2",
                agentId = secondAgent.AgentId,
                configuration = new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Central()], EncryptionPolicy = "Off" }
            });
            Assert.Equal(HttpStatusCode.Created, job2Resp.StatusCode);
            var job2 = AgentWorld.ReadJson(job2Resp).GetProperty("id").GetGuid();
            var run2 = await scenario.StartRunAsync(job2);
            var claim2 = await scenario.ClaimAsync(secondAgent);
            await scenario.StartAttemptAsync(claim2, secondAgent);

            var key1 = ManagedBackupLayout.AttemptScope(scenario.Setup.Tenant.Id.Value, job1, run1, claim1.AttemptId)
                + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid());
            var key2 = ManagedBackupLayout.AttemptScope(scenario.Setup.Tenant.Id.Value, job2, run2, claim2.AttemptId)
                + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid());

            HttpStatusCode? concurrentStatus = null;
            string? concurrentError = null;
            using var firstStream = new PausingContent(Content((int)(1 * MiB)), Content((int)(1 * MiB)), async () =>
            {
                var req2 = new HttpRequestMessage(HttpMethod.Put, $"/api/agent/tasks/{claim2.AttemptId}/central-upload")
                {
                    Content = new ByteArrayContent(Content((int)(2 * MiB)))
                };
                req2.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                req2.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(secondAgent.CredentialId, secondAgent.Secret));
                req2.Headers.Add("X-Backup-Agent-Protocol", "1.0");
                req2.Headers.Add(TaskStorageProtocol.LeaseHeader, claim2.LeaseToken.ToString("D"));
                req2.Headers.Add(TaskStorageProtocol.KeyHeader, key2);
                using var resp2 = await scenario.World.Anonymous.SendAsync(req2);
                concurrentStatus = resp2.StatusCode;
                concurrentError = AgentWorld.ReadJson(resp2).GetProperty("error").GetString();

                await File.WriteAllBytesAsync(Path.Combine(root, "external-spike.bin"), new byte[2 * MiB]);
            });

            using var firstResponse = await PutCentralAsync(scenario, claim1.AttemptId, claim1.LeaseToken, firstStream, key1);
            Assert.Equal(HttpStatusCode.Conflict, concurrentStatus);
            Assert.Equal("insufficient_space", concurrentError);
            Assert.Equal(HttpStatusCode.Conflict, firstResponse.StatusCode);
            Assert.Equal("insufficient_space", AgentWorld.ReadJson(firstResponse).GetProperty("error").GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

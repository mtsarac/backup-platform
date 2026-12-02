extern alias AgentCore;
extern alias AgentTransport;

using System.Net;
using System.Net.Http.Headers;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentTransport::BackupPlatform.Agent.Transport;
using System.Security.Cryptography;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Endpoints;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

/// <summary>The central upload endpoint end to end on a real API host and PostgreSQL, with real files under a per-tenant central root.</summary>
public sealed class CentralUploadEndpointTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const long Mb = 1024 * 1024;

    private sealed class TenantCentral(string root) : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
            storageProvider == "central" ? new CentralStorageProvider(new CentralStorageOptions(root, tenantId.Value.ToString("N"))) : null;
        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private sealed class OffsetClock(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + offset;
    }

    private sealed class PausingContent(byte[] first, byte[] rest, Func<Task> between) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = first.Length + rest.Length; return true; }
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            await stream.WriteAsync(first);
            await stream.FlushAsync();
            await between();
            await stream.WriteAsync(rest);
        }
    }

    private sealed class Arrangement(BackupApiScenario scenario, string root, Guid job, Guid run, TaskClaim claim) : IAsyncDisposable
    {
        public BackupApiScenario Scenario { get; } = scenario;
        public string Root { get; } = root;
        public Guid Job { get; } = job;
        public Guid Run { get; } = run;
        public TaskClaim Claim { get; } = claim;
        public TenantId Tenant => Scenario.Setup.Tenant.Id;

        public string NewKey() => ManagedBackupLayout.AttemptScope(Tenant.Value, Job, Run, Claim.AttemptId)
            + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid());

        public string PathOf(string key) => System.IO.Path.Combine(Root, "tenants", Tenant.Value.ToString("N"), key);

        public async ValueTask DisposeAsync()
        {
            await Scenario.DisposeAsync();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static byte[] Content(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 31 + 7)).ToArray();

    private async Task<Arrangement> ArrangeAsync(long? limit = null, long? reservation = null, QuotaEnforcementMode? enforcement = null, bool kestrel = false, bool firstBackup = false)
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "central-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var scenario = await BackupApiScenario.CreateAsync(fixture, kestrel: kestrel, configureServices: services =>
        {
            services.RemoveAll<IBackupStorageResolver>();
            services.AddSingleton<IBackupStorageResolver>(new TenantCentral(root));
        });
        await using (var db = fixture.CreatePlatformContext())
        {
            db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
            if (firstBackup)
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                    BackupTaskProtocol.QuotaBoundedUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
            await db.SaveChangesAsync();
        }
        if (firstBackup && limit is { } packageBytes)
        {
            var quota = new QuotaWorld(fixture);
            await quota.AssignAsync(scenario.Setup.Tenant.Id, await quota.PlanAsync(packageBytes));
            scenario.Clock.Advance(TimeSpan.FromSeconds(2));
        }
        using var created = await scenario.CreateJobRawAsync(new
        {
            name = "Central upload", agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Central()]
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var job = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var run = await scenario.StartRunAsync(job);
        var claim = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(claim);
        if (!firstBackup && limit is { } bytes)
        {
            var quota = new QuotaWorld(fixture);
            var policy = enforcement is { } mode ? await AdmissionTestKit.CreatePolicyAsync(quota, mode) : null;
            await quota.AssignAsync(scenario.Setup.Tenant.Id, await quota.PlanAsync(bytes, policy));
            scenario.Clock.Advance(TimeSpan.FromSeconds(2));
            var now = DateTimeOffset.UtcNow;
            await AdmissionTestKit.InsertReservationAsync(fixture, scenario.Setup.Tenant.Id, run, reservation ?? 1, now, now.AddHours(6));
        }
        return new Arrangement(scenario, root, job, run, claim);
    }

    private static Task<HttpResponseMessage> PutAsync(Arrangement a, HttpContent content, string key, EnrolledAgent? agent = null, string? sha = null, Guid? attempt = null)
    {
        var caller = agent ?? a.Scenario.Agent;
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/agent/tasks/{attempt ?? a.Claim.AttemptId}/central-upload") { Content = content };
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(caller.CredentialId, caller.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, a.Claim.LeaseToken.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.KeyHeader, key);
        if (sha is not null) request.Headers.Add(TaskStorageProtocol.ChecksumHeader, sha);
        return a.Scenario.World.Anonymous.SendAsync(request);
    }

    private async Task<List<string>> StatesAsync(Arrangement a)
    {
        await using var db = fixture.CreatePlatformContext();
        return await db.Database.SqlQuery<string>($"SELECT \"State\" AS \"Value\" FROM central_upload_sessions WHERE \"AttemptId\" = {a.Claim.AttemptId} ORDER BY \"CreatedAt\"").ToListAsync();
    }

    private static string ErrorOf(HttpResponseMessage response) => AgentWorld.ReadJson(response).GetProperty("error").GetString()!;

    private BackupTaskCompletionRequest Completion(Arrangement a)
    {
        var request = a.Scenario.SuccessRequest(a.Claim);
        var replica = request.Artifact!.Replicas.Single() with { StorageProvider = "central", StorageTarget = "central" };
        return request with { Artifact = request.Artifact with { Replicas = [replica] } };
    }

    [Fact]
    public async Task RealUploadStoresTheObjectAndTheServerOwnsTheEvidence()
    {
        await using var a = await ArrangeAsync();
        var data = Content(3 * (int)Mb + 17);
        var key = a.NewKey();

        using var response = await PutAsync(a, new ByteArrayContent(data), key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reply = AgentWorld.ReadJson(response);
        var expected = Convert.ToHexStringLower(SHA256.HashData(data));
        Assert.Equal(expected, reply.GetProperty("checksum").GetString());
        Assert.Equal(data.Length, reply.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(data, await File.ReadAllBytesAsync(a.PathOf(key)));
        Assert.Equal(["Published"], await StatesAsync(a));

        // Whatever the agent claims at completion, the stored artifact carries the server's size and digest.
        using var completed = await a.Scenario.CompleteRawAsync(a.Claim, Completion(a));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        await using var db = fixture.CreatePlatformContext();
        var artifact = await db.BackupArtifacts.AsNoTracking().SingleAsync(row => row.AttemptId == a.Claim.AttemptId);
        Assert.Equal(expected, artifact.ArtifactChecksum);
        Assert.Equal(data.Length, artifact.SizeBytes);
        Assert.Equal(key, (await db.BackupReplicas.AsNoTracking().SingleAsync(row => row.ArtifactId == artifact.Id)).Key);
    }

    [Fact]
    public async Task ATamperedUploadIsRejectedAndNothingIsKept()
    {
        await using var a = await ArrangeAsync();
        var data = Content(2 * (int)Mb);
        var key = a.NewKey();
        var wrong = Convert.ToHexStringLower(SHA256.HashData(Content(2 * (int)Mb + 1)));

        using var response = await PutAsync(a, new ByteArrayContent(data), key, sha: wrong);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("integrity_mismatch", ErrorOf(response));
        Assert.False(File.Exists(a.PathOf(key)));
        Assert.Equal(["Aborted"], await StatesAsync(a));
        using var completed = await a.Scenario.CompleteRawAsync(a.Claim, Completion(a));
        Assert.Equal(HttpStatusCode.Conflict, completed.StatusCode);
    }

    [Fact]
    public async Task AnAgentOfAnotherTenantIsRefused()
    {
        await using var a = await ArrangeAsync();
        var other = await a.Scenario.World.CreateTenantAsync();
        var intruder = await a.Scenario.World.DeclareBackupCapabilityAsync(await a.Scenario.World.EnrollAsync(other));
        var key = a.NewKey();

        using var response = await PutAsync(a, new ByteArrayContent(Content(1024)), key, agent: intruder);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("lease_conflict", ErrorOf(response));
        Assert.False(File.Exists(a.PathOf(key)));
        Assert.Empty(await StatesAsync(a));
    }

    [Fact]
    public async Task AnUploadBeyondTheRemainingQuotaIsRefusedAndKeepsNothing()
    {
        await using var a = await ArrangeAsync(limit: 1000);
        var key = a.NewKey();

        using var response = await PutAsync(a, new ByteArrayContent(Content(5000)), key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("quota_exceeded", ErrorOf(response));
        Assert.False(File.Exists(a.PathOf(key)));
        Assert.Empty(await StatesAsync(a));
    }

    [Fact]
    public async Task AStreamThatOutgrowsItsReservationIsStoppedAndNothingIsKept()
    {
        await using var a = await ArrangeAsync(limit: 100 * Mb);
        var key = a.NewKey();
        using var content = new PausingContent(Content((int)(9 * Mb)), Content((int)(3 * Mb)), async () =>
        {
            for (var attempt = 0; attempt < 200 && (await StatesAsync(a)).Count == 0; attempt++) await Task.Delay(25);
            // The reservation shrinks while the upload is under way: the next progress check must stop it.
            await using var db = fixture.CreatePlatformContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE quota_reservations SET \"Bytes\" = {Mb} WHERE \"RunId\" = {a.Run}");
        });

        using var response = await PutAsync(a, content, key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("quota_exceeded", ErrorOf(response));
        Assert.False(File.Exists(a.PathOf(key)));
        Assert.DoesNotContain(Directory.EnumerateFiles(a.Root, "*", SearchOption.AllDirectories), path => path.Contains(".partial"));
        Assert.Equal(["Aborted"], await StatesAsync(a));
    }

    [Fact]
    public async Task ConcurrentUploadsCannotShareOneReservation()
    {
        await using var a = await ArrangeAsync();
        var first = a.NewKey();
        var second = a.NewKey();
        Task<HttpResponseMessage>? second_response = null;
        using var content = new PausingContent(Content(1024), Content(1024), async () =>
        {
            // The first upload must hold its session before the second tries: wait for it rather than assume the server is ahead of the client.
            for (var attempt = 0; attempt < 200 && (await StatesAsync(a)).Count == 0; attempt++) await Task.Delay(25);
            second_response = PutAsync(a, new ByteArrayContent(Content(2048)), second);
            using var refused = await second_response;
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("upload_in_progress", ErrorOf(refused));
        });

        using var response = await PutAsync(a, content, first);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(second_response);
        Assert.False(File.Exists(a.PathOf(second)));
    }

    [Fact]
    public async Task FinitePackageOverridesWarnOnlyPolicy()
    {
        await using var a = await ArrangeAsync(limit: 100 * Mb, enforcement: QuotaEnforcementMode.WarnOnly);
        var key = a.NewKey();

        using var response = await PutAsync(a, new ByteArrayContent(Content(1024)), key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(File.Exists(a.PathOf(key)));
    }

    [Fact]
    public async Task ACrashBetweenPublicationAndEvidenceIsAdoptedByRecovery()
    {
        await using var a = await ArrangeAsync();
        var faults = a.Scenario.World.Factory.Services.GetRequiredService<CentralUploadFaults>();
        faults.AfterPublish = _ => throw new InvalidOperationException("injected crash");
        var data = Content(2 * (int)Mb);
        var key = a.NewKey();

        var failure = await Record.ExceptionAsync(async () =>
        {
            using var response = await PutAsync(a, new ByteArrayContent(data), key);
            Assert.True(response.StatusCode == HttpStatusCode.InternalServerError, "The injected crash must not look like a success.");
        });
        faults.AfterPublish = null;
        Assert.True(failure is null or InvalidOperationException);

        Assert.Equal(["Publishing"], await StatesAsync(a));
        Assert.True(File.Exists(a.PathOf(key)));
        using (var early = await a.Scenario.CompleteRawAsync(a.Claim, Completion(a)))
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);

        var worker = new CentralUploadRecoveryWorker(fixture.Options, new TenantCentral(a.Root), new OffsetClock(TimeSpan.FromHours(1)), NullLogger<CentralUploadRecoveryWorker>.Instance);
        await worker.RunOnceAsync(CancellationToken.None);
        await worker.RunOnceAsync(CancellationToken.None);

        Assert.Equal(["Published"], await StatesAsync(a));
        using var completed = await a.Scenario.CompleteRawAsync(a.Claim, Completion(a));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        await using var db = fixture.CreatePlatformContext();
        var artifact = await db.BackupArtifacts.AsNoTracking().SingleAsync(row => row.AttemptId == a.Claim.AttemptId);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), artifact.ArtifactChecksum);
    }

    private sealed class StaticCredentialStore(AgentLocalIdentity identity) : IAgentCredentialStore
    {
        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(identity);
        public Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private IStorageProvider AgentClient(Arrangement a, out HttpClient http)
    {
        var address = a.Scenario.World.ServerAddress!;
        var identity = new AgentLocalIdentity(a.Scenario.Agent.AgentId, address, Guid.NewGuid(), new AgentStoredCredential(a.Scenario.Agent.CredentialId, a.Scenario.Agent.Secret, 1));
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = address };
        var destination = new BackupDestinationContract { StorageProvider = "central", StorageExecutionLocation = "Backend", IsPrimary = true };
        var task = new BackupTaskSnapshot
        {
            AttemptId = a.Claim.AttemptId, TenantId = a.Tenant.Value, JobId = a.Job, RunId = a.Run, LeaseToken = a.Claim.LeaseToken,
            LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
            Configuration = new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [destination] }
        };
        return new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(address), new StaticCredentialStore(identity)).CreateBackup(task, destination);
    }

    [Fact]
    public async Task TheAgentClientUploadsOverRealHttpAndReportsTheServersEvidence()
    {
        await using var a = await ArrangeAsync(kestrel: true);
        var provider = AgentClient(a, out var http);
        using var _ = http;
        var data = Content(5 * (int)Mb + 3);
        var key = new StorageObjectKey(a.NewKey());
        var checksum = ContentChecksum.Sha256(SHA256.HashData(data));

        var stored = await provider.PutAsync(key, new MemoryStream(data), new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, data.Length), null, CancellationToken.None);

        Assert.Equal(checksum, stored.Checksum);
        Assert.Equal(data.Length, stored.SizeBytes);
        Assert.Equal(data, await File.ReadAllBytesAsync(a.PathOf(key.Value)));
        Assert.Equal(StorageVerificationStatus.Verified, (await provider.VerifyAsync(key, new StorageVerificationExpectation(data.Length, checksum), CancellationToken.None)).Status);
        Assert.Equal(["Published"], await StatesAsync(a));
    }

    [Fact]
    public async Task TheAgentClientTurnsAnOverQuotaRefusalIntoANonRetryableQuotaFailure()
    {
        await using var a = await ArrangeAsync(limit: 1000, kestrel: true);
        var provider = AgentClient(a, out var http);
        using var _ = http;
        var data = Content(5000);
        var key = new StorageObjectKey(a.NewKey());

        var failure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(key, new MemoryStream(data),
            new StoragePutOptions(StorageOverwritePolicy.Fail, ContentChecksum.Sha256(SHA256.HashData(data)), data.Length), null, CancellationToken.None));

        Assert.Equal(StorageFailureKind.QuotaExceeded, failure.Kind);
        Assert.False(File.Exists(a.PathOf(key.Value)));
        Assert.Empty(await StatesAsync(a));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstBackupMeasuredDecisionControlsCentralUpload(bool fits)
    {
        await using var a = await ArrangeAsync(limit: 2048, firstBackup: true);
        var data = Content(fits ? 1024 : 4096);
        var key = a.NewKey();

        using (var premature = await PutAsync(a, new ByteArrayContent(data), key))
        {
            Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);
            Assert.Equal("quota_exceeded", ErrorOf(premature));
        }
        Assert.False(File.Exists(a.PathOf(key)));

        using var decision = await a.Scenario.AgentCallAsync(a.Claim, "quota-decision",
            new BackupQuotaReservationRequest { LeaseToken = a.Claim.LeaseToken, SizeBytes = data.Length });
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        var decided = AgentWorld.ReadJson(decision);
        Assert.Equal(fits ? "upload" : "discard", decided.GetProperty("decision").GetString());

        if (fits)
        {
            using var upload = await PutAsync(a, new ByteArrayContent(data), key);
            Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
            using var completed = await a.Scenario.CompleteRawAsync(a.Claim, Completion(a));
            Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
            Assert.Equal("Succeeded", (await a.Scenario.RunAsync(a.Run)).GetProperty("status").GetString());
            Assert.Equal(data, await File.ReadAllBytesAsync(a.PathOf(key)));
        }
        else
        {
            Assert.Equal("quota_exceeded", decided.GetProperty("code").GetString());
            using var refused = await PutAsync(a, new ByteArrayContent(data), key);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.False(File.Exists(a.PathOf(key)));
            var finished = await a.Scenario.RunAsync(a.Run);
            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal("QuotaExceeded", finished.GetProperty("reasonCode").GetString());
        }
    }
}

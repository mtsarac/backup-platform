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
using BackupPlatform.Application.Storage;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.Domain.Storage;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

[CollectionDefinition("CentralUploadSerial", DisableParallelization = true)]
public sealed class CentralUploadSerialCollection;

[Collection("CentralUploadSerial")]
public sealed class CentralUploadEndpointTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const long Mb = 1024 * 1024;

    private sealed class TenantCentral(string root) : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
            storageProvider == "central" ? new CentralStorageProvider(new CentralStorageOptions(root, tenantId.Value.ToString("N"))) : null;
        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private sealed class UnboundStorage : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) => null;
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

    private async Task<Arrangement> ArrangeAsync(long? limit = null, long? reservation = null, QuotaEnforcementMode? enforcement = null, bool kestrel = false, bool firstBackup = false, MutableClock? clock = null, bool bound = true, IReadOnlyDictionary<string, string?>? configuration = null)
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "central-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var scenario = await BackupApiScenario.CreateAsync(fixture, configuration, kestrel: kestrel, clock: clock, configureServices: services =>
        {
            services.RemoveAll<IBackupStorageResolver>();
            services.AddSingleton<IBackupStorageResolver>(bound ? new TenantCentral(root) : new UnboundStorage());
        });
        await using (var db = fixture.CreatePlatformContext())
        {
            db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
            if (firstBackup)
            {
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                    BackupTaskProtocol.QuotaBoundedUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
                    BackupTaskProtocol.QuotaDecisionCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
            }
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
                Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Central()],
                EncryptionPolicy = "Off"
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

        using var completed = await a.Scenario.CompleteRawAsync(a.Claim, Completion(a));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        await using var db = fixture.CreatePlatformContext();
        var artifact = await db.BackupArtifacts.AsNoTracking().SingleAsync(row => row.AttemptId == a.Claim.AttemptId);
        Assert.Equal(expected, artifact.ArtifactChecksum);
        Assert.Equal(data.Length, artifact.SizeBytes);
        Assert.Equal(key, (await db.BackupReplicas.AsNoTracking().SingleAsync(row => row.ArtifactId == artifact.Id)).Key);
    }

    [Theory]
    [InlineData(48, false)]
    [InlineData(48, true)]
    [InlineData(128, false)]
    [InlineData(128, true)]
    public async Task ALongDatabaseNameUploadsToCentralStorage(int length, bool encrypted)
    {
        await using var a = await ArrangeAsync();
        var data = Content(1024);
        var key = ManagedBackupLayout.AttemptScope(a.Tenant.Value, a.Job, a.Run, a.Claim.AttemptId) + "/"
            + ManagedBackupLayout.StagedFileName(string.Concat(Enumerable.Repeat("şğü_数据", length))[..length], DateTimeOffset.UtcNow, Guid.NewGuid())
            + (encrypted ? ".bpe" : "");

        using var response = await PutAsync(a, new ByteArrayContent(data), key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(data, await File.ReadAllBytesAsync(a.PathOf(key)));
    }

    [Fact]
    public async Task AKeyThatLeavesNoRoomForATemporaryNameEndsWithAPermanentRefusal()
    {
        await using var a = await ArrangeAsync();
        var scope = ManagedBackupLayout.AttemptScope(a.Tenant.Value, a.Job, a.Run, a.Claim.AttemptId);
        var name = ManagedBackupLayout.StagedFileName("a", DateTimeOffset.UtcNow, Guid.NewGuid());
        var room = StorageObjectKey.MaxLength - scope.Length - name.Length - 2;
        var prefix = string.Concat(Enumerable.Range(0, room).Select(index => index % 100 == 50 ? '/' : 'p'));

        using var response = await PutAsync(a, new ByteArrayContent(Content(1024)), $"{prefix}/{scope}/{name}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("unusable_storage_name", ErrorOf(response));
        Assert.Equal(["Aborted"], await StatesAsync(a));
    }

    [Fact]
    public async Task ARetainedSessionWithAnUnusableTemporaryNameIsRefusedForGoodAndExpires()
    {
        await using var a = await ArrangeAsync();
        var key = a.NewKey();
        using (var drop = await PutRangeAsync(a, new TruncatedContent(Content(512), 1024), key, 0, 1024, 1024))
            Assert.Equal(CentralUploadErrors.Incomplete, ErrorOf(drop));
        var unusable = new string('t', StorageObjectKey.MaxSegmentLength + 1);
        await using (var db = fixture.CreatePlatformContext())
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE central_upload_sessions SET \"TemporaryKey\" = {unusable} WHERE \"AttemptId\" = {a.Claim.AttemptId}");

        using var status = await GetStatusAsync(a, key);
        await new CentralUploadRecoveryWorker(
            fixture.Options, new TenantCentral(a.Root), new OffsetClock(TimeSpan.FromHours(7)), NullLogger<CentralUploadRecoveryWorker>.Instance)
            .RunOnceAsync(CancellationToken.None);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status.StatusCode);
        Assert.Equal(CentralUploadErrors.UnusableName, ErrorOf(status));
        Assert.Equal(["Expired"], await StatesAsync(a));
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
    public async Task AFencedWorkspaceRefusesTheUploadAndKeepsNothing()
    {
        await using var a = await ArrangeAsync();
        var key = a.NewKey();
        await using (var db = fixture.CreatePlatformContext())
        {
            db.WorkspaceFences.Add(new WorkspaceFence(a.Scenario.Setup.Tenant.Id, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        using var response = await PutAsync(a, new ByteArrayContent(Content(1024)), key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var refusal = AgentWorld.ReadJson(response);
        Assert.Equal(WorkspaceFenceRefusal.StorageMoving, refusal.GetProperty("error").GetString());
        Assert.Equal(WorkspaceFenceRefusal.StorageMovingMessage, refusal.GetProperty("message").GetString());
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
            Configuration = new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [destination], EncryptionPolicy = "Off" }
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

    private sealed class ZeroStream(long length) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => _position = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, length - _position);
            Array.Clear(buffer, offset, read);
            _position += read;
            return read;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = (int)Math.Min(buffer.Length, length - _position);
            buffer.Span[..read].Clear();
            _position += read;
            return ValueTask.FromResult(read);
        }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            SeekOrigin.End => length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task AgentAndServerStreamMoreThanTwoGiBWithBoundedAllocations()
    {
        const long length = (long)int.MaxValue + 1;
        using var content = new ZeroStream(length);
        using var hash = SHA256.Create();
        var checksum = ContentChecksum.Sha256(await hash.ComputeHashAsync(content));
        content.Position = 0;
        await using var a = await ArrangeAsync(kestrel: true, clock: new MutableClock(live: true));
        var provider = AgentClient(a, out var http);
        http.Timeout = Timeout.InfiniteTimeSpan;
        using var _ = http;
        var baseline = GC.GetTotalMemory(true);
        long peak = baseline;
        using var sampler = new PeriodicTimer(TimeSpan.FromSeconds(1));
        using var stopSampling = new CancellationTokenSource();
        var renewing = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            try
            {
                while (await timer.WaitForNextTickAsync(stopSampling.Token))
                {
                    using var response = await a.Scenario.RenewRawAsync(a.Claim);
                    Assert.True(response.IsSuccessStatusCode, $"Lease renewal returned {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
                }
            }
            catch (OperationCanceledException) when (stopSampling.IsCancellationRequested) { }
        });
        var sampling = Task.Run(async () =>
        {
            try
            {
                while (await sampler.WaitForNextTickAsync(stopSampling.Token))
                    peak = Math.Max(peak, GC.GetTotalMemory(false));
            }
            catch (OperationCanceledException) when (stopSampling.IsCancellationRequested) { }
        });

        StorageObjectMetadata stored;
        try
        {
            stored = await provider.PutAsync(new StorageObjectKey(a.NewKey()), content,
                new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, length), null, CancellationToken.None);
        }
        catch (StorageException exception)
        {
            throw new InvalidOperationException($"Upload failed with {new DriveInfo(Path.GetPathRoot(a.Root)!).AvailableFreeSpace} free bytes.", exception);
        }
        finally
        {
            stopSampling.Cancel();
            await renewing;
            await sampling;
        }
        Assert.Equal(length, stored.SizeBytes);
        Assert.Equal(checksum, stored.Checksum);
        Assert.True(peak - baseline < 256L * Mb, $"Managed heap grew by {peak - baseline} bytes.");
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

    private sealed class TruncatedContent(byte[] slice, long declaredLength) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = declaredLength;
            return true;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            await stream.WriteAsync(slice);
            await stream.FlushAsync();
        }
    }

    private static Task<HttpResponseMessage> GetStatusAsync(Arrangement a, string key, EnrolledAgent? agent = null, TaskClaim? claim = null)
    {
        var caller = agent ?? a.Scenario.Agent;
        var active = claim ?? a.Claim;
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/agent/tasks/{active.AttemptId}/central-upload");
        request.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(caller.CredentialId, caller.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, active.LeaseToken.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.KeyHeader, key);
        return a.Scenario.World.Anonymous.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PutRangeRawAsync(BackupApiScenario scenario, EnrolledAgent caller, TaskClaim active, HttpContent content,
        string key, long offset, long chunkLength, long totalLength, string? sha = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/agent/tasks/{active.AttemptId}/central-upload") { Content = content };
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Headers.ContentLength = chunkLength;
        if (offset > 0) content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + chunkLength - 1, totalLength);
        request.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(caller.CredentialId, caller.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, active.LeaseToken.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.KeyHeader, key);
        if (sha is not null) request.Headers.Add(TaskStorageProtocol.ChecksumHeader, sha);
        return scenario.World.Anonymous.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PutRangeAsync(Arrangement a, HttpContent content, string key, long offset, long chunkLength, long totalLength,
        string? sha = null, EnrolledAgent? agent = null, TaskClaim? claim = null) =>
        PutRangeRawAsync(a.Scenario, agent ?? a.Scenario.Agent, claim ?? a.Claim, content, key, offset, chunkLength, totalLength, sha);

    [Fact]
    public async Task AnInterruptedUploadResumesFromConfirmedOffsetAndMatchesSha256()
    {
        await using var a = await ArrangeAsync();
        var total = 11 * (int)Mb + 321;
        var data = Content(total);
        var expectedHex = Convert.ToHexStringLower(SHA256.HashData(data));
        var key = a.NewKey();
        var firstCut = 4 * (int)Mb + 123_457;
        var secondCut = 8 * (int)Mb + 910_113;

        using (var initialStatus = await GetStatusAsync(a, key))
        {
            Assert.Equal(HttpStatusCode.OK, initialStatus.StatusCode);
            var body = AgentWorld.ReadJson(initialStatus);
            Assert.Equal(0, body.GetProperty("offsetBytes").GetInt64());
            Assert.False(body.GetProperty("published").GetBoolean());
        }

        using (var drop1 = await PutRangeAsync(a, new TruncatedContent(data[..firstCut], total), key, 0, total, total, sha: expectedHex))
        {
            Assert.Equal(HttpStatusCode.BadRequest, drop1.StatusCode);
            Assert.Equal(CentralUploadErrors.Incomplete, ErrorOf(drop1));
        }
        Assert.Equal(["Open"], await StatesAsync(a));
        Assert.False(File.Exists(a.PathOf(key)));

        await using (var db = fixture.CreatePlatformContext())
        {
            var tempKey = await db.Database.SqlQuery<string>(
                $"SELECT \"TemporaryKey\" AS \"Value\" FROM central_upload_sessions WHERE \"AttemptId\" = {a.Claim.AttemptId}").SingleAsync();
            Assert.True(File.Exists(a.PathOf(tempKey)));
            Assert.Equal(firstCut, new FileInfo(a.PathOf(tempKey)).Length);
        }

        using (var status1 = await GetStatusAsync(a, key))
        {
            Assert.Equal(HttpStatusCode.OK, status1.StatusCode);
            var body = AgentWorld.ReadJson(status1);
            Assert.Equal(firstCut, body.GetProperty("offsetBytes").GetInt64());
            Assert.False(body.GetProperty("published").GetBoolean());
        }

        using (var ahead = await PutRangeAsync(a, new ByteArrayContent(data[(firstCut + 100)..]), key, firstCut + 100, total - firstCut - 100, total, sha: expectedHex))
        {
            Assert.Equal(HttpStatusCode.Conflict, ahead.StatusCode);
            Assert.Equal(CentralUploadErrors.OffsetMismatch, ErrorOf(ahead));
        }

        var remainingAfterFirst = total - firstCut;
        using (var drop2 = await PutRangeAsync(a, new TruncatedContent(data[firstCut..secondCut], remainingAfterFirst), key, firstCut, remainingAfterFirst, total, sha: expectedHex))
        {
            Assert.Equal(HttpStatusCode.BadRequest, drop2.StatusCode);
            Assert.Equal(CentralUploadErrors.Incomplete, ErrorOf(drop2));
        }

        using (var status2 = await GetStatusAsync(a, key))
        {
            Assert.Equal(HttpStatusCode.OK, status2.StatusCode);
            Assert.Equal(secondCut, AgentWorld.ReadJson(status2).GetProperty("offsetBytes").GetInt64());
        }

        var finalTail = data[secondCut..];
        using (var resumed = await PutRangeAsync(a, new ByteArrayContent(finalTail), key, secondCut, finalTail.Length, total, sha: expectedHex))
        {
            Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
            var reply = AgentWorld.ReadJson(resumed);
            Assert.Equal(expectedHex, reply.GetProperty("checksum").GetString());
            Assert.Equal(total, reply.GetProperty("sizeBytes").GetInt64());
        }

        Assert.Equal(["Published"], await StatesAsync(a));
        Assert.DoesNotContain(Directory.EnumerateFiles(a.Root, "*", SearchOption.AllDirectories), path => path.Contains(".partial"));
        Assert.Equal(data, await File.ReadAllBytesAsync(a.PathOf(key)));

        using (var statusPublished = await GetStatusAsync(a, key))
        {
            Assert.Equal(HttpStatusCode.OK, statusPublished.StatusCode);
            var body = AgentWorld.ReadJson(statusPublished);
            Assert.True(body.GetProperty("published").GetBoolean());
            Assert.Equal(total, body.GetProperty("sizeBytes").GetInt64());
            Assert.Equal(expectedHex, body.GetProperty("checksum").GetString());
        }

        using var completed = await a.Scenario.CompleteRawAsync(a.Claim, Completion(a));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
    }

    [Fact]
    public async Task AnAbandonedPartialUploadAndItsQuotaReservationDisappearAfterTheTimeLimit()
    {
        await using var a = await ArrangeAsync(limit: 10 * Mb, reservation: 6 * Mb);
        var total = 6 * (int)Mb;
        var cut = 2 * (int)Mb + 777;
        var data = Content(total);
        var key = a.NewKey();

        using (var drop = await PutRangeAsync(a, new TruncatedContent(data[..cut], total), key, 0, total, total))
        {
            Assert.Equal(HttpStatusCode.BadRequest, drop.StatusCode);
            Assert.Equal(CentralUploadErrors.Incomplete, ErrorOf(drop));
        }

        Assert.Contains(Directory.EnumerateFiles(a.Root, "*", SearchOption.AllDirectories), path => path.Contains(".partial"));

        var earlyWorker = new CentralUploadRecoveryWorker(
            fixture.Options, new TenantCentral(a.Root), new OffsetClock(TimeSpan.FromHours(1)), NullLogger<CentralUploadRecoveryWorker>.Instance);
        await earlyWorker.RunOnceAsync(CancellationToken.None);

        Assert.Equal(["Open"], await StatesAsync(a));
        Assert.Contains(Directory.EnumerateFiles(a.Root, "*", SearchOption.AllDirectories), path => path.Contains(".partial"));
        await using (var dbBefore = fixture.CreatePlatformContext())
        {
            var reservationBefore = await dbBefore.QuotaReservations.AsNoTracking().SingleAsync(r => r.RunId == a.Run);
            Assert.Null(reservationBefore.ReleasedAt);
        }

        var dueWorker = new CentralUploadRecoveryWorker(
            fixture.Options, new TenantCentral(a.Root), new OffsetClock(TimeSpan.FromHours(7)), NullLogger<CentralUploadRecoveryWorker>.Instance);
        await dueWorker.RunOnceAsync(CancellationToken.None);
        await dueWorker.RunOnceAsync(CancellationToken.None);

        Assert.Equal(["Expired"], await StatesAsync(a));
        Assert.DoesNotContain(Directory.EnumerateFiles(a.Root, "*", SearchOption.AllDirectories), path => path.Contains(".partial"));
        Assert.False(File.Exists(a.PathOf(key)));

        await using (var dbAfter = fixture.CreatePlatformContext())
        {
            var reservationAfter = await dbAfter.QuotaReservations.AsNoTracking().SingleAsync(r => r.RunId == a.Run);
            Assert.NotNull(reservationAfter.ReleasedAt);
            var runAfter = await dbAfter.BackupRuns.AsNoTracking().SingleAsync(r => r.Id == a.Run);
            Assert.Equal(BackupPlatform.Domain.Backups.BackupStatus.AgentLost, runAfter.Status);
            Assert.Equal(BackupPlatform.Domain.Backups.BackupFailureCodes.AgentLost, runAfter.TerminalReason);
            Assert.Null(runAfter.CancellationRequestedAt);
        }

        await using var scope = a.Scenario.World.Factory.Services.CreateAsyncScope();
        var usage = await scope.ServiceProvider.GetRequiredService<IStorageUsageService>().GetUsageAsync(a.Tenant, CancellationToken.None);
        Assert.Equal(0, usage!.ReservedBytes);
        Assert.Equal(0, usage.UsedBytes);
    }

    [Fact]
    public async Task ACancelledRunExpiresItsPartialUploadAndReservationWithoutWaitingForTheAgeLimit()
    {
        await using var a = await ArrangeAsync(limit: 10 * Mb, reservation: 4 * Mb);
        var total = 4 * (int)Mb;
        var data = Content(total);
        var key = a.NewKey();

        using (var drop = await PutRangeAsync(a, new TruncatedContent(data[..(int)Mb], total), key, 0, total, total))
            Assert.Equal(HttpStatusCode.BadRequest, drop.StatusCode);

        using (var cancel = await a.Scenario.CancelRawAsync(a.Run))
            Assert.True(cancel.IsSuccessStatusCode);

        var worker = new CentralUploadRecoveryWorker(
            fixture.Options, new TenantCentral(a.Root), new OffsetClock(TimeSpan.FromMinutes(3)), NullLogger<CentralUploadRecoveryWorker>.Instance);
        await worker.RunOnceAsync(CancellationToken.None);

        Assert.Equal(["Expired"], await StatesAsync(a));
        Assert.DoesNotContain(Directory.EnumerateFiles(a.Root, "*", SearchOption.AllDirectories), path => path.Contains(".partial"));
        await using var db = fixture.CreatePlatformContext();
        Assert.NotNull((await db.QuotaReservations.AsNoTracking().SingleAsync(r => r.RunId == a.Run)).ReleasedAt);
    }

    [Fact]
    public async Task ConcurrentUploadsOfOneTenantDoNotExceedItsQuotaInTotal()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "central-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<IBackupStorageResolver>();
            services.AddSingleton<IBackupStorageResolver>(new TenantCentral(root));
        });
        try
        {
            var tenant = scenario.Setup.Tenant.Id;
            var quota = new QuotaWorld(fixture);
            var limit = 10 * Mb;
            await quota.AssignAsync(tenant, await quota.PlanAsync(limit));
            scenario.Clock.Advance(TimeSpan.FromSeconds(2));

            var agents = new List<EnrolledAgent> { scenario.Agent };
            for (var i = 0; i < 3; i++)
                agents.Add(await scenario.World.DeclareBackupCapabilityAsync(await scenario.World.EnrollAsync(scenario.Setup)));

            await using (var capDb = fixture.CreatePlatformContext())
            {
                foreach (var enrolled in agents)
                {
                    capDb.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(enrolled.AgentId), tenant,
                        BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                    capDb.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(enrolled.AgentId), tenant,
                        BackupTaskProtocol.QuotaBoundedUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                    capDb.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(enrolled.AgentId), tenant,
                        BackupTaskProtocol.QuotaDecisionCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                }
                await capDb.SaveChangesAsync();
            }

            var starts = new List<(EnrolledAgent Agent, Guid Job, Guid Run, TaskClaim Claim, string Key)>();
            for (var i = 0; i < agents.Count; i++)
            {
                using var created = await scenario.CreateJobRawAsync(new
                {
                    name = $"Concurrent central {i}", agentId = agents[i].AgentId,
                    configuration = new BackupExecutionConfiguration
                    {
                        Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Central()],
                        EncryptionPolicy = "Off"
                    }
                });
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var job = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
                var run = await scenario.StartRunAsync(job);
                var claim = await scenario.ClaimAsync(agents[i]);
                using var started = await scenario.StartAttemptRawAsync(claim, agent: agents[i]);
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
                var key = ManagedBackupLayout.AttemptScope(tenant.Value, job, run, claim.AttemptId)
                    + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid());
                starts.Add((agents[i], job, run, claim, key));
            }

            var sixMb = Content(6 * (int)Mb);
            var threeMb = Content(3 * (int)Mb);
            var twoMb = Content(2 * (int)Mb);

            var decisions = await Task.WhenAll(
                scenario.AgentCallAsync(starts[0].Claim, "quota-decision", new BackupQuotaReservationRequest { LeaseToken = starts[0].Claim.LeaseToken, SizeBytes = sixMb.Length }, starts[0].Agent),
                scenario.AgentCallAsync(starts[1].Claim, "quota-decision", new BackupQuotaReservationRequest { LeaseToken = starts[1].Claim.LeaseToken, SizeBytes = sixMb.Length }, starts[1].Agent));
            using var d0 = decisions[0];
            using var d1 = decisions[1];
            Assert.Equal(HttpStatusCode.OK, d0.StatusCode);
            Assert.Equal(HttpStatusCode.OK, d1.StatusCode);
            var firstDecision = AgentWorld.ReadJson(d0).GetProperty("decision").GetString();
            var secondDecision = AgentWorld.ReadJson(d1).GetProperty("decision").GetString();
            Assert.Equal(["discard", "upload"], new[] { firstDecision, secondDecision }.Order());
            var winnerIndex = firstDecision == "upload" ? 0 : 1;
            using (var upload = await PutRangeRawAsync(scenario, starts[winnerIndex].Agent, starts[winnerIndex].Claim,
                new ByteArrayContent(sixMb), starts[winnerIndex].Key, 0, sixMb.Length, sixMb.Length))
                Assert.Equal(HttpStatusCode.OK, upload.StatusCode);

            var completeWinner = scenario.SuccessRequest(starts[winnerIndex].Claim);
            var replicaWinner = completeWinner.Artifact!.Replicas.Single() with { StorageProvider = "central", StorageTarget = "central" };
            using (var doneWinner = await scenario.CompleteRawAsync(starts[winnerIndex].Claim,
                completeWinner with { Artifact = completeWinner.Artifact with { Replicas = [replicaWinner] } }, starts[winnerIndex].Agent))
                Assert.Equal(HttpStatusCode.NoContent, doneWinner.StatusCode);
            using (var decision = await scenario.AgentCallAsync(starts[2].Claim, "quota-decision",
                new BackupQuotaReservationRequest { LeaseToken = starts[2].Claim.LeaseToken, SizeBytes = threeMb.Length }, starts[2].Agent))
            {
                Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
                Assert.Equal("upload", AgentWorld.ReadJson(decision).GetProperty("decision").GetString());
            }

            using (var interrupted = await PutRangeRawAsync(scenario, starts[2].Agent, starts[2].Claim,
                new TruncatedContent(threeMb[..(int)Mb], threeMb.Length), starts[2].Key, 0, threeMb.Length, threeMb.Length))
            {
                Assert.Equal(HttpStatusCode.BadRequest, interrupted.StatusCode);
            }

            using (var decision = await scenario.AgentCallAsync(starts[3].Claim, "quota-decision",
                new BackupQuotaReservationRequest { LeaseToken = starts[3].Claim.LeaseToken, SizeBytes = twoMb.Length }, starts[3].Agent))
            {
                Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
                Assert.Equal("discard", AgentWorld.ReadJson(decision).GetProperty("decision").GetString());
            }

            var tail = threeMb[(int)Mb..];
            using (var finishTwo = await PutRangeRawAsync(scenario, starts[2].Agent, starts[2].Claim,
                new ByteArrayContent(tail), starts[2].Key, Mb, tail.Length, threeMb.Length))
            {
                Assert.Equal(HttpStatusCode.OK, finishTwo.StatusCode);
            }

            var completeTwo = scenario.SuccessRequest(starts[2].Claim);
            var replicaTwo = completeTwo.Artifact!.Replicas.Single() with { StorageProvider = "central", StorageTarget = "central" };
            using (var doneTwo = await scenario.CompleteRawAsync(starts[2].Claim,
                completeTwo with { Artifact = completeTwo.Artifact with { Replicas = [replicaTwo] } }, starts[2].Agent))
                Assert.Equal(HttpStatusCode.NoContent, doneTwo.StatusCode);

            await using var scope = scenario.World.Factory.Services.CreateAsyncScope();
            var finalUsage = await scope.ServiceProvider.GetRequiredService<IStorageUsageService>().GetUsageAsync(tenant, CancellationToken.None);
            Assert.Equal(9 * Mb, finalUsage!.UsedBytes);
            Assert.Equal(0, finalUsage.ReservedBytes);
            Assert.True(finalUsage.UsedBytes + finalUsage.ReservedBytes <= limit);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_unbound_workspace_is_refused_with_storage_unavailable()
    {
        await using var a = await ArrangeAsync(bound: false);

        using var response = await PutAsync(a, new ByteArrayContent(Content(1024)), a.NewKey());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("storage_unavailable", AgentWorld.ReadJson(response).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_tenant_without_a_central_scope_is_refused_with_scope_not_configured()
    {
        await using var a = await ArrangeAsync(bound: false, configuration: new Dictionary<string, string?> { ["Backups:Storage:Central:AllTenants"] = "false" });

        using var response = await PutAsync(a, new ByteArrayContent(Content(1024)), a.NewKey());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("storage_scope_not_configured", ErrorOf(response));
    }
}

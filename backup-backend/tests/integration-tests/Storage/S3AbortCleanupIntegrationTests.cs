extern alias AgentCore;
extern alias AgentTransport;

using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AgentCore::BackupPlatform.Agent.Core.Backup;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentTransport::BackupPlatform.Agent.Transport;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.StorageProviders.S3;
using BackupPlatform.StorageProviders.Sftp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class S3AbortCleanupIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string GrantProvider = "s3-multipart-grant";
    private const string CleanupAuditAction = "agent.abort_cleanup";

    private static readonly Dictionary<string, string?> Configuration = new()
    {
        ["Backups:S3:AllowedPrivateNetworks:0"] = "127.0.0.0/8",
        ["Backups:S3:AllowedPrivateNetworks:1"] = "::1/128"
    };

    [Fact]
    public async Task Abort_cleanup_removes_only_the_runs_uncommitted_upload_and_object_and_repeats_as_a_no_op()
    {
        var target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        using var s3 = new HttpClient();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration: Configuration, kestrel: true);
        var tenant = scenario.Setup.Tenant.Id;
        await EnsureS3CapabilityAsync(scenario);
        await CreateBucketAsync(s3, target, bucket, tenant, Guid.NewGuid());
        var ownedConnection = await AddS3ConnectionAsync(scenario, tenant, target, bucket);
        var committedConnection = await AddS3ConnectionAsync(scenario, tenant, target, bucket, isDefault: false);
        var (jobId, claim) = await StartAndFailDirectS3Async(scenario, ownedConnection, committedConnection);
        var (neighborJobId, neighborClaim) = await StartAndFailDirectS3Async(scenario, ownedConnection);

        var ownedOptions = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, ownedConnection);
        var committedOptions = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, committedConnection);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var scope = ManagedBackupLayout.AttemptScope(tenant.Value, jobId, claim.RunId, claim.AttemptId);
        var ownedKey = scope + "/" + ManagedBackupLayout.StagedFileName("owned", DateTimeOffset.UtcNow, Guid.NewGuid());
        var committedKey = scope + "/" + ManagedBackupLayout.StagedFileName("committed", DateTimeOffset.UtcNow, Guid.NewGuid());
        var uploadId = await CreateUploadAsync(s3, ownedOptions, credential, ownedKey);
        await PutObjectAsync(s3, ownedOptions, credential, ownedKey, "owned uncommitted payload");
        await PutObjectAsync(s3, committedOptions, credential, committedKey, "committed payload");
        await SeedGrantAsync(scenario, claim, jobId, ownedConnection, ownedKey, uploadId, status: 0, claim.RunId);
        await SeedCommittedReplicaAsync(tenant, claim, committedConnection, committedKey);
        await SeedGrantAsync(scenario, claim, jobId, committedConnection, committedKey, "committed-upload", status: 0, claim.RunId);
        var neighborKey = ManagedBackupLayout.AttemptScope(tenant.Value, neighborJobId, neighborClaim.RunId, neighborClaim.AttemptId)
            + "/" + ManagedBackupLayout.StagedFileName("neighbor", DateTimeOffset.UtcNow, Guid.NewGuid());
        var neighborUploadId = await CreateUploadAsync(s3, ownedOptions, credential, neighborKey);
        await PutObjectAsync(s3, ownedOptions, credential, neighborKey, "neighboring operation payload");
        await SeedGrantAsync(scenario, neighborClaim, neighborJobId, ownedConnection, neighborKey, neighborUploadId, status: 0, neighborClaim.RunId);
        await ReleaseLeaseAsync(claim);

        using var abortHttp = AbortHttpClient();
        var aborter = Aborter(scenario, abortHttp);
        await aborter.AbortAsync(claim.AttemptId, new RetainedUpload("s3", ownedConnection, ownedKey, uploadId), default);
        Assert.DoesNotContain(await ListUploadsAsync(s3, ownedOptions, credential), upload => upload.UploadId == uploadId);
        Assert.Equal(HttpStatusCode.NotFound, await HeadAsync(s3, ownedOptions, credential, ownedKey));
        Assert.Contains(await ListUploadsAsync(s3, ownedOptions, credential), upload => upload.UploadId == neighborUploadId);
        Assert.Equal(HttpStatusCode.OK, await HeadAsync(s3, ownedOptions, credential, neighborKey));
        using (var abortCommitted = await AbortAccessAsync(scenario, claim, committedConnection))
        {
            Assert.Equal(HttpStatusCode.OK, abortCommitted.StatusCode);
            AssertNoCredentials(await abortCommitted.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.OK, await HeadAsync(s3, committedOptions, credential, committedKey));
        Assert.Equal(2, await GrantStatusAsync(tenant, claim, committedConnection));

        await aborter.AbortAsync(claim.AttemptId, new RetainedUpload("s3", ownedConnection, ownedKey, uploadId), default);
        Assert.Equal(HttpStatusCode.NotFound, await HeadAsync(s3, ownedOptions, credential, ownedKey));
        Assert.Equal(2, await GrantStatusAsync(tenant, claim, ownedConnection));

        await using var auditDb = fixture.CreatePlatformContext();
        var audits = await auditDb.AuditEvents.AsNoTracking()
            .Where(item => item.TenantId == tenant && item.Action == CleanupAuditAction).ToListAsync();
        Assert.NotEmpty(audits);
        Assert.All(audits, audit =>
        {
            Assert.DoesNotContain(target.SecretKey, audit.DetailsJson);
            Assert.DoesNotContain(target.AccessKey, audit.DetailsJson);
            Assert.DoesNotContain("X-Amz-Signature", audit.DetailsJson);
            Assert.DoesNotContain(ownedKey, audit.DetailsJson);
            Assert.DoesNotContain(uploadId, audit.DetailsJson);
        });
    }

    [Fact]
    public async Task Abort_cleanup_refuses_to_delete_a_grant_key_outside_the_run()
    {
        var target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        using var s3 = new HttpClient();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration: Configuration, kestrel: true);
        var tenant = scenario.Setup.Tenant.Id;
        await EnsureS3CapabilityAsync(scenario);
        await CreateBucketAsync(s3, target, bucket, tenant, Guid.NewGuid());
        var connectionId = await AddS3ConnectionAsync(scenario, tenant, target, bucket);
        var (jobId, claim) = await StartAndFailDirectS3Async(scenario, connectionId);

        var options = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, connectionId);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var foreignRun = Guid.NewGuid();
        var foreignKey = ManagedBackupLayout.AttemptScope(tenant.Value, jobId, foreignRun, claim.AttemptId)
            + "/" + ManagedBackupLayout.StagedFileName("neighbor", DateTimeOffset.UtcNow, Guid.NewGuid());
        var uploadId = await CreateUploadAsync(s3, options, credential, foreignKey);
        await PutObjectAsync(s3, options, credential, foreignKey, "neighboring operation payload");
        await SeedGrantAsync(scenario, claim, jobId, connectionId, foreignKey, uploadId, status: 0, foreignRun);
        await ReleaseLeaseAsync(claim);

        using (var abort = await AbortAccessAsync(scenario, claim, connectionId))
            Assert.Equal(HttpStatusCode.OK, abort.StatusCode);

        Assert.Contains(await ListUploadsAsync(s3, options, credential), upload => upload.UploadId == uploadId);
        Assert.Equal(HttpStatusCode.OK, await HeadAsync(s3, options, credential, foreignKey));

        await using var auditDb = fixture.CreatePlatformContext();
        var audit = Assert.Single(await auditDb.AuditEvents.AsNoTracking()
            .Where(item => item.TenantId == tenant && item.Action == CleanupAuditAction).ToListAsync());
        Assert.Contains("key_outside_run", audit.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain(target.SecretKey, audit.DetailsJson);
        Assert.DoesNotContain("X-Amz-Signature", audit.DetailsJson);
    }

    [Fact]
    public async Task Abort_cleanup_removes_the_partial_of_a_direct_sftp_upload_and_accepts_a_cleanup_failure()
    {
        var sftp = SftpServer.Current;
        var configuration = new Dictionary<string, string?> { ["Backups:Sftp:AllowedPrivateNetworks:0"] = "127.0.0.0/8", ["Backups:Sftp:AllowedPrivateNetworks:1"] = "::1/128" };
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration: configuration, kestrel: true);
        var tenant = scenario.Setup.Tenant.Id;
        await using (var capabilities = fixture.CreatePlatformContext())
        {
            capabilities.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), tenant, "storage.sftp", CapabilitySupport.Supported, null, "test", DateTimeOffset.UtcNow));
            await capabilities.SaveChangesAsync();
        }
        var connectionId = Guid.NewGuid();
        var reference = "sc-" + connectionId.ToString("N") + "-abort";
        await scenario.World.Factory.Services.GetRequiredService<ISecretStore>().SetAsync(new SecretReference(reference),
            new SecretValue(JsonSerializer.Serialize(new Dictionary<string, string> { ["password"] = sftp.Password })), default);
        await using (var db = fixture.CreatePlatformContext())
        {
            var connection = new StorageConnection(connectionId, tenant, "Abort SFTP", "sftp", StorageOwnership.TenantManaged, new Dictionary<string, string>
            {
                ["host"] = sftp.Host, ["port"] = sftp.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), ["username"] = sftp.User,
                ["authenticationType"] = "password", ["remoteBaseDirectory"] = sftp.BaseDirectory, ["hostKeyFingerprint"] = sftp.Fingerprint
            }, false, DateTimeOffset.UtcNow);
            connection.AttachSecret(reference, ["password"], DateTimeOffset.UtcNow);
            db.StorageConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        var (jobId, claim) = await StartAndFailDirectAsync(scenario, "sftp", connectionId);
        await ReleaseLeaseAsync(claim);
        var scope = ManagedBackupLayout.AttemptScope(tenant.Value, jobId, claim.RunId, claim.AttemptId);
        var fileName = ManagedBackupLayout.StagedFileName("abandoned", DateTimeOffset.UtcNow, Guid.NewGuid());
        var partial = new StorageObjectKey($"{scope}/{TemporaryObjectName.Fixed(fileName)}");
        var storage = new SftpStorageProvider(new SftpStorageOptions(sftp.Host, sftp.Port, sftp.User, "password", sftp.BaseDirectory, sftp.Fingerprint, tenant.Value, connectionId),
            _ => ValueTask.FromResult(new SftpCredential(sftp.Password, null, null)), new SftpNetworkOptions(allowedPrivateNetworks: ["127.0.0.0/8", "::1/128"]));
        await storage.PutAsync(partial, new MemoryStream("half written"u8.ToArray()), new(StorageOverwritePolicy.Fail), null, default);
        using var http = AbortHttpClient();
        var aborter = Aborter(scenario, http);
        var upload = new RetainedUpload("sftp", connectionId, $"{scope}/{fileName}", "sftp-v1");

        await aborter.AbortAsync(claim.AttemptId, upload with { ProviderState = "not-a-state" }, default);
        Assert.True(await storage.ExistsAsync(partial, default));

        await aborter.AbortAsync(claim.AttemptId, upload, default);

        Assert.False(await storage.ExistsAsync(partial, default));
    }

    [Theory]
    [InlineData(StorageProviderTypes.Sftp)]
    [InlineData(StorageProviderTypes.Smb)]
    public async Task Abort_cleanup_releases_agent_staging_when_the_server_cannot_reach_the_target(string provider)
    {
        var configuration = provider == StorageProviderTypes.Smb
            ? new Dictionary<string, string?> { ["Backups:Smb:AllowedPrivateNetworks:0"] = "127.0.0.0/8" }
            : new Dictionary<string, string?>();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration: configuration, kestrel: true);
        var tenant = scenario.Setup.Tenant.Id;
        var connectionId = Guid.NewGuid();
        var reference = "sc-" + connectionId.ToString("N") + "-abort";
        await scenario.World.Factory.Services.GetRequiredService<ISecretStore>().SetAsync(new SecretReference(reference),
            new SecretValue(JsonSerializer.Serialize(new Dictionary<string, string> { ["password"] = "unused" })), default);
        await using (var db = fixture.CreatePlatformContext())
        {
            var connection = provider == StorageProviderTypes.Smb
                ? new StorageConnection(connectionId, tenant, "Abort SMB", StorageProviderTypes.Smb, StorageOwnership.TenantManaged,
                    new Dictionary<string, string> { ["host"] = "127.0.0.254", ["share"] = "backups", ["username"] = "backup" }, false, DateTimeOffset.UtcNow)
                : new StorageConnection(connectionId, tenant, "Abort SFTP", StorageProviderTypes.Sftp, StorageOwnership.TenantManaged,
                    new Dictionary<string, string>
                    {
                        ["host"] = "192.168.50.1", ["port"] = "22", ["username"] = "backup", ["authenticationType"] = "password",
                        ["remoteBaseDirectory"] = "/backups", ["hostKeyFingerprint"] = Convert.ToBase64String(new byte[32])
                    }, false, DateTimeOffset.UtcNow);
            connection.AttachSecret(reference, ["password"], DateTimeOffset.UtcNow);
            db.StorageConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        var (jobId, claim) = await StartAndFailDirectAsync(scenario, provider, connectionId);
        await ReleaseLeaseAsync(claim);
        var staging = Directory.CreateTempSubdirectory("bp-abort-");
        try
        {
            var artifactName = ManagedBackupLayout.StagedFileName("Sales", DateTimeOffset.UtcNow, Guid.NewGuid());
            var stagedPath = Path.Combine(staging.FullName, artifactName);
            await File.WriteAllBytesAsync(stagedPath, new byte[32]);
            File.SetLastWriteTimeUtc(stagedPath, DateTime.UtcNow.AddDays(-1));
            var scope = ManagedBackupLayout.AttemptScope(tenant.Value, jobId, claim.RunId, claim.AttemptId);
            var key = $"{scope}/{artifactName}";
            var providerState = provider == StorageProviderTypes.Smb ? TemporaryObjectName.Unique(artifactName) : "sftp-v1";
            var journal = Path.Combine(staging.FullName, $"transfer-{claim.AttemptId:N}.json");
            await File.WriteAllTextAsync(journal, JsonSerializer.Serialize(new
            {
                Artifact = new { FileName = artifactName },
                SourceFile = new { FileName = artifactName },
                Uploads = new[] { new RetainedUpload(provider, connectionId, key, providerState) }
            }));
            using var http = AbortHttpClient();
            var aborter = Aborter(scenario, http);
            var cleaner = new StagingCleaner(new AgentStagingDirectory(new AgentPath(staging.FullName)), new StagingUsageRegistry(), TimeProvider.System,
                NullLogger<StagingCleaner>.Instance, (_, _) => Task.FromResult(true), aborter);

            await cleaner.RunAsync(new StagingCleanupOptions { MinimumAge = TimeSpan.Zero }, default);

            Assert.False(File.Exists(journal));
            Assert.False(File.Exists(stagedPath));
        }
        finally { staging.Delete(true); }
    }

    [Fact]
    public async Task Abort_cleanup_releases_agent_staging_when_the_server_cannot_reach_the_ftp_server()
    {
        var configuration = new Dictionary<string, string?> { ["Backups:Ftp:AllowedPrivateNetworks:0"] = "127.0.0.0/8" };
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration: configuration, kestrel: true);
        var tenant = scenario.Setup.Tenant.Id;
        var connectionId = Guid.NewGuid();
        var reference = "sc-" + connectionId.ToString("N") + "-abort";
        await scenario.World.Factory.Services.GetRequiredService<ISecretStore>().SetAsync(new SecretReference(reference),
            new SecretValue(JsonSerializer.Serialize(new Dictionary<string, string> { ["password"] = "unused" })), default);
        await using (var db = fixture.CreatePlatformContext())
        {
            var connection = new StorageConnection(connectionId, tenant, "Abort FTP", StorageProviderTypes.Ftp, StorageOwnership.TenantManaged,
                new Dictionary<string, string> { ["host"] = "127.0.0.254", ["port"] = "21", ["username"] = "backup", ["encryption"] = "ftps" }, false, DateTimeOffset.UtcNow);
            connection.AttachSecret(reference, ["password"], DateTimeOffset.UtcNow);
            db.StorageConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        var (jobId, claim) = await StartAndFailDirectAsync(scenario, StorageProviderTypes.Ftp, connectionId);
        await ReleaseLeaseAsync(claim);
        var staging = Directory.CreateTempSubdirectory("bp-ftp-abort-");
        try
        {
            var artifactName = ManagedBackupLayout.StagedFileName("Sales", DateTimeOffset.UtcNow, Guid.NewGuid());
            var stagedPath = Path.Combine(staging.FullName, artifactName);
            await File.WriteAllBytesAsync(stagedPath, new byte[32]);
            File.SetLastWriteTimeUtc(stagedPath, DateTime.UtcNow.AddDays(-1));
            var scope = ManagedBackupLayout.AttemptScope(tenant.Value, jobId, claim.RunId, claim.AttemptId);
            var key = $"{scope}/{artifactName}";
            var journal = Path.Combine(staging.FullName, $"transfer-{claim.AttemptId:N}.json");
            await File.WriteAllTextAsync(journal, JsonSerializer.Serialize(new
            {
                Artifact = new { FileName = artifactName },
                SourceFile = new { FileName = artifactName },
                Uploads = new[] { new RetainedUpload(StorageProviderTypes.Ftp, connectionId, key, TemporaryObjectName.Unique(artifactName)) }
            }));
            using var http = AbortHttpClient();
            var aborter = Aborter(scenario, http);
            var cleaner = new StagingCleaner(new AgentStagingDirectory(new AgentPath(staging.FullName)), new StagingUsageRegistry(), TimeProvider.System,
                NullLogger<StagingCleaner>.Instance, (_, _) => Task.FromResult(true), aborter);

            await cleaner.RunAsync(new StagingCleanupOptions { MinimumAge = TimeSpan.Zero }, default);

            Assert.False(File.Exists(journal));
            Assert.False(File.Exists(stagedPath));
        }
        finally { staging.Delete(true); }
    }

    private async Task EnsureS3CapabilityAsync(BackupApiScenario scenario)
    {
        await using var capabilities = fixture.CreatePlatformContext();
        capabilities.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), scenario.Setup.Tenant.Id,
            "storage.s3", CapabilitySupport.Supported, null, "test", DateTimeOffset.UtcNow));
        await capabilities.SaveChangesAsync();
    }

    private Task<(Guid JobId, TaskClaim Claim)> StartAndFailDirectS3Async(BackupApiScenario scenario, params Guid[] connectionIds) =>
        StartAndFailDirectAsync(scenario, "s3", connectionIds);

    private async Task<(Guid JobId, TaskClaim Claim)> StartAndFailDirectAsync(BackupApiScenario scenario, string provider, params Guid[] connectionIds)
    {
        using var created = await scenario.CreateJobRawAsync(new
        {
            name = "Direct abort job " + Guid.NewGuid().ToString("N"),
            agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Database = "master",
                Host = "sql-server",
                IntegratedSecurity = true,
                Destinations = connectionIds.Select((id, index) => BackupTestDestinations.Direct(provider, id, primary: index == 0)).ToArray(),
                EncryptionPolicy = "Off"
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        await scenario.StartRunAsync(jobId);
        var claim = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(claim);
        using var failed = await scenario.FailRawAsync(claim, "DatabaseUnavailable");
        Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);
        return (jobId, claim);
    }

    private async Task<Guid> AddS3ConnectionAsync(BackupApiScenario scenario, TenantId tenant, S3TargetServer target, string bucket, bool isDefault = true)
    {
        var connectionId = Guid.NewGuid();
        await using var db = fixture.CreatePlatformContext();
        var now = DateTimeOffset.UtcNow;
        var connection = new StorageConnection(connectionId, tenant, "Direct S3 " + connectionId.ToString("N")[..8], StorageProviderTypes.S3,
            StorageOwnership.TenantManaged, new Dictionary<string, string>
            {
                ["endpoint"] = target.Endpoint.ToString(),
                ["bucket"] = bucket,
                ["region"] = "us-east-1"
            }, isDefault, now);
        connection.AttachSecret($"sc-{connectionId:N}-secret", ["accessKey", "secretKey"], now);
        db.StorageConnections.Add(connection);
        await db.SaveChangesAsync();
        var secrets = scenario.World.Factory.Services.GetRequiredService<ISecretStore>();
        await secrets.SetAsync(new SecretReference($"sc-{connectionId:N}-secret"),
            new SecretValue(JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["accessKey"] = target.AccessKey,
                ["secretKey"] = target.SecretKey
            })), default);
        return connectionId;
    }


    private async Task SeedCommittedReplicaAsync(TenantId tenant, TaskClaim claim, Guid destinationId, string key)
    {
        var now = DateTimeOffset.UtcNow;
        var checksum = new string('b', 64);
        var artifact = new BackupArtifact(Guid.NewGuid(), tenant, claim.AttemptId, 42, checksum, checksum, "sha256", now, "{}", "{}");
        var replica = new BackupReplica(Guid.NewGuid(), tenant, artifact.Id, StorageProviderTypes.S3, destinationId.ToString("D"),
            key, 42, checksum, "sha256", "Verified", "ReadBack", now, now,
            BackupStorageExecutionLocation.Backend, storageConnectionId: destinationId);
        artifact.AddReplica(replica);
        await using var db = fixture.CreatePlatformContext();
        db.BackupArtifacts.Add(artifact);
        db.BackupReplicas.Add(replica);
        await db.SaveChangesAsync();
    }

    private async Task SeedGrantAsync(BackupApiScenario scenario, TaskClaim claim, Guid jobId, Guid destinationId, string key,
        string uploadId, int status, Guid runId)
    {
        var state = JsonSerializer.Serialize(new
        {
            ownerId = claim.AttemptId,
            destinationId,
            agentId = scenario.Agent.AgentId,
            runId,
            jobId,
            key,
            uploadId,
            expectedLength = 1024L,
            expectedChecksum = new string('a', 64),
            partSizeBytes = 8L * 1024 * 1024,
            createdAt = DateTimeOffset.UtcNow,
            status
        });
        await using var db = fixture.CreatePlatformContext();
        db.Set<TransferCheckpoint>().Add(new TransferCheckpoint(scenario.Setup.Tenant.Id, claim.AttemptId, GrantProvider,
            destinationId, 0, state, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
    }

    private async Task<int> GrantStatusAsync(TenantId tenant, TaskClaim claim, Guid destinationId)
    {
        await using var db = fixture.CreatePlatformContext();
        var row = await db.Set<TransferCheckpoint>().AsNoTracking().SingleAsync(x => x.TenantId == tenant
            && x.AttemptId == claim.AttemptId && x.StorageProvider == GrantProvider && x.DestinationId == destinationId);
        using var document = JsonDocument.Parse(row.ProviderState!);
        return document.RootElement.GetProperty("status").GetInt32();
    }


    private static async Task CreateBucketAsync(HttpClient s3, S3TargetServer target, string bucket, TenantId tenant, Guid connectionId)
    {
        var options = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, connectionId);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var now = DateTimeOffset.UtcNow;
        using var response = await s3.PutAsync(S3Presigner.Presign(options, credential, HttpMethod.Put, null, null, now.AddMinutes(5), now), null);
        Assert.True(response.IsSuccessStatusCode, "The S3 bucket could not be created.");
    }

    private static async Task<string> CreateUploadAsync(HttpClient s3, S3StorageOptions options, S3Credential credential, string key)
    {
        var now = DateTimeOffset.UtcNow;
        var url = S3Presigner.Presign(options, credential, HttpMethod.Post, new StorageObjectKey(key),
            new Dictionary<string, string> { ["uploads"] = "" }, now.AddMinutes(5), now);
        using var response = await s3.PostAsync(url, new ByteArrayContent([]));
        Assert.True(response.IsSuccessStatusCode, "The multipart upload could not be created.");
        var document = XDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.Descendants().Single(element => element.Name.LocalName == "UploadId").Value;
    }

    private static async Task PutObjectAsync(HttpClient s3, S3StorageOptions options, S3Credential credential, string key, string body)
    {
        var now = DateTimeOffset.UtcNow;
        var url = S3Presigner.Presign(options, credential, HttpMethod.Put, new StorageObjectKey(key), null, now.AddMinutes(5), now);
        using var response = await s3.PutAsync(url, new ByteArrayContent(Encoding.UTF8.GetBytes(body)));
        Assert.True(response.IsSuccessStatusCode, $"The S3 object could not be seeded: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<HttpStatusCode> HeadAsync(HttpClient s3, S3StorageOptions options, S3Credential credential, string key)
    {
        var now = DateTimeOffset.UtcNow;
        var url = S3Presigner.Presign(options, credential, HttpMethod.Head, new StorageObjectKey(key), null, now.AddMinutes(5), now);
        using var response = await s3.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        return response.StatusCode;
    }

    private async Task ReleaseLeaseAsync(TaskClaim claim)
    {
        await using var db = fixture.CreatePlatformContext();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE backup_run_attempts SET \"LeaseToken\" = NULL, \"LeaseExpiresAt\" = NULL WHERE \"Id\" = {claim.AttemptId}");
    }

    private static async Task<IReadOnlyList<(string Key, string UploadId)>> ListUploadsAsync(HttpClient s3, S3StorageOptions options, S3Credential credential)
    {
        var now = DateTimeOffset.UtcNow;
        var prefix = $"tenants/{options.TenantId:N}/connections/{options.ConnectionId:N}/";
        var url = S3Presigner.Presign(options, credential, HttpMethod.Get, null,
            new Dictionary<string, string> { ["uploads"] = "", ["prefix"] = prefix }, now.AddMinutes(5), now);
        using var response = await s3.GetAsync(url);
        Assert.True(response.IsSuccessStatusCode, "The multipart uploads could not be listed.");
        var document = XDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.Descendants().Where(element => element.Name.LocalName == "Upload")
            .Select(element => (
                Key: element.Elements().Single(child => child.Name.LocalName == "Key").Value,
                UploadId: element.Elements().Single(child => child.Name.LocalName == "UploadId").Value))
            .ToArray();
    }

    private static HttpClient AbortHttpClient() =>
        new(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });

    private static HttpRetainedUploadAborter Aborter(BackupApiScenario scenario, HttpClient http)
    {
        var identity = new AgentLocalIdentity(scenario.Agent.AgentId, scenario.World.ServerAddress!, Guid.NewGuid(),
            new AgentStoredCredential(scenario.Agent.CredentialId, scenario.Agent.Secret, 1));
        return new HttpRetainedUploadAborter(http, new AgentBackendEndpoint(scenario.World.ServerAddress!),
            new StaticCredentialStore(identity));
    }

    private sealed class StaticCredentialStore(AgentLocalIdentity identity) : IAgentCredentialStore
    {
        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(identity);
        public Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static async Task<HttpResponseMessage> AbortAccessAsync(BackupApiScenario scenario, TaskClaim claim, Guid destination)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId:D}/storage/abort-access");
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.DestinationHeader, destination.ToString("D"));
        return await scenario.World.Anonymous.SendAsync(request);
    }

    private static void AssertNoCredentials(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return;
        using var document = JsonDocument.Parse(body);
        foreach (var name in new[] { "accessKey", "secretKey", "sessionToken", "configuration" })
            Assert.False(document.RootElement.TryGetProperty(name, out _), $"The abort response exposed {name}.");
    }
}

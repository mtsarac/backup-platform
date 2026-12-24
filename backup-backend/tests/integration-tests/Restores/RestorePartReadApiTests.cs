using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static BackupPlatform.IntegrationTests.RestoreApiScenario;

namespace BackupPlatform.IntegrationTests;

public sealed class RestorePartReadApiTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string Central = "central/content";
    private const string Metadata = "central/metadata";
    private const string Key = "artifact-key";
    private const string Access = "storage/access";

    private sealed class TenantCentral(string root) : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
            storageProvider == "central" ? new CentralStorageProvider(new CentralStorageOptions(root, tenantId.Value.ToString("N"))) : null;
        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private sealed record Part(AcceptedBackup Backup, Guid ReplicaId, byte[] Data);

    private sealed class Chain(RestoreApiScenario scenario, string root, RestoreTask task, Part full, Part log, Part outside) : IAsyncDisposable
    {
        public RestoreApiScenario Scenario { get; } = scenario;
        public RestoreTask Task { get; } = task;
        public Part Full { get; } = full;
        public Part Log { get; } = log;
        public Part Outside { get; } = outside;

        public async ValueTask DisposeAsync()
        {
            await Scenario.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private async Task<Chain> ArrangeAsync(Func<Guid, Task>? beforeClaim = null, int moreLogParts = 0)
    {
        var root = Path.Combine(Path.GetTempPath(), "restore-part-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var scenario = await CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<IBackupStorageResolver>();
            services.AddSingleton<IBackupStorageResolver>(new TenantCentral(root));
        });

        async Task<Part> BackUpAsync(string job, byte fill)
        {
            var backup = await scenario.AcceptBackupAsync(jobName: job);
            var data = Enumerable.Repeat(fill, 4096 + fill).ToArray();
            var checksum = Convert.ToHexStringLower(SHA256.HashData(data));
            await scenario.ExecuteAsync("""
                WITH artifact AS (UPDATE backup_artifacts SET "ArtifactChecksum" = @c, "SizeBytes" = @s WHERE "Id" = @a RETURNING 1)
                UPDATE backup_replicas SET "Checksum" = @c, "SizeBytes" = @s WHERE "ArtifactId" = @a
                """, ("c", checksum), ("s", (long)data.Length), ("a", backup.ArtifactId));
            var path = Path.Combine(root, "tenants", scenario.TenantId.ToString("N"), backup.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, data);
            await using var db = fixture.CreatePlatformContext();
            var replicaId = await db.BackupReplicas.Where(replica => replica.ArtifactId == backup.ArtifactId).Select(replica => replica.Id).SingleAsync();
            return new Part(backup, replicaId, data);
        }

        var full = await BackUpAsync("part-full", 1);
        var log = await BackUpAsync("part-log", 2);
        var outside = await BackUpAsync("part-outside", 3);
        var operationId = (await scenario.StartAsync(full.Backup.ArtifactId)).GetProperty("id").GetGuid();
        await using (var db = fixture.CreatePlatformContext())
        {
            var operation = await db.RestoreOperations.Include(entity => entity.Parts).Include(entity => entity.Pins).SingleAsync(entity => entity.Id == operationId);
            var now = scenario.Clock.GetUtcNow();
            db.Add(operation.QueuePart(Guid.NewGuid(), BackupTypes.TransactionLog, now, artifactId: log.Backup.ArtifactId, replicaId: log.ReplicaId));
            db.Add(operation.PinReplica(log.ReplicaId, now));
            for (var index = 0; index < moreLogParts; index++)
            {
                db.Add(operation.QueuePart(Guid.NewGuid(), BackupTypes.TransactionLog, now, artifactId: log.Backup.ArtifactId, replicaId: log.ReplicaId));
                db.Add(operation.PinReplica(log.ReplicaId, now));
            }
            await db.SaveChangesAsync();
        }
        if (beforeClaim is not null)
        {
            await beforeClaim(log.ReplicaId);
            Assert.Null(await scenario.PollRestoreAsync());
            return new Chain(scenario, root, new RestoreTask(operationId, Guid.Empty, Guid.Empty, default), full, log, outside);
        }
        var task = await scenario.MustPollRestoreAsync();
        using var started = await scenario.StartAttemptRawAsync(task);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        return new Chain(scenario, root, task, full, log, outside);
    }

    private static Task<HttpResponseMessage> CallAsync(Chain chain, string route, Guid? artifactId, EnrolledAgent? caller = null, Guid? operationId = null,
        string? catalogKey = null)
    {
        caller ??= chain.Scenario.Agent;
        var method = route is Key or Access ? HttpMethod.Post : HttpMethod.Get;
        var query = catalogKey is null ? string.Empty : "?key=" + Uri.EscapeDataString(catalogKey);
        var request = new HttpRequestMessage(method, $"/api/agent/restore-tasks/{chain.Task.AttemptId}/{route}{query}");
        request.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(caller.CredentialId, caller.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, chain.Task.LeaseToken.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.RestoreHeader, (operationId ?? chain.Task.OperationId).ToString("D"));
        if (artifactId is { } named) request.Headers.Add(TaskStorageProtocol.ArtifactHeader, named.ToString("D"));
        return chain.Scenario.World.Anonymous.SendAsync(request);
    }

    private static string Error(HttpResponseMessage response) => AgentWorld.ReadJson(response).GetProperty("error").GetString()!;

    private async Task<Guid> ConnectAsync(Chain chain, string provider, Dictionary<string, string> configuration, Dictionary<string, string> secret)
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var connection = new StorageConnection(id, new TenantId(chain.Scenario.TenantId), "Part " + provider, provider,
            StorageOwnership.TenantManaged, StorageQuotaScopes.Tenant, configuration, true, now);
        connection.AttachSecret($"sc-{id:N}-secret", [.. secret.Keys], now);
        await using (var db = fixture.CreatePlatformContext())
        {
            db.StorageConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        await chain.Scenario.World.Factory.Services.GetRequiredService<ISecretStore>()
            .SetAsync(new SecretReference($"sc-{id:N}-secret"), new SecretValue(JsonSerializer.Serialize(secret)), default);
        return id;
    }

    private static Task MoveLogCopyAsync(Chain chain, string provider, Guid connectionId, string key) =>
        chain.Scenario.ExecuteAsync("""
            UPDATE backup_replicas SET "StorageProvider" = @p, "StorageTarget" = @t, "StorageConnectionId" = @i, "Key" = @k WHERE "Id" = @r
            """, ("p", provider), ("t", connectionId.ToString("D")), ("i", connectionId), ("k", key), ("r", chain.Log.ReplicaId));

    private static string ManagedKey(Chain chain) =>
        ManagedBackupLayout.AttemptScope(chain.Scenario.TenantId, chain.Log.Backup.JobId, chain.Log.Backup.RunId, chain.Log.Backup.AttemptId) + "/part-log.trn";

    [Fact]
    public async Task EachPartIsReadFromItsOwnCopy()
    {
        await using var chain = await ArrangeAsync();

        foreach (var part in new[] { chain.Full, chain.Log })
        {
            using var content = await CallAsync(chain, Central, part.Backup.ArtifactId);
            using var metadata = await CallAsync(chain, Metadata, part.Backup.ArtifactId);

            Assert.Equal(HttpStatusCode.OK, content.StatusCode);
            Assert.Equal(part.Data, await content.Content.ReadAsByteArrayAsync());
            Assert.Equal(part.Backup.Key, AgentWorld.ReadJson(metadata).GetProperty("key").GetString());
        }
    }

    [Fact]
    public async Task AnEncryptedLaterPartYieldsItsOwnDek()
    {
        await using var chain = await ArrangeAsync();
        await using var scope = chain.Scenario.World.Factory.Services.CreateAsyncScope();
        var key = await TenantWrapKeyStoreFacade.From(scope.ServiceProvider).EnsureActiveAsync(new TenantId(chain.Scenario.TenantId), default);
        var dek = RandomNumberGenerator.GetBytes(32);
        using (var rsa = RSA.Create())
        {
            rsa.ImportSubjectPublicKeyInfo(key.PublicKeySpki, out _);
            await chain.Scenario.ExecuteAsync("""
                UPDATE backup_artifacts SET "Format" = 'v2-bpe', "EncryptionKeyId" = @k, "EncryptionKeyVersion" = @v, "EncryptionWrappedDekBase64" = @w WHERE "Id" = @a
                """, ("k", key.KeyId), ("v", key.Version), ("w", Convert.ToBase64String(rsa.Encrypt(dek, RSAEncryptionPadding.OaepSHA256))),
                ("a", chain.Log.Backup.ArtifactId));
        }

        using var response = await CallAsync(chain, Key, chain.Log.Backup.ArtifactId);
        using var plain = await CallAsync(chain, Key, chain.Full.Backup.ArtifactId);

        Assert.Equal(Convert.ToBase64String(dek), AgentWorld.ReadJson(response).GetProperty("dekBase64").GetString());
        Assert.Equal("artifact_not_encrypted", Error(plain));
        Assert.StartsWith("Part 1: ", AgentWorld.ReadJson(plain).GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(Central)]
    [InlineData(Metadata)]
    [InlineData(Key)]
    [InlineData(Access)]
    public async Task OnlyThePartsOfTheOwnRestoreCanBeNamed(string route)
    {
        await using var chain = await ArrangeAsync();
        var otherTenant = await chain.Scenario.World.CreateTenantAsync();
        var intruder = await chain.Scenario.World.DeclareBackupCapabilityAsync(await chain.Scenario.World.EnrollAsync(otherTenant));

        using var outsidePart = await CallAsync(chain, route, chain.Outside.Backup.ArtifactId);
        using var inventedPart = await CallAsync(chain, route, Guid.NewGuid());
        using var unnamedPart = await CallAsync(chain, route, null);
        using var foreignOperation = await CallAsync(chain, route, chain.Log.Backup.ArtifactId, operationId: Guid.NewGuid());
        using var foreignTenant = await CallAsync(chain, route, chain.Log.Backup.ArtifactId, intruder);

        Assert.Equal("not_part_of_restore", Error(outsidePart));
        Assert.Equal("not_part_of_restore", Error(inventedPart));
        Assert.Equal(HttpStatusCode.BadRequest, unnamedPart.StatusCode);
        Assert.Equal("lease_conflict", Error(foreignOperation));
        Assert.Equal("lease_conflict", Error(foreignTenant));
    }

    [Theory]
    [InlineData(Central)]
    [InlineData(Metadata)]
    [InlineData(Key)]
    [InlineData(Access)]
    [InlineData("storage/catalog")]
    public async Task ARefusedForeignPartIsAudited(string route)
    {
        await using var chain = await ArrangeAsync();

        using var response = await CallAsync(chain, route, chain.Outside.Backup.ArtifactId, catalogKey: route == "storage/catalog" ? chain.Outside.Backup.Key : null);

        Assert.Equal("not_part_of_restore", Error(response));
        await using var db = fixture.CreatePlatformContext();
        var tenant = new TenantId(chain.Scenario.TenantId);
        Assert.Single(await db.AuditEvents.AsNoTracking().Where(entry => entry.TenantId == tenant && entry.Action == AuditActions.AgentAccessGrantRefused).ToListAsync());
    }

    [Theory]
    [InlineData(StorageProviderTypes.Central, "DeletePending", true)]
    [InlineData(StorageProviderTypes.Central, "Failed", false)]
    [InlineData(StorageProviderTypes.S3, "DeletePending", true)]
    [InlineData(StorageProviderTypes.S3, "Failed", false)]
    public async Task OnlyAReadableCopyIsGivenOut(string provider, string state, bool readable)
    {
        await using var chain = await ArrangeAsync();
        var route = Central;
        if (provider == StorageProviderTypes.S3)
        {
            var connection = await ConnectAsync(chain, provider,
                new() { ["endpoint"] = "https://s3.example.test/", ["bucket"] = "backups", ["region"] = "us-east-1" },
                new() { ["accessKey"] = "test-access", ["secretKey"] = "test-secret" });
            await MoveLogCopyAsync(chain, provider, connection, ManagedKey(chain));
            route = Access;
        }
        await chain.Scenario.ExecuteAsync(state == "Failed"
            ? """UPDATE backup_replicas SET "VerificationState" = 'Failed', "VerifiedAt" = NULL WHERE "Id" = @r"""
            : """UPDATE backup_replicas SET "Status" = 'DeletePending', "DeleteAfter" = now() + interval '1 day', "DeleteRequestedAt" = now(), "DeleteReason" = 'Manual' WHERE "Id" = @r""",
            ("r", chain.Log.ReplicaId));

        using var response = await CallAsync(chain, route, chain.Log.Backup.ArtifactId);

        Assert.Equal(readable ? HttpStatusCode.OK : HttpStatusCode.Conflict, response.StatusCode);
        if (!readable) Assert.Equal("source_inaccessible", Error(response));
    }

    [Theory]
    [InlineData("Succeeded")]
    [InlineData("Failed")]
    public async Task TheResultOfTheLongestChainIsAccepted(string status)
    {
        await using var chain = await ArrangeAsync(moreLogParts: 510);
        var succeeded = status == "Succeeded";
        var parts = chain.Task.Snapshot.GetProperty("parts").EnumerateArray().Select(part => new
        {
            ordinal = part.GetProperty("ordinal").GetInt32(),
            artifactId = part.GetProperty("artifactId").GetGuid(),
            replicaId = part.GetProperty("replicaId").GetGuid(),
            backupType = part.GetProperty("backupType").GetString(),
            outcome = succeeded ? "Applied" : "NotApplied",
            failureCode = succeeded ? null : new string('x', 64)
        }).ToArray();
        Assert.Equal(512, parts.Length);
        var result = new
        {
            preCheck = Enumerable.Range(0, 32).Select(index => new { checkId = "check." + index, status = "Warning", reasonCode = "reason", message = new string('m', 300) }),
            fileMappings = Enumerable.Range(0, 64).Select(index => new { logicalName = "file" + index, fileType = "D", targetPhysicalName = new string('p', 1024), sizeBytes = 1024 }),
            parts
        };

        using var completed = await chain.Scenario.CompleteRawAsync(chain.Task,
            Completion(chain.Task, status, succeeded ? "Online" : "NotModified", succeeded ? null : "ReplicaUnavailable", result));

        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        var view = await chain.Scenario.RestoreAsync(chain.Task.OperationId);
        Assert.Equal(status, StatusOf(view));
        Assert.Equal(512, view.GetProperty("result").GetProperty("parts").GetArrayLength());
    }

    [Fact]
    public async Task ALaterPartOnS3IsSignedForItsOwnObject()
    {
        await using var chain = await ArrangeAsync();
        var connection = await ConnectAsync(chain, StorageProviderTypes.S3,
            new() { ["endpoint"] = "https://s3.example.test/", ["bucket"] = "backups", ["region"] = "us-east-1" },
            new() { ["accessKey"] = "test-access", ["secretKey"] = "test-secret" });
        var key = ManagedKey(chain);
        await MoveLogCopyAsync(chain, StorageProviderTypes.S3, connection, key);

        using var response = await CallAsync(chain, Access, chain.Log.Backup.ArtifactId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var access = AgentWorld.ReadJson(response);
        Assert.EndsWith(key, new Uri(access.GetProperty("getUrl").GetString()!).AbsolutePath);
        Assert.EndsWith(key, new Uri(access.GetProperty("headUrl").GetString()!).AbsolutePath);
    }

    [Fact]
    public async Task ALaterPartOnSmbGetsTheRunPathOfItsOwnBackup()
    {
        await using var chain = await ArrangeAsync();
        var connection = await ConnectAsync(chain, StorageProviderTypes.Smb,
            new() { ["host"] = "nas.example.test", ["share"] = "backups" },
            new() { ["username"] = "backup", ["password"] = "test-secret" });
        await MoveLogCopyAsync(chain, StorageProviderTypes.Smb, connection, ManagedKey(chain));

        using var response = await CallAsync(chain, Access, chain.Log.Backup.ArtifactId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var path = AgentWorld.ReadJson(response).GetProperty("path").GetString()!;
        Assert.EndsWith(chain.Log.Backup.AttemptId.ToString("N"), path);
        Assert.Contains(chain.Log.Backup.RunId.ToString("N"), path);
    }

    [Fact]
    public async Task ALaterPartOnSftpGetsTheCredentialsOfItsOwnConnection()
    {
        await using var chain = await ArrangeAsync();
        var connection = await ConnectAsync(chain, StorageProviderTypes.Sftp,
            new()
            {
                ["host"] = "sftp.example.test", ["port"] = "2222", ["username"] = "backup", ["authenticationType"] = "password",
                ["remoteBaseDirectory"] = "/upload", ["hostKeyFingerprint"] = "SHA256:" + new string('a', 43)
            },
            new() { ["password"] = "test-secret" });
        await MoveLogCopyAsync(chain, StorageProviderTypes.Sftp, connection, ManagedKey(chain));

        using var response = await CallAsync(chain, Access, chain.Log.Backup.ArtifactId);
        using var full = await CallAsync(chain, Access, chain.Full.Backup.ArtifactId);

        Assert.Equal("sftp.example.test", AgentWorld.ReadJson(response).GetProperty("host").GetString());
        Assert.Equal("source_inaccessible", Error(full));
    }

    [Fact]
    public async Task ALaterPartOnGoogleDriveFindsOnlyItsOwnCatalogRecord()
    {
        await using var chain = await ArrangeAsync();
        var connection = await ConnectAsync(chain, StorageProviderTypes.GoogleDrive, new() { ["folderId"] = "folder" }, new() { ["refreshToken"] = "test-secret" });
        var key = ManagedKey(chain);
        await MoveLogCopyAsync(chain, StorageProviderTypes.GoogleDrive, connection, key);

        using var own = await CallAsync(chain, "storage/catalog", chain.Log.Backup.ArtifactId, catalogKey: key);
        using var other = await CallAsync(chain, "storage/catalog", chain.Log.Backup.ArtifactId, catalogKey: chain.Full.Backup.Key);

        Assert.Equal(HttpStatusCode.NotFound, own.StatusCode);
        Assert.Equal("invalid_key", Error(other));
    }

    [Fact]
    public async Task ALaterPartWithoutAUsableCopyAtClaimTimeIsNamed()
    {
        await using var chain = await ArrangeAsync(replicaId => fixture.ExecuteAsync(
            $"UPDATE backup_replicas SET \"VerificationState\" = 'Failed', \"VerifiedAt\" = NULL WHERE \"Id\" = '{replicaId}'"));

        var view = await chain.Scenario.RestoreAsync(chain.Task.OperationId);

        Assert.Equal("Failed", StatusOf(view));
        var check = Assert.Single(view.GetProperty("result").GetProperty("preCheck").EnumerateArray());
        Assert.StartsWith("Part 2 (TransactionLog): ", check.GetProperty("message").GetString());
    }

    [Fact]
    public async Task TheAuditOfARestoreCarriesTheChainAndItsTimes()
    {
        await using var chain = await ArrangeAsync();
        using var completed = await chain.Scenario.CompleteRawAsync(chain.Task, Completion(chain.Task, "Failed", "NotModified", "ReplicaUnavailable"));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);

        await using var db = fixture.CreatePlatformContext();
        var tenant = new TenantId(chain.Scenario.TenantId);
        var entry = await db.AuditEvents.AsNoTracking().SingleAsync(item => item.TenantId == tenant && item.Action == "restore.completed");
        using var details = JsonDocument.Parse(entry.DetailsJson);
        foreach (var name in new[] { "chainId", "requestedTargetTime", "effectiveTargetTime" })
            Assert.True(details.RootElement.TryGetProperty(name, out _), name);
    }

    [Fact]
    public async Task AMissingLaterCopyIsTheOnlyOneMarked()
    {
        await using var chain = await ArrangeAsync();
        var result = new
        {
            preCheck = new[] { new { checkId = "source.replica", status = "Failed", reasonCode = "replica-missing", message = "Part 2 (TransactionLog): The replica no longer exists in storage." } },
            parts = new[]
            {
                new { ordinal = 1, artifactId = chain.Full.Backup.ArtifactId, replicaId = chain.Full.ReplicaId, backupType = "Full", outcome = "NotApplied", failureCode = (string?)null },
                new { ordinal = 2, artifactId = chain.Log.Backup.ArtifactId, replicaId = chain.Log.ReplicaId, backupType = "TransactionLog", outcome = "Failed", failureCode = (string?)"replica-missing" }
            }
        };

        using var completed = await chain.Scenario.CompleteRawAsync(chain.Task,
            Completion(chain.Task, "Failed", "NotModified", "ReplicaUnavailable", result));

        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        await using var db = fixture.CreatePlatformContext();
        var states = await db.BackupReplicas.ToDictionaryAsync(replica => replica.Id, replica => replica.VerificationState);
        Assert.Equal("Verified", states[chain.Full.ReplicaId]);
        Assert.Equal("Failed", states[chain.Log.ReplicaId]);
    }
}

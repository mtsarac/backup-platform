using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.BackupProviders.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Domain.Downloads;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class SecurityReviewRegressionTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task B1_ClientCannotForgeFilenameOrAuditDetails()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        var artifactId = scenario.Backup.Accepted.ArtifactId;
        using var response = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new
            {
                decrypt = true,
                filename = "forged-name.exe",
                selectionDetails = new Dictionary<string, object>
                {
                    ["result"] = "forged-result",
                    ["artifactId"] = "forged-artifact",
                    ["decrypted"] = false
                }
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = AgentWorld.ReadJson(response);
        Assert.NotEqual("forged-name.exe", body.GetProperty("filename").GetString());
        await using var context = fixture.CreatePlatformContext();
        var audit = await context.AuditEvents.AsNoTracking()
            .Where(item => item.TargetType == "download" && item.TargetId == body.GetProperty("sessionId").GetGuid().ToString("D")
                && item.Action == "download.requested")
            .SingleAsync();
        using var details = JsonDocument.Parse(audit.DetailsJson);
        Assert.Equal(artifactId.ToString(), details.RootElement.GetProperty("artifactId").GetString());
        Assert.True(details.RootElement.GetProperty("decrypted").GetBoolean());
        Assert.Equal("requested", details.RootElement.GetProperty("result").GetString());
    }

    [Fact]
    public async Task B2_LeaseRenewalDoesNotWriteAnAuditRowPerRenewal()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var prepare = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { });
        Assert.Equal(HttpStatusCode.OK, prepare.StatusCode);
        var sessionId = AgentWorld.ReadJson(prepare).GetProperty("sessionId").GetGuid();
        var store = scenario.Store();
        var now = DateTimeOffset.UtcNow;
        var owner = Guid.NewGuid().ToString("D");
        Assert.NotNull(await store.TransitionAsync(sessionId,
            new DownloadTransition(DownloadState.Ready, DownloadState.Streaming, null, owner, now, DownloadService.LeaseDuration), default));
        for (var i = 1; i <= 4; i++)
        {
            Assert.NotNull(await store.TransitionAsync(sessionId,
                new DownloadTransition(DownloadState.Streaming, DownloadState.Streaming, owner, owner, now.AddSeconds(i), DownloadService.LeaseDuration), default));
        }
        await using var context = fixture.CreatePlatformContext();
        var rows = await context.AuditEvents.AsNoTracking().CountAsync(item =>
            item.TargetType == "download" && item.TargetId == sessionId.ToString("D") && item.Action == "download.streaming");
        Assert.Equal(1, rows);
    }

    [Fact]
    public async Task B3_ArchiveOverFourGiBListsWithoutBeingReportedDamaged()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 1024 * 1024);
        const long hugeSize = 4L * 1024 * 1024 * 1024 + 128;
        var zip = await BuildHugeEntryArchiveAsync("huge.bin", hugeSize);
        await scenario.ReinstallAsync(zip);
        using var listed = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list", new { path = "" });
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var items = AgentWorld.ReadJson(listed).GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(items, item => item.GetProperty("name").GetString() == "huge.bin"
            && item.GetProperty("sizeBytes").GetInt64() == hugeSize);
    }

    [Fact]
    public async Task H1_PlatformAuditAndIntegrityNeverExposeSelectedPathsForSingleOrMultiSelection()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var singlePrepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor-ozel.txt" } });
        Assert.Equal(HttpStatusCode.OK, singlePrepared.StatusCode);
        var singleSessionId = AgentWorld.ReadJson(singlePrepared).GetProperty("sessionId").GetGuid();

        using var multiPrepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe", "root.txt" } });
        Assert.Equal(HttpStatusCode.OK, multiPrepared.StatusCode);
        var multiSessionId = AgentWorld.ReadJson(multiPrepared).GetProperty("sessionId").GetGuid();

        using var audit = await scenario.PlatformAdmin.GetAsync("/api/platform/audit?action=download.requested&pageSize=50");
        Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        var json = await audit.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Muhasebe", json);
        Assert.DoesNotContain("rapor-ozel.txt", json);
        Assert.DoesNotContain("root.txt", json);
        Assert.DoesNotContain("selectedPathsSalt", json);
        Assert.DoesNotContain("selectedPathsJson", json);
        using var document = JsonDocument.Parse(json);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(items, item => item.GetProperty("details").TryGetProperty("selectedFileCount", out var count) && count.GetInt32() == 1);

        using var search = await scenario.PlatformAdmin.GetAsync("/api/platform/audit?search=rapor-ozel&pageSize=50");
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        var searchJson = await search.Content.ReadAsStringAsync();
        Assert.DoesNotContain("rapor-ozel", searchJson);
        Assert.Empty(JsonDocument.Parse(searchJson).RootElement.GetProperty("items").EnumerateArray());

        using var integrity = await scenario.PlatformAdmin.GetAsync("/api/platform/audit/integrity?limit=1000");
        Assert.Equal(HttpStatusCode.OK, integrity.StatusCode);
        var integrityJson = await integrity.Content.ReadAsStringAsync();
        using var integrityDoc = JsonDocument.Parse(integrityJson);
        var payloads = integrityDoc.RootElement.GetProperty("events").EnumerateArray()
            .Select(ev => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(ev.GetProperty("canonicalPayloadBase64").GetString()!)))
            .ToArray();
        foreach (var payload in payloads)
        {
            Assert.DoesNotContain("rapor-ozel.txt", payload);
            Assert.DoesNotContain("root.txt", payload);
            Assert.DoesNotContain("Muhasebe", payload);
            Assert.DoesNotContain("selectedPathsSalt", payload);
        }

        var singleSession = (await scenario.Store().GetAsync(scenario.TenantId, singleSessionId, default))!;
        Assert.NotNull(singleSession.SelectedPathsJson);
        Assert.NotNull(singleSession.SelectedPathsSalt);
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{singleSession.SelectedPathsSalt}:{singleSession.SelectedPathsJson}")));
        Assert.Contains(payloads, payload => payload.Contains(expectedHash, StringComparison.Ordinal) && payload.Contains(singleSessionId.ToString("D"), StringComparison.Ordinal));

        var multiSession = (await scenario.Store().GetAsync(scenario.TenantId, multiSessionId, default))!;
        Assert.NotNull(multiSession.SelectedPathsJson);
        Assert.NotNull(multiSession.SelectedPathsSalt);
    }

    [Fact]
    public async Task M3_SelectionNeverFallsBackToNonCentralReplica()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var session = AgentWorld.ReadJson(prepared);
        var connection = new BackupPlatform.Domain.Storage.StorageConnection(Guid.NewGuid(), scenario.TenantId, "Customer S3", "s3",
            BackupPlatform.Domain.Storage.StorageOwnership.TenantManaged, BackupPlatform.Domain.Storage.StorageQuotaScopes.Tenant,
            new Dictionary<string, string>(), isDefault: true, DateTimeOffset.UtcNow);
        await using (var setup = scenario.World.Database.CreatePlatformContext())
        {
            setup.StorageConnections.Add(connection);
            await setup.SaveChangesAsync();
        }
        await using (var context = scenario.World.Database.CreatePlatformContext())
        {
            var original = await context.BackupReplicas.AsNoTracking()
                .SingleAsync(item => item.TenantId == scenario.TenantId && item.ArtifactId == scenario.Backup.Accepted.ArtifactId);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE backup_replicas SET "StorageProvider" = 's3', "StorageTarget" = 'customer-owned', "StorageConnectionId" = {connection.Id}
                WHERE "Id" = {original.Id}
                """);
        }
        using var content = await scenario.Admin.GetAsync(session.GetProperty("downloadUrl").GetString()!);
        Assert.Equal(HttpStatusCode.Conflict, content.StatusCode);
    }

    [Fact]
    public async Task M7_CachedListingRejectsDeletedReplica()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var warm = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list", new { path = "" });
        Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        await scenario.SetReplicaUnavailableAsync(deletePending: true);
        using var after = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list", new { path = "" });
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
        Assert.Equal("replica_unavailable", AgentWorld.ReadJson(after).GetProperty("error").GetString());
    }

    [Fact]
    public async Task H3_FlippedCiphertextByteReturnsIntegrityMismatchOverHttp()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var whole = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { decrypt = true });
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        var session = AgentWorld.ReadJson(whole);
        var stored = await File.ReadAllBytesAsync(scenario.Backup.FilePath);
        stored[^1] ^= 1;
        await File.WriteAllBytesAsync(scenario.Backup.FilePath, stored);
        using var content = await scenario.Admin.GetAsync(session.GetProperty("downloadUrl").GetString()!);
        Assert.Equal(HttpStatusCode.Conflict, content.StatusCode);
        Assert.Equal("integrity_mismatch", AgentWorld.ReadJson(content).GetProperty("error").GetString());
        using var list = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list", new { path = "" });
        Assert.Equal(HttpStatusCode.Conflict, list.StatusCode);
        Assert.Equal("integrity_mismatch", AgentWorld.ReadJson(list).GetProperty("error").GetString());
        var storedSession = (await scenario.Store().GetAsync(scenario.TenantId, session.GetProperty("sessionId").GetGuid(), default))!;
        Assert.Equal(DownloadState.Failed, storedSession.State);
        Assert.Equal("integrity_mismatch", storedSession.FailureCode);
    }

    [Fact]
    public async Task M4_CompletedAuditContainsActualSelectionSentBytes()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var session = AgentWorld.ReadJson(prepared);
        var sessionId = session.GetProperty("sessionId").GetGuid();
        using var content = await scenario.Admin.GetAsync(session.GetProperty("downloadUrl").GetString()!);
        Assert.Equal(scenario.RaporBytes, await content.Content.ReadAsByteArrayAsync());
        await using var context = fixture.CreatePlatformContext();
        var audit = await context.AuditEvents.AsNoTracking()
            .SingleAsync(item => item.TargetType == "download" && item.TargetId == sessionId.ToString("D") && item.Action == "download.completed");
        using var details = JsonDocument.Parse(audit.DetailsJson);
        Assert.Equal(scenario.RaporBytes.LongLength, details.RootElement.GetProperty("sentBytes").GetInt64());
        Assert.Equal(scenario.RaporBytes.LongLength, details.RootElement.GetProperty("bytesTransferred").GetInt64());

        using var statusResponse = await scenario.Admin.GetAsync(scenario.ArtifactPath + $"/downloads/{sessionId:D}");
        Assert.Equal(HttpStatusCode.OK, statusResponse.StatusCode);
        Assert.Equal(scenario.RaporBytes.LongLength, AgentWorld.ReadJson(statusResponse).GetProperty("transferredBytes").GetInt64());
    }

    [Fact]
    public async Task H4_ThirdParallelSelectionDownloadReturns429WithoutDestroyingSession()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var session = AgentWorld.ReadJson(prepared);
        var sessionId = session.GetProperty("sessionId").GetGuid();
        var url = session.GetProperty("downloadUrl").GetString()!;
        var storedBefore = (await scenario.Store().GetAsync(scenario.TenantId, sessionId, default))!;
        var registry = scenario.World.Factory.Services.GetRequiredService<BackupPlatform.Api.Downloads.BackupSelectionRegistry>();
        Assert.True(registry.TryEnterStream(storedBefore.UserId, scenario.TenantId));
        Assert.True(registry.TryEnterStream(storedBefore.UserId, scenario.TenantId));
        try
        {
            using var third = await scenario.Admin.GetAsync(url);
            Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
            Assert.Equal("too_many_downloads", AgentWorld.ReadJson(third).GetProperty("error").GetString());

            var stored = (await scenario.Store().GetAsync(scenario.TenantId, sessionId, default))!;
            Assert.Equal(DownloadState.Ready, stored.State);
        }
        finally
        {
            registry.ReleaseStream(storedBefore.UserId, scenario.TenantId);
            registry.ReleaseStream(storedBefore.UserId, scenario.TenantId);
        }
    }

    [Fact]
    public async Task Finding6_BrowseAllowsOverSixtyRequestsWithNormalizedTenantKeyAndEnforcesLimitAt240()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        var upper = scenario.TenantId.Value.ToString("N").ToUpperInvariant();
        var upperArtifactPath = scenario.ArtifactPath.Replace(scenario.TenantId.Value.ToString("D"), upper, StringComparison.OrdinalIgnoreCase);
        for (var i = 0; i < 240; i++)
        {
            var path = i % 2 == 0 ? scenario.ArtifactPath : upperArtifactPath;
            using var response = await scenario.Admin.SendAsync(HttpMethod.Post, path + "/files/list", new { path = "" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using var limited = await scenario.Admin.SendAsync(HttpMethod.Post, upperArtifactPath + "/files/list", new { path = "" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task N3_DownloadPrepareRejectsBodiesOverOneMegabyteAndAcceptsFiveThousandPaths()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128, kestrel: true);
        var paths5000 = Enumerable.Range(0, 5000).Select(i => $"folder/sub/file-{i:D4}-padding-012345678901234567890123456789.txt").ToArray();
        using var okBody = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { paths = paths5000 });
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, okBody.StatusCode);

        var oversizedPaths = Enumerable.Range(0, 30_000).Select(i => $"folder/sub/file-{i:D5}-padding-012345678901234567890123456789.txt").ToArray();
        using var tooLarge = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { paths = oversizedPaths });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
    }

    [Fact]
    public async Task Item7_DetachedIndexServiceLoadsWithoutHttpContextAndTimesOutHungLoads()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        var scopeFactory = scenario.World.Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var store = scenario.Store();
        var storage = scenario.World.Factory.Services.GetRequiredService<BackupPlatform.Application.Backups.IBackupStorageResolver>();
        var keys = scenario.World.Factory.Services.GetRequiredService<BackupPlatform.Application.Backups.ITenantWrapKeyPlatformStore>();
        var artifactId = Guid.Parse(scenario.ArtifactPath.Split('/').Last());
        var (artifact, replica, _, encrypted) = await BackupPlatform.Api.Downloads.BackupArchiveAccess.ResolveAsync(
            scenario.TenantId, artifactId, store, storage, keys, default);

        var indexService = new BackupPlatform.Api.Downloads.BackupArchiveIndexService(
            new BackupPlatform.Api.Downloads.BackupArchiveIndexCache(),
            new BackupPlatform.Api.Downloads.BackupArchiveLoadGate(),
            scopeFactory);
        var index = await indexService.GetOrLoadAsync(scenario.TenantId, artifact, replica, encrypted, default);
        Assert.True(index.EntryCount > 0);

        var timedOutService = new BackupPlatform.Api.Downloads.BackupArchiveIndexService(
            new BackupPlatform.Api.Downloads.BackupArchiveIndexCache(),
            new BackupPlatform.Api.Downloads.BackupArchiveLoadGate(),
            scopeFactory,
            loadTimeout: TimeSpan.FromMilliseconds(1));
        var ex = await Assert.ThrowsAsync<BackupPlatform.Api.Downloads.BackupArchiveException>(() =>
            timedOutService.GetOrLoadAsync(scenario.TenantId, artifact, replica, encrypted, default));
        Assert.Equal("try_again_later", ex.Code);
    }

    [Fact]
    public async Task Item7_StreamingCacheMissEntersLoadGate()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var url = AgentWorld.ReadJson(prepared).GetProperty("downloadUrl").GetString()!;

        var loadGate = scenario.World.Factory.Services.GetRequiredService<BackupPlatform.Api.Downloads.BackupArchiveLoadGate>();
        var cacheField = typeof(BackupPlatform.Api.Downloads.BackupArchiveIndexService)
            .GetField("<cache>P", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var indexService = scenario.World.Factory.Services.GetRequiredService<BackupPlatform.Api.Downloads.BackupArchiveIndexService>();
        var cache = (BackupPlatform.Api.Downloads.BackupArchiveIndexCache)cacheField!.GetValue(indexService)!;
        var entriesField = typeof(BackupPlatform.Api.Downloads.BackupArchiveIndexCache)
            .GetField("_entries", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        ((System.Collections.IDictionary)entriesField!.GetValue(cache)!).Clear();

        using var held = await loadGate.EnterAsync("other-tenant", default);
        using var content = await scenario.Admin.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, content.StatusCode);
        Assert.Equal("try_again_later", AgentWorld.ReadJson(content).GetProperty("error").GetString());
    }

    [Fact]
    public async Task B1_UserAdminCannotInjectShareIdOnRefusalAndPlatformAdminRefusalLogsPlatformAdmin()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        var bogusShareId = Guid.NewGuid();
        using var refused = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { replicaId = Guid.NewGuid(), shareId = bogusShareId });
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);

        using var platformRefused = await scenario.PlatformAdmin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "root.txt" } });
        Assert.Equal(HttpStatusCode.Forbidden, platformRefused.StatusCode);

        await using var context = fixture.CreatePlatformContext();
        var adminAudit = await context.AuditEvents.AsNoTracking()
            .Where(item => item.Action == "download.refused" && item.TenantId == scenario.TenantId)
            .OrderByDescending(item => item.At)
            .FirstAsync();
        Assert.DoesNotContain(bogusShareId.ToString("D"), adminAudit.DetailsJson);

        var platformAudit = await context.AuditEvents.AsNoTracking()
            .Where(item => item.Action == "download.refused" && item.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.PlatformAdmin)
            .OrderByDescending(item => item.At)
            .FirstOrDefaultAsync();
        Assert.NotNull(platformAudit);
    }

    [Fact]
    public async Task M7_DeletedReplicaFileDuringListingReturnsReplicaUnavailableNot503()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        File.Delete(scenario.Backup.FilePath);
        using var listed = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list", new { path = "" });
        Assert.Equal(HttpStatusCode.Conflict, listed.StatusCode);
        Assert.Equal("replica_unavailable", AgentWorld.ReadJson(listed).GetProperty("error").GetString());
    }

    [Fact]
    public async Task N2_RealProviderArchiveWithFormatCharactersAndBidiOverrideListsSearchesAndDownloads()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        var root = Path.Combine(Path.GetTempPath(), "n2-real-provider-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        try
        {
            var emojiName = "family-\U0001F469\u200D\U0001F469\u200D\U0001F467.txt";
            var softHyphenName = "re\u00ADport.txt";
            var persianName = "\u06AF\u0632\u0627\u0631\u0634\u200C\u0646\u0627\u0645\u0647.txt";
            var bidiName = "cod\u202Etxt.exe";
            var payload = Encoding.UTF8.GetBytes("n2 real provider content");

            foreach (var name in new[] { emojiName, softHyphenName, persianName, bidiName })
            {
                await File.WriteAllBytesAsync(Path.Combine(source, name), payload);
            }

            var provider = new FileSystemBackupProvider([], null);
            var (_, staged) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, [], []), staging, null, default);
            await scenario.ReinstallAsync(await File.ReadAllBytesAsync(staged));

            using var listed = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list", new { path = "" });
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            var entries = AgentWorld.ReadJson(listed).GetProperty("items").EnumerateArray().ToList();
            Assert.Equal(4, entries.Count);
            Assert.Contains(entries, item => item.GetProperty("path").GetString() == emojiName);
            Assert.Contains(entries, item => item.GetProperty("path").GetString() == softHyphenName);
            Assert.Contains(entries, item => item.GetProperty("path").GetString() == persianName);
            var bidiEntry = Assert.Single(entries, item => item.GetProperty("path").GetString() == bidiName);
            Assert.DoesNotContain('\u202E', bidiEntry.GetProperty("name").GetString()!);

            using var searched = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/search", new { query = "\u06AF\u0632\u0627\u0631\u0634\u200C" });
            Assert.Equal(HttpStatusCode.OK, searched.StatusCode);
            Assert.Contains(AgentWorld.ReadJson(searched).GetProperty("items").EnumerateArray(),
                item => item.GetProperty("path").GetString() == persianName);

            foreach (var name in new[] { emojiName, softHyphenName, persianName, bidiName })
            {
                using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
                    new { decrypt = true, path = name });
                Assert.Equal(HttpStatusCode.Created, prepared.StatusCode);
                var preparedJson = AgentWorld.ReadJson(prepared);
                var downloadId = preparedJson.GetProperty("downloadId").GetString();
                var downloadName = preparedJson.GetProperty("filename").GetString();
                Assert.DoesNotContain('\u202E', downloadName!);

                using var fileResp = await scenario.Admin.Client.GetAsync(scenario.ArtifactPath + $"/downloads/{downloadId}/file");
                Assert.Equal(HttpStatusCode.OK, fileResp.StatusCode);
                Assert.Equal(payload, await fileResp.Content.ReadAsByteArrayAsync());
                var headerFilename = fileResp.Content.Headers.ContentDisposition?.FileNameStar
                    ?? fileResp.Content.Headers.ContentDisposition?.FileName;
                Assert.DoesNotContain('\u202E', headerFilename ?? string.Empty);
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<byte[]> BuildHugeEntryArchiveAsync(string name, long size)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("content/" + name, CompressionLevel.Optimal);
            await using (var content = entry.Open())
            {
                var buffer = new byte[1024 * 1024];
                for (var written = 0L; written < size; written += buffer.Length)
                {
                    var count = (int)Math.Min(buffer.Length, size - written);
                    await content.WriteAsync(buffer.AsMemory(0, count));
                }
            }
            await using var manifest = archive.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
            await JsonSerializer.SerializeAsync(manifest, new
            {
                Version = 1,
                Files = new[]
                {
                    new { RelativePath = name, SizeBytes = size, Sha256Checksum = new string('0', 64), LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = false, IsSymlink = false }
                }
            });
        }
        return output.ToArray();
    }
}

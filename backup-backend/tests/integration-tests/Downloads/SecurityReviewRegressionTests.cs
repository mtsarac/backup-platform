using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    public async Task H1_PlatformAuditNeverContainsSelectedPaths()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor-ozel.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        using var audit = await scenario.PlatformAdmin.GetAsync("/api/platform/audit?action=download.requested&pageSize=50");
        Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        var json = await audit.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Muhasebe/rapor-ozel.txt", json);
        Assert.DoesNotContain("selectedPaths", json);
        using var document = JsonDocument.Parse(json);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(items, item => item.GetProperty("details").TryGetProperty("selectedFileCount", out var count) && count.GetInt32() == 1);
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

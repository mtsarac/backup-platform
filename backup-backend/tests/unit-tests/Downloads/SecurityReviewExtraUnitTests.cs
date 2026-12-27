using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using BackupPlatform.Api.Downloads;

namespace BackupPlatform.UnitTests.Downloads;

public sealed class SecurityReviewExtraUnitTests
{
    [Fact]
    public async Task M8_SearchMatchesTurkishNameCaseInsensitivelyAndCarriesFolderPath()
    {
        var bytes = BuildArchive([("İstanbul/rapor.txt", [1, 2, 3])], includeIstanbulFolder: true);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        var result = reader.Index.List(new BackupFileListRequest("", "istanbul", 1, 100));
        Assert.Equal(1, result.TotalCount);
        Assert.Equal("İstanbul", result.Items[0].Path);
        Assert.True(result.Items[0].IsFolder);
        var dotless = reader.Index.List(new BackupFileListRequest("", "Istanbul", 1, 100));
        Assert.Equal(1, dotless.TotalCount);
        var fileResult = reader.Index.List(new BackupFileListRequest("", "rapor", 1, 100));
        Assert.Equal("İstanbul/rapor.txt", fileResult.Items[0].Path);
    }

    [Fact]
    public async Task M2_OverlongEntryIsSkippedWithCountInsteadOfHidingBackup()
    {
        var deep = string.Join("/", Enumerable.Range(0, 70).Select(i => "d" + i));
        var bytes = BuildArchive([("ok.txt", [1, 2, 3])], deep);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        var result = reader.Index.List(new BackupFileListRequest());
        Assert.Equal(["ok.txt"], result.Items.Select(item => item.Name));
        Assert.Equal(1, result.SkippedEntries);
    }

    [Fact]
    public void H4_RegistryLimitsConcurrentStreamsPerUserAndDoesNotEvictOtherTenants()
    {
        var registry = new BackupSelectionRegistry(capacityPerUser: 2, capacityPerTenant: 4, concurrentPerUser: 2);
        var selection = new BackupSelection(["a.txt"], [new BackupSelectedFile("a.txt", 1, new string('0', 64), DateTimeOffset.UtcNow)], 1, "a.txt", "a.txt");
        var tenantA = new BackupPlatform.Domain.Identity.TenantId(Guid.NewGuid());
        var tenantB = new BackupPlatform.Domain.Identity.TenantId(Guid.NewGuid());
        var user = Guid.NewGuid();
        var otherSession = Guid.NewGuid();
        registry.Register(otherSession, Guid.NewGuid(), tenantB, "key-b", selection);
        for (var i = 0; i < 6; i++) registry.Register(Guid.NewGuid(), user, tenantA, "key-a-" + i, selection);
        Assert.True(registry.TryGet(otherSession, out _, out var key));
        Assert.Equal("key-b", key);
        Assert.True(registry.TryEnterStream(user));
        Assert.True(registry.TryEnterStream(user));
        Assert.False(registry.TryEnterStream(user, tenantA));
        registry.ReleaseStream(user, tenantA);
        Assert.True(registry.TryEnterStream(user, tenantA));
        registry.ReleaseStream(user, tenantA);
        registry.ReleaseStream(user, tenantA);
    }

    [Fact]
    public void N4_SelectionRegistryEnforcesGlobalByteLimitUnderLock()
    {
        var registry = new BackupSelectionRegistry(capacityPerUser: 100, capacityPerTenant: 100, capacityGlobal: 100, maxBytes: 1500);
        var tenant = new BackupPlatform.Domain.Identity.TenantId(Guid.NewGuid());
        var user = Guid.NewGuid();
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        var s3 = Guid.NewGuid();
        var selection = new BackupSelection([new string('a', 300)], [], 0, "a.zip", "a.zip");
        registry.Register(s1, user, tenant, "k", selection);
        registry.Register(s2, user, tenant, "k", selection);
        Assert.True(registry.TotalBytes <= 1500);
        Assert.False(registry.TryGet(s1, out _, out _));
        Assert.True(registry.TryGet(s2, out _, out _));
        registry.Register(s3, user, tenant, "k", selection);
        Assert.True(registry.TotalBytes <= 1500);
    }

    private static byte[] BuildArchive(IEnumerable<(string Path, byte[] Content)> files, string? extraPath = null, bool includeIstanbulFolder = false)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var manifestBuffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(manifestBuffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("Version", 1);
                writer.WritePropertyName("Files");
                writer.WriteStartArray();
                if (includeIstanbulFolder)
                {
                writer.WriteStartObject();
                writer.WriteString("RelativePath", "İstanbul");
                writer.WriteNumber("SizeBytes", 0);
                writer.WriteString("Sha256Checksum", "");
                writer.WriteString("LastWriteTimeUtc", "2026-12-01T09:00:00Z");
                writer.WriteBoolean("IsDirectory", true);
                writer.WriteBoolean("IsSymlink", false);
                writer.WriteEndObject();
                }
                foreach (var (path, content) in files)
                {
                    var entry = archive.CreateEntry("content/" + path, CompressionLevel.Optimal);
                    using (var stream = entry.Open()) stream.Write(content);
                    WriteEntry(writer, path, content.Length, Convert.ToHexStringLower(SHA256.HashData(content)));
                }
                if (extraPath is not null)
                {
                    var entry = archive.CreateEntry("content/" + extraPath, CompressionLevel.Optimal);
                    using (var stream = entry.Open()) stream.Write([1]);
                    WriteEntry(writer, extraPath, 1, Convert.ToHexStringLower(SHA256.HashData(new byte[] { 1 })));
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            using var manifest = archive.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
            manifestBuffer.Position = 0;
            manifestBuffer.CopyTo(manifest);
        }
        return output.ToArray();
    }

    private static void WriteEntry(Utf8JsonWriter writer, string path, long size, string checksum)
    {
        writer.WriteStartObject();
        writer.WriteString("RelativePath", path);
        writer.WriteNumber("SizeBytes", size);
        writer.WriteString("Sha256Checksum", checksum);
        writer.WriteString("LastWriteTimeUtc", "2026-12-01T09:00:00Z");
        writer.WriteBoolean("IsDirectory", false);
        writer.WriteBoolean("IsSymlink", false);
        writer.WriteEndObject();
    }
}

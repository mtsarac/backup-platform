using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Api.Downloads;

namespace BackupPlatform.UnitTests.Downloads;

public sealed class SecurityReviewUnitTests
{
    [Fact]
    public async Task B4_CancelledWaiterDoesNotBreakSingleFlight()
    {
        var calls = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new BackupArchiveIndexCache();
        Task<BackupArchiveIndex> Loader(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            return WaitAndBuildAsync();
        }
        async Task<BackupArchiveIndex> WaitAndBuildAsync()
        {
            await release.Task;
            var bytes = BuildSmallArchive();
            return await BackupArchive.BuildIndexAsync(new MemoryStream(bytes), "a", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        }
        using var cts = new CancellationTokenSource();
        var first = cache.GetOrLoadAsync("k", Loader, cts.Token);
        await started.Task;
        var second = cache.GetOrLoadAsync("k", Loader, CancellationToken.None);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release.SetResult();
        Assert.NotNull(await second);
        Assert.NotNull(await cache.GetOrLoadAsync("k", Loader, CancellationToken.None));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task B5_SelectingFiveThousandEmptyFoldersInTwoHundredThousandFileBackupIsFast()
    {
        const int folders = 5000;
        const int files = 200_000;
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var manifestBuffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(manifestBuffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("Version", 1);
                writer.WritePropertyName("Files");
                writer.WriteStartArray();
                for (var folder = 0; folder < folders; folder++)
                {
                    var folderName = $"empty-{folder:D4}";
                    writer.WriteStartObject();
                    writer.WriteString("RelativePath", folderName);
                    writer.WriteNumber("SizeBytes", 0);
                    writer.WriteString("Sha256Checksum", "");
                    writer.WriteString("LastWriteTimeUtc", "2026-12-01T09:00:00Z");
                    writer.WriteBoolean("IsDirectory", true);
                    writer.WriteBoolean("IsSymlink", false);
                    writer.WriteEndObject();
                }
                var content = new byte[] { 42 };
                var checksum = Convert.ToHexStringLower(SHA256.HashData(content));
                for (var file = 0; file < files; file++)
                {
                    var name = $"files/f{file:D6}.txt";
                    var entry = zip.CreateEntry("content/" + name, CompressionLevel.Optimal);
                    await using (var stream = entry.Open()) await stream.WriteAsync(content);
                    writer.WriteStartObject();
                    writer.WriteString("RelativePath", name);
                    writer.WriteNumber("SizeBytes", 1);
                    writer.WriteString("Sha256Checksum", checksum);
                    writer.WriteString("LastWriteTimeUtc", "2026-12-01T09:00:00Z");
                    writer.WriteBoolean("IsDirectory", false);
                    writer.WriteBoolean("IsSymlink", false);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            await using var manifest = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
            manifestBuffer.Position = 0;
            await manifestBuffer.CopyToAsync(manifest);
        }
        archive.Position = 0;
        var index = await BackupArchive.BuildIndexAsync(archive, "b5", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        var paths = Enumerable.Range(0, folders).Select(i => $"empty-{i:D4}").ToArray();
        var stopwatch = Stopwatch.StartNew();
        var selection = index.Resolve(paths, "Muhasebe 2026-12-26 1048");
        stopwatch.Stop();
        Assert.Empty(selection.Files);
        Assert.Equal(folders, selection.Paths.Count);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Resolve took {stopwatch.ElapsedMilliseconds} ms");
    }

    private static byte[] BuildSmallArchive()
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var content = new byte[] { 1, 2, 3 };
            var entry = zip.CreateEntry("content/a.txt", CompressionLevel.Optimal);
            using (var stream = entry.Open()) stream.Write(content);
            using var manifest = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
            JsonSerializer.Serialize(manifest, new
            {
                Version = 1,
                Files = new[] { new { RelativePath = "a.txt", SizeBytes = 3, Sha256Checksum = Convert.ToHexStringLower(SHA256.HashData(content)), LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = false, IsSymlink = false } }
            });
        }
        return output.ToArray();
    }
}

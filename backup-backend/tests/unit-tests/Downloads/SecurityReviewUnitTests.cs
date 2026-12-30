using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Api.Downloads;
using BackupPlatform.UnitTests.Encryption;

namespace BackupPlatform.UnitTests.Downloads;

[Collection("ArchiveScale")]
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

    [Fact]
    public async Task B4_LoadGateReleasesTenantSemaphoreWhenCallerCancelsOnGlobalWait()
    {
        var gate = new BackupArchiveLoadGate();
        var lease1 = await gate.EnterAsync("tenant-1", CancellationToken.None);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.EnterAsync("tenant-2", cts.Token));
        lease1.Dispose();
        using var lease2 = await gate.EnterAsync("tenant-2", CancellationToken.None);
        Assert.NotNull(lease2);
    }

    [Fact]
    public async Task B4_FaultedLoaderAfterAllWaitersCancelDoesNotPoisonCache()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var cache = new BackupArchiveIndexCache();
        Task<BackupArchiveIndex> Loader(CancellationToken _)
        {
            var attempt = Interlocked.Increment(ref calls);
            if (attempt == 1)
            {
                return WaitAndFailAsync();
            }
            return BackupArchive.BuildIndexAsync(new MemoryStream(BuildSmallArchive()), "a", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        }
        async Task<BackupArchiveIndex> WaitAndFailAsync()
        {
            await gate.Task;
            throw new InvalidOperationException("transient");
        }
        using var cts = new CancellationTokenSource();
        var waiter = cache.GetOrLoadAsync("k", Loader, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        gate.SetResult();
        await Task.Delay(50);
        var index = await cache.GetOrLoadAsync("k", Loader, CancellationToken.None);
        Assert.NotNull(index);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task M1_NegativeCacheRemembersTooLargeAndDamagedBrieflyButNotTransientFailures()
    {
        var calls = 0;
        var cache = new BackupArchiveIndexCache(negativeTtl: TimeSpan.FromMilliseconds(150));
        Task<BackupArchiveIndex> DamagedLoader(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            throw new BackupArchiveException("archive_damaged");
        }
        var first = await Assert.ThrowsAsync<BackupArchiveException>(() => cache.GetOrLoadAsync("damaged", DamagedLoader, CancellationToken.None));
        Assert.Equal("archive_damaged", first.Code);
        var second = await Assert.ThrowsAsync<BackupArchiveException>(() => cache.GetOrLoadAsync("damaged", DamagedLoader, CancellationToken.None));
        Assert.Equal("archive_damaged", second.Code);
        Assert.Equal(1, calls);
        await Task.Delay(200);
        await Assert.ThrowsAsync<BackupArchiveException>(() => cache.GetOrLoadAsync("damaged", DamagedLoader, CancellationToken.None));
        Assert.Equal(2, calls);

        var transientCalls = 0;
        Task<BackupArchiveIndex> TransientLoader(CancellationToken _)
        {
            Interlocked.Increment(ref transientCalls);
            throw new BackupArchiveException("try_again_later");
        }
        await Assert.ThrowsAsync<BackupArchiveException>(() => cache.GetOrLoadAsync("transient", TransientLoader, CancellationToken.None));
        await Assert.ThrowsAsync<BackupArchiveException>(() => cache.GetOrLoadAsync("transient", TransientLoader, CancellationToken.None));
        Assert.Equal(2, transientCalls);
    }

    [Fact]
    public async Task B5_OverlappingFoldersDeduplicateAndEnforceTenThousandCombinedLimit()
    {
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
                writer.WriteStartObject();
                writer.WriteString("RelativePath", "root");
                writer.WriteNumber("SizeBytes", 0);
                writer.WriteString("Sha256Checksum", "");
                writer.WriteString("LastWriteTimeUtc", "2026-12-01T09:00:00Z");
                writer.WriteBoolean("IsDirectory", true);
                writer.WriteBoolean("IsSymlink", false);
                writer.WriteEndObject();
                for (var i = 0; i < 10_005; i++)
                {
                    writer.WriteStartObject();
                    writer.WriteString("RelativePath", $"root/d{i:D5}");
                    writer.WriteNumber("SizeBytes", 0);
                    writer.WriteString("Sha256Checksum", "");
                    writer.WriteString("LastWriteTimeUtc", "2026-12-01T09:00:00Z");
                    writer.WriteBoolean("IsDirectory", true);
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
        var tooMany = Assert.Throws<BackupArchiveException>(() => index.Resolve(["root"], "job"));
        Assert.Equal("selection_too_large", tooMany.Code);

        var deduped = index.Resolve(["root/d00000", "root/d00000"], "job");
        Assert.Equal("root/d00000", Assert.Single(deduped.Folders).Path);
    }

    [Fact]
    public async Task M2_PathTooLongDoesNotBypassTraversalOrIntegrityChecks()
    {
        var traversalArchive = BuildArchiveWithManifestEntries(
            new { RelativePath = "../escape/" + new string('a', 1020), SizeBytes = 0L, Sha256Checksum = "", LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = true, IsSymlink = false });
        var ex = await Assert.ThrowsAsync<BackupArchiveException>(() =>
            BackupArchive.BuildIndexAsync(new MemoryStream(traversalArchive), "m2", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes));
        Assert.Equal("archive_damaged", ex.Code);

        var longName = new string('b', 1025);
        var validLongArchive = BuildArchiveWithManifestEntries(
            new { RelativePath = longName, SizeBytes = 0L, Sha256Checksum = "", LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = true, IsSymlink = false },
            new { RelativePath = "link.txt", SizeBytes = 0L, Sha256Checksum = "", LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = false, IsSymlink = true });
        var index = await BackupArchive.BuildIndexAsync(new MemoryStream(validLongArchive), "m2", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        Assert.Equal(2, index.SkippedEntries);
        Assert.Equal(0, index.EntryCount);
    }

    [Fact]
    public async Task ZipDirectory_CraftedNegativeAndOverflowValuesReturnArchiveDamaged()
    {
        var valid = BuildSmallArchive();
        var eocdOffset = valid.Length - 22;
        var craftedNegativeOffset = (byte[])valid.Clone();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(craftedNegativeOffset.AsSpan(eocdOffset + 16), -1);
        var ex1 = await Assert.ThrowsAsync<BackupArchiveException>(() =>
            BackupArchive.BuildIndexAsync(new MemoryStream(craftedNegativeOffset), "zip", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes));
        Assert.Equal("archive_damaged", ex1.Code);

        var craftedBadEocd = new byte[64];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(craftedBadEocd.AsSpan(craftedBadEocd.Length - 22), 0x06054B50);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(craftedBadEocd.AsSpan(craftedBadEocd.Length - 12), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(craftedBadEocd.AsSpan(craftedBadEocd.Length - 6), -1);
        var ex2 = await Assert.ThrowsAsync<BackupArchiveException>(() =>
            BackupArchive.BuildIndexAsync(new MemoryStream(craftedBadEocd), "zip", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes));
        Assert.Equal("archive_damaged", ex2.Code);
    }

    [Fact]
    public async Task ZipDirectory_DamagedDeflateDataReturnsIntegrityMismatch()
    {
        var archive = new MemoryStream();
        var payload = Enumerable.Range(0, 4096).Select(i => (byte)(i % 13)).ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(payload));
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using (var entry = zip.CreateEntry("content/data.bin", CompressionLevel.Optimal).Open())
                await entry.WriteAsync(payload);
            await using var manifest = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
            await JsonSerializer.SerializeAsync(manifest, new
            {
                Version = 1,
                Files = new[] { new { RelativePath = "data.bin", SizeBytes = payload.LongLength, Sha256Checksum = sha, LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = false, IsSymlink = false } }
            });
        }
        var bytes = archive.ToArray();
        var localNameLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26));
        var localExtraLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        var dataStart = 30 + localNameLen + localExtraLen;
        bytes[dataStart + 2] ^= 0xFF;

        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        await using var stream = await reader.OpenFileAsync("data.bin");
        var ex = await Assert.ThrowsAsync<BackupArchiveException>(async () =>
        {
            var buf = new byte[4096];
            while (await stream.ReadAsync(buf) > 0) { }
        });
        Assert.Equal("integrity_mismatch", ex.Code);
    }


    [Fact]
    public async Task Low1_SafeDisplayNameStripsBidiFormatCharacters()
    {
        var index = await BackupArchive.BuildIndexAsync(new MemoryStream(BuildSmallArchive()), "a", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        var selection = index.Resolve(["a.txt"], "job\u202Egpj.exe");
        var folderSelection = index.Resolve(["a.txt", "a.txt"], "job\u202Egpj.exe");
        Assert.DoesNotContain('\u202E', selection.DisplayName);
        Assert.DoesNotContain('\u202E', folderSelection.DisplayName);
    }

    [Fact]
    public async Task N2_FormatCharactersListSearchAndDownloadWhileBidiOverridesAreSanitized()
    {
        var names = new[] { "aile-\U0001F468\u200D\U0001F469\u200D\U0001F467.txt", "soft\u00ADhyphen.txt", "می\u200Cخواهم.txt", "doc\u202Egpj.exe" };
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestFiles = new List<object>();
            foreach (var name in names)
            {
                var bytes = Encoding.UTF8.GetBytes("content:" + name);
                await using (var entry = zip.CreateEntry("content/" + name, CompressionLevel.Optimal).Open())
                    await entry.WriteAsync(bytes);
                manifestFiles.Add(new
                {
                    RelativePath = name,
                    SizeBytes = bytes.LongLength,
                    Sha256Checksum = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    LastWriteTimeUtc = "2026-12-01T09:00:00Z",
                    IsDirectory = false,
                    IsSymlink = false
                });
            }
            await using var manifest = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
            await JsonSerializer.SerializeAsync(manifest, new { Version = 1, Files = manifestFiles });
        }

        var index = await BackupArchive.BuildIndexAsync(new MemoryStream(output.ToArray()), "n2", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        Assert.Equal(0, index.SkippedEntries);
        Assert.Equal(4, index.EntryCount);

        var listed = index.List(new BackupFileListRequest("", Page: 1, PageSize: 20));
        Assert.Equal(4, listed.TotalCount);
        var bidiItem = listed.Items.Single(item => item.Path == "doc\u202Egpj.exe");
        Assert.DoesNotContain('\u202E', bidiItem.Name);
        Assert.Equal("docgpj.exe", bidiItem.Name);

        foreach (var item in listed.Items)
        {
            var sel = index.Resolve([item.Path], "job");
            Assert.Single(sel.Files);
            Assert.DoesNotContain('\u202E', sel.DisplayName);
        }
    }

    [Fact]
    public async Task CacheHitExtendsLastUsedLifetime()
    {
        var calls = 0;
        var ttl = TimeSpan.FromHours(1);
        var cache = new BackupArchiveIndexCache(ttl: ttl);
        Task<BackupArchiveIndex> Loader(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            return BackupArchive.BuildIndexAsync(new MemoryStream(BuildSmallArchive()), "a", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        }
        await cache.GetOrLoadAsync("k", Loader, CancellationToken.None);
        var entry = ((System.Collections.IEnumerable)typeof(BackupArchiveIndexCache).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cache)!)
            .Cast<object>().Single();
        var stored = entry.GetType().GetProperty("Value")!.GetValue(entry)!;
        var lastUsed = stored.GetType().GetProperty("LastUsed")!;
        var now = DateTimeOffset.UtcNow;
        lastUsed.SetValue(stored, now - ttl + TimeSpan.FromMinutes(10));
        await cache.GetOrLoadAsync("k", Loader, CancellationToken.None);
        Assert.Equal(1, calls);
        var evict = typeof(BackupArchiveIndexCache).GetMethod("EvictExpired", BindingFlags.Instance | BindingFlags.NonPublic)!;
        evict.Invoke(cache, new object[] { now + ttl - TimeSpan.FromMinutes(5) });
        Assert.Equal(1, cache.Count);
        evict.Invoke(cache, new object[] { now + ttl + TimeSpan.FromMinutes(5) });
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task LinuxColonAndWindowsReservedCharactersListSearchSelectAndDeduplicateInZip()
    {
        var entries = new (string Path, byte[] Content)[]
        {
            ("Maildir/cur/12:30.log", "colon"u8.ToArray()),
            ("Maildir/cur/12*30.log", "star"u8.ToArray()),
            ("Maildir/cur/a?b<c>d|e\"f.txt", "reserved"u8.ToArray()),
            ("Maildir/cur/trailing.", "dot"u8.ToArray()),
            ("Maildir/cur/trailing ", "space"u8.ToArray())
        };
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestFiles = new List<object>
            {
                new { RelativePath = "Maildir", SizeBytes = 0L, Sha256Checksum = "", LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = true, IsSymlink = false },
                new { RelativePath = "Maildir/cur", SizeBytes = 0L, Sha256Checksum = "", LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = true, IsSymlink = false }
            };
            foreach (var (path, content) in entries)
            {
                using (var s = zip.CreateEntry("content/" + path, CompressionLevel.Optimal).Open()) s.Write(content);
                manifestFiles.Add(new { RelativePath = path, SizeBytes = (long)content.Length, Sha256Checksum = Convert.ToHexStringLower(SHA256.HashData(content)), LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = false, IsSymlink = false });
            }
            using var m = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
            JsonSerializer.Serialize(m, new { Version = 1, Files = manifestFiles });
        }

        var archiveBytes = ms.ToArray();
        var index = await BackupArchive.BuildIndexAsync(new MemoryStream(archiveBytes), "a", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        var listed = index.List(new BackupFileListRequest("Maildir/cur", null, 1, 50));
        Assert.Equal(5, listed.Items.Count);
        Assert.Contains(listed.Items, e => e.Name == "12:30.log" && e.Path == "Maildir/cur/12:30.log");

        var searched = index.List(new BackupFileListRequest("", "12:30", 1, 50));
        Assert.Single(searched.Items);
        Assert.Equal("Maildir/cur/12:30.log", searched.Items[0].Path);

        var singleSel = index.Resolve(["Maildir/cur/12:30.log"], "backup");
        Assert.Equal("12_30.log", singleSel.Filename);

        var folderSel = index.Resolve(["Maildir"], "backup");
        using var source = new MemoryStream(archiveBytes);
        using var outZipStream = new MemoryStream();
        await BackupSelectionStreamer.WriteAsync(outZipStream, source, folderSel, CancellationToken.None);

        outZipStream.Position = 0;
        using var outZip = new ZipArchive(outZipStream, ZipArchiveMode.Read);
        var fileEntries = outZip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
        Assert.Equal(5, fileEntries.Count);
        Assert.Equal(5, fileEntries.Select(e => e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var entry in fileEntries)
        {
            var leaf = entry.FullName.Split('/').Last();
            Assert.DoesNotContain(leaf, c => c is ':' or '*' or '?' or '"' or '<' or '>' or '|');
            Assert.False(leaf.EndsWith('.') || leaf.EndsWith(' '));
        }
        Assert.Contains(fileEntries, e => e.FullName == "Maildir/cur/12_30.log");
        Assert.Contains(fileEntries, e => e.FullName == "Maildir/cur/12_30 (2).log");
        Assert.Contains(fileEntries, e => e.FullName == "Maildir/cur/trailing_");
        Assert.Contains(fileEntries, e => e.FullName == "Maildir/cur/trailing_ (2)");
    }

    private static byte[] BuildArchiveWithManifestEntries(params object[] files)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var manifest = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
            JsonSerializer.Serialize(manifest, new { Version = 1, Files = files });
        }
        return output.ToArray();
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

[Collection(StreamingMemoryCollection.Name)]
public sealed class ArchiveScaleMemoryTests
{
    [Fact]
    public async Task M1_MemoryBytesFitsRealRetainedHeapWithinTwentyFivePercent()
    {
        const string childVariable = "BACKUP_PLATFORM_ARCHIVE_HEAP_CHILD";
        if (Environment.GetEnvironmentVariable(childVariable) != "1")
        {
            var assembly = typeof(ArchiveScaleMemoryTests).Assembly.Location;
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add("vstest");
            start.ArgumentList.Add(assembly);
            start.ArgumentList.Add("--TestAdapterPath:" + Path.GetDirectoryName(assembly)!);
            start.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName~ArchiveScaleMemoryTests.M1_MemoryBytesFitsRealRetainedHeapWithinTwentyFivePercent");
            start.Environment[childVariable] = "1";
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, $"Isolated heap measurement failed (exit {process.ExitCode}).\n{await output}\n{await error}");
            return;
        }
        const int count = 40_000;
        var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var manifestBuffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(manifestBuffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("Version", 1);
                writer.WritePropertyName("Files");
                writer.WriteStartArray();
                var emptySha = Convert.ToHexStringLower(SHA256.HashData([]));
                for (var i = 0; i < count; i++)
                {
                    var name = $"tenant-folder/subfolder-{i / 100:D3}/document-entry-{i:D6}.txt";
                    zip.CreateEntry("content/" + name, CompressionLevel.NoCompression).Open().Dispose();
                    writer.WriteStartObject();
                    writer.WriteString("RelativePath", name);
                    writer.WriteNumber("SizeBytes", 0);
                    writer.WriteString("Sha256Checksum", emptySha);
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
        var archiveBytes = archive.ToArray();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var before = GC.GetTotalMemory(true);
        var index = await BackupArchive.BuildIndexAsync(new MemoryStream(archiveBytes), "m1", BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var after = GC.GetTotalMemory(true);
        var realBytes = Math.Max(1L, after - before);
        var diff = Math.Abs(index.MemoryBytes - realBytes);
        Assert.True(diff <= realBytes * 0.25, $"Estimated {index.MemoryBytes} vs real {realBytes}");
        GC.KeepAlive(archiveBytes);
        GC.KeepAlive(index);
    }
}

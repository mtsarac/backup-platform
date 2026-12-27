using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Api.Downloads;
using BackupPlatform.Encryption;

namespace BackupPlatform.UnitTests.Downloads;

public sealed class BackupArchiveTests
{
    private static readonly RSA Key = RSA.Create(4096);

    private static Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>> UnwrapDek() =>
        (recipients, _) =>
        {
            var keyId = BpeFormat.KeyId(Key);
            foreach (var recipient in recipients.Where(item => item.KeyId == keyId))
            {
                var dek = Key.Decrypt(recipient.WrappedDek, RSAEncryptionPadding.OaepSHA256);
                if (dek.Length == BpeFormat.DekLength) return Task.FromResult(dek);
            }
            throw new BpeFormatException("No recipient matches.");
        };

    private sealed record TestFile(string Path, byte[] Content, DateTimeOffset ModifiedUtc);

    private static async Task<byte[]> BuildZipAsync(IEnumerable<TestFile> files, IEnumerable<string>? folders = null, bool includeManifest = true, string? manifestOverride = null)
    {
        using var output = new MemoryStream();
        var entries = new List<object>();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var folder in folders ?? [])
            {
                entries.Add(new { RelativePath = folder, SizeBytes = 0, Sha256Checksum = "", LastWriteTimeUtc = "2026-12-01T09:00:00Z", IsDirectory = true, IsSymlink = false });
            }
            foreach (var file in files)
            {
                var entry = archive.CreateEntry("content/" + file.Path, CompressionLevel.Optimal);
                await using (var stream = entry.Open()) await stream.WriteAsync(file.Content);
                entries.Add(new
                {
                    RelativePath = file.Path,
                    SizeBytes = file.Content.Length,
                    Sha256Checksum = Convert.ToHexStringLower(SHA256.HashData(file.Content)),
                    LastWriteTimeUtc = file.ModifiedUtc.ToString("O"),
                    IsDirectory = false,
                    IsSymlink = false
                });
            }
            if (includeManifest)
            {
                await using var stream = archive.CreateEntry("manifest.json", CompressionLevel.Optimal).Open();
                if (manifestOverride is not null) await stream.WriteAsync(Encoding.UTF8.GetBytes(manifestOverride));
                else await JsonSerializer.SerializeAsync(stream, new { Version = 1, Files = entries });
            }
        }
        return output.ToArray();
    }

    private static async Task<byte[]> EncryptAsync(byte[] plain, int chunkSize)
    {
        using var output = new MemoryStream();
        await BpeEncryptor.EncryptAsync(new MemoryStream(plain), output, plain.Length,
            [new BpeRecipient(BpeRecipientType.TenantWrap, 1, Key)], new BpeEncryptOptions(chunkSize));
        return output.ToArray();
    }

    private static byte[] Data(int seed, int length) => Enumerable.Range(0, length).Select(i => (byte)((i * 31 + seed) % 251)).ToArray();

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 128)]
    [InlineData(true, 65536)]
    public async Task ListsFoldersFirstSortedAndPagedAndSearchesBelowFolder(bool encrypted, int chunkSize)
    {
        var modified = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var bytes = await BuildZipAsync(
        [
            new("docs/Raporlar.txt", Data(1, 300), modified),
            new("docs/Alt/iki.txt", Data(2, 500), modified),
            new("docs/c.txt", [], modified),
            new("root.txt", Data(3, 17), modified)
        ], ["docs", "docs/Alt"]);
        var stored = encrypted ? await EncryptAsync(bytes, chunkSize) : bytes;
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(stored), encrypted, encrypted ? UnwrapDek() : null);

        var root = reader.Index.List(new BackupFileListRequest());
        Assert.Equal(["docs", "root.txt"], root.Items.Select(i => i.Name));
        Assert.True(root.Items[0].IsFolder);
        Assert.Equal(800, root.Items[0].SizeBytes);
        Assert.False(root.Items[1].IsFolder);
        Assert.Equal(17, root.Items[1].SizeBytes);

        var page = reader.Index.List(new BackupFileListRequest("docs", Page: 2, PageSize: 2));
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(["Raporlar.txt"], page.Items.Select(i => i.Name));

        var search = reader.Index.List(new BackupFileListRequest("docs", "rap", 1, 50));
        Assert.Equal(["docs/Raporlar.txt"], search.Items.Select(i => i.Path));
    }

    [Fact]
    public async Task ReadsFileAcrossChunkBordersAndVerifiesSha256()
    {
        var content = Data(7, 70_000);
        var bytes = await BuildZipAsync([new("docs/big.bin", content, DateTimeOffset.UtcNow)], ["docs"]);
        var stored = await EncryptAsync(bytes, 1024);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(stored), true, UnwrapDek());
        await using var stream = await reader.OpenFileAsync("docs/big.bin");
        using var output = new MemoryStream();
        await stream.CopyToAsync(output);
        Assert.Equal(content, output.ToArray());
    }

    [Fact]
    public async Task EmptyFileAndTurkishSpacesAndLongNamesWork()
    {
        var longName = new string('a', 200) + ".txt";
        var files = new[]
        {
            new TestFile("boş dosya.txt", [], DateTimeOffset.UtcNow),
            new TestFile("İstanbul/çğıöşü/" + longName, Data(4, 64), DateTimeOffset.UtcNow)
        };
        var folders = new[] { "İstanbul", "İstanbul/çğıöşü" };
        var bytes = await BuildZipAsync(files, folders);
        var stored = await EncryptAsync(bytes, 512);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(stored), true, UnwrapDek());
        var list = reader.Index.List(new BackupFileListRequest("İstanbul/çğıöşü"));
        Assert.Equal([longName], list.Items.Select(i => i.Name));
        await using var stream = await reader.OpenFileAsync(files[0].Path);
        Assert.Equal(0, stream.Length);
        Assert.Equal(0, await stream.ReadAsync(new byte[1]));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("a\\b.txt")]
    [InlineData("bad\nname.txt")]
    [InlineData("a/../b.txt")]
    public async Task HostileArchiveNamesAreRejected(string name)
    {
        var bytes = await BuildZipAsync([new(name, Data(1, 10), DateTimeOffset.UtcNow)]);
        await Assert.ThrowsAsync<BackupArchiveException>(() => BackupArchive.OpenAsync(new MemoryStream(bytes), false, null));
    }

    [Fact]
    public async Task ManifestAndZipDirectoryDisagreementIsReportedAsDamaged()
    {
        var bytes = await BuildZipAsync([new("a.txt", Data(1, 10), DateTimeOffset.UtcNow)], manifestOverride: "{\"Version\":1,\"Files\":[]}");
        var exception = await Assert.ThrowsAsync<BackupArchiveException>(() => BackupArchive.OpenAsync(new MemoryStream(bytes), false, null));
        Assert.Equal("archive_damaged", exception.Code);
    }

    [Fact]
    public async Task IgnoresNestedMetadataInManifestEntriesAndRoot()
    {
        var manifest = """
            {"Metadata":[{"Files":"ignored"}],"Files":[
                {"RelativePath":"docs","Metadata":{"RelativePath":["ignored"]},"SizeBytes":0,
                 "Sha256Checksum":"","LastWriteTimeUtc":"2026-12-01T09:00:00Z","IsDirectory":true}
            ],"Version":1}
            """;
        var bytes = await BuildZipAsync([], manifestOverride: manifest);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        Assert.Equal("docs", Assert.Single(reader.Index.List(new()).Items).Path);
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("AUX .log", "_AUX .log")]
    [InlineData("COM1", "_COM1")]
    [InlineData("LPT¹.dat", "_LPT¹.dat")]
    [InlineData("COM10", "COM10")]
    public async Task ReservedWindowsDeviceNamesArePrefixedInDirectDownloads(string name, string expected)
    {
        var bytes = await BuildZipAsync([new(name, [1], DateTimeOffset.UnixEpoch)]);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        Assert.Equal(expected, reader.Index.Resolve([name], "backup").DisplayName);
    }

    [Fact]
    public async Task ReservedWindowsPrefixFitsWithinTheFileNameLimit()
    {
        var name = "NUL." + new string('a', 251);
        var bytes = await BuildZipAsync([new(name, [1], DateTimeOffset.UnixEpoch)]);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        Assert.Equal("_NUL." + new string('a', 250), reader.Index.Resolve([name], "backup").DisplayName);
    }

    [Fact]
    public async Task SelectionZipDistinguishesFoldersAndFilesWithTheSameCleanedName()
    {
        var bytes = await BuildZipAsync(
            [new("a?/child.txt", [1], DateTimeOffset.UnixEpoch), new("a_", [2], DateTimeOffset.UnixEpoch)], ["a?"]);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        using var output = new MemoryStream();
        using var source = new MemoryStream(bytes);
        await BackupSelectionStreamer.WriteAsync(output, source, reader.Index.Resolve(["a?", "a_"], "backup"), default);
        output.Position = 0;
        using var zip = new ZipArchive(output, ZipArchiveMode.Read);
        Assert.Equal(["a_ (2)", "a_/", "a_/child.txt"], zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task SelectionZipKeepsCollidingMaximumLengthFileNamesExtractable()
    {
        var stem = new string('x', 250);
        var bytes = await BuildZipAsync(
            [new(stem + "?.txt", [1], DateTimeOffset.UnixEpoch), new(stem + "*.txt", [2], DateTimeOffset.UnixEpoch)]);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        using var output = new MemoryStream();
        await BackupSelectionStreamer.WriteAsync(output, new MemoryStream(bytes), reader.Index.Resolve([stem + "?.txt", stem + "*.txt"], "backup"), default);
        output.Position = 0;
        using var zip = new ZipArchive(output, ZipArchiveMode.Read);
        Assert.Equal([stem[..247] + " (2).txt", stem + "_.txt"], zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task WrongManifestSha256BreaksFileRead()
    {
        var bytes = await BuildZipAsync([new("a.txt", Data(1, 10), DateTimeOffset.UtcNow)],
            manifestOverride: "{\"Version\":1,\"Files\":[{\"RelativePath\":\"a.txt\",\"SizeBytes\":10,\"Sha256Checksum\":\"" + new string('0', 64) + "\",\"LastWriteTimeUtc\":\"2026-12-01T09:00:00Z\",\"IsDirectory\":false,\"IsSymlink\":false}]}");
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        await using var stream = await reader.OpenFileAsync("a.txt");
        await Assert.ThrowsAsync<BackupArchiveException>(async () =>
        {
            using var output = new MemoryStream();
            await stream.CopyToAsync(output);
        });
    }

    [Fact]
    public async Task DamagedEncryptedChunkFailsOnFileRead()
    {
        var bytes = await BuildZipAsync([new("a.bin", Data(9, 10_000), DateTimeOffset.UtcNow)]);
        var stored = await EncryptAsync(bytes, 128);
        var headerLength = (int)BinaryPrimitives.ReadUInt32BigEndian(stored.AsSpan(8, 4));
        stored[12 + headerLength + 2 * (128 + BpeFormat.TagLength)] ^= 1;
        var exception = await Assert.ThrowsAsync<BackupArchiveException>(async () =>
        {
            await using var reader = await BackupArchive.OpenAsync(new MemoryStream(stored), true, UnwrapDek());
            await using var stream = await reader.OpenFileAsync("a.bin");
            using var output = new MemoryStream();
            await stream.CopyToAsync(output);
        });
        Assert.Equal("integrity_mismatch", exception.Code);
    }

    [Fact]
    public async Task ResolveSelectionRejectsEscapesAndComputesSize()
    {
        var bytes = await BuildZipAsync(
        [
            new("docs/a.txt", Data(1, 100), DateTimeOffset.UtcNow),
            new("docs/sub/b.txt", Data(2, 250), DateTimeOffset.UtcNow)
        ], ["docs", "docs/sub"]);
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        var selection = reader.Index.Resolve(["docs", "docs/a.txt"], "Muhasebe 2026-12-26 1048");
        Assert.Equal(350, selection.TotalSizeBytes);
        Assert.Equal(2, selection.Files.Count);
        Assert.Equal("Muhasebe 2026-12-26 1048.zip", selection.DisplayName);
        Assert.EndsWith(".zip", selection.Filename);
        var single = reader.Index.Resolve(["docs/a.txt"], "Muhasebe 2026-12-26 1048");
        Assert.Equal("a.txt", single.Filename);
        Assert.Equal(100, single.TotalSizeBytes);
        var folder = reader.Index.Resolve(["docs"], "Muhasebe 2026-12-26 1048");
        Assert.Equal("docs.zip", folder.DisplayName);
        Assert.Throws<BackupArchiveException>(() => reader.Index.Resolve(["../etc/passwd"], "Muhasebe 2026-12-26 1048"));
    }

    [Fact]
    public async Task CacheIsBoundedByBytesAndExpiresAndSingleFlies()
    {
        var bytes = await BuildZipAsync([new("a.txt", Data(1, 1024), DateTimeOffset.UtcNow)]);
        var cache = new BackupArchiveIndexCache(100_000, TimeSpan.FromMinutes(15));
        var calls = 0;
        Task<BackupArchiveIndex> Load(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return BackupArchive.BuildIndexAsync(new MemoryStream(bytes), "a", BackupArchiveLimits.MaxEntries, 100_000, token);
        }
        var first = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => cache.GetOrLoadAsync("k", Load, CancellationToken.None)));
        Assert.All(first, index => Assert.Same(first[0], index));
        Assert.Equal(1, calls);
        var second = await cache.GetOrLoadAsync("k", Load, CancellationToken.None);
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task EmptyFileWithWrongChecksumFails()
    {
        var bytes = await BuildZipAsync([new("empty.txt", [], DateTimeOffset.UtcNow)],
            manifestOverride: "{\"Version\":1,\"Files\":[{\"RelativePath\":\"empty.txt\",\"SizeBytes\":0,\"Sha256Checksum\":\"" + new string('0', 64) + "\",\"LastWriteTimeUtc\":\"2026-12-01T09:00:00Z\",\"IsDirectory\":false,\"IsSymlink\":false}]}");
        await using var reader = await BackupArchive.OpenAsync(new MemoryStream(bytes), false, null);
        await using var stream = await reader.OpenFileAsync("empty.txt");
        var exception = await Assert.ThrowsAsync<BackupArchiveException>(async () => await stream.ReadExactlyAsync(new byte[1]));
        Assert.Equal("integrity_mismatch", exception.Code);
    }
}

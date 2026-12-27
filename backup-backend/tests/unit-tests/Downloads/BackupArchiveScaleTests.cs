using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Api.Downloads;
using BackupPlatform.Encryption;

namespace BackupPlatform.UnitTests.Downloads;

[Collection("ArchiveScale")]
public sealed class BackupArchiveScaleTests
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

    [Fact]
    public Task TwoHundredThousandEntriesListWithinBudgetWithBoundedCache() =>
        MeasureAsync(200, 1000, TimeSpan.FromSeconds(10));

    [Fact]
    public Task ScaledDownArchiveMeetsTwoSecondColdBudgetUnderParallelLoad() =>
        MeasureAsync(25, 1000, TimeSpan.FromSeconds(2));

    private static async Task MeasureAsync(int folders, int perFolder, TimeSpan coldBudget)
    {
        var path = Path.Combine(Path.GetTempPath(), "bp-scale-" + Guid.NewGuid().ToString("N") + ".bpe");
        try
        {
            var content = new byte[] { 42 };
            var checksum = Convert.ToHexStringLower(SHA256.HashData(content));
            await using (var encrypted = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
            {
                await using var plain = new MemoryStream();
                using (var archive = new ZipArchive(plain, ZipArchiveMode.Create, leaveOpen: true))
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
                            var folderName = $"k{folder:D3}";
                            WriteFolder(writer, folderName, "2026-12-01T09:00:00Z");
                            for (var file = 0; file < perFolder; file++)
                            {
                                var entryName = $"content/{folderName}/f{file:D4}.txt";
                                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                                await using (var stream = entry.Open()) await stream.WriteAsync(content);
                                WriteFile(writer, $"{folderName}/f{file:D4}.txt", checksum, "2026-12-01T09:00:00Z");
                            }
                        }
                        writer.WriteEndArray();
                        writer.WriteEndObject();
                    }
                    await using (var manifest = archive.CreateEntry("manifest.json", CompressionLevel.Optimal).Open())
                    {
                        manifestBuffer.Position = 0;
                        await manifestBuffer.CopyToAsync(manifest);
                    }
                }
                plain.Position = 0;
                await BpeEncryptor.EncryptAsync(plain, encrypted, plain.Length,
                    [new BpeRecipient(BpeRecipientType.TenantWrap, 1, Key)], new BpeEncryptOptions(ChunkSize: 1 << 20));
            }

            var bytesRead = 0L;
            var cache = new BackupArchiveIndexCache();
            var cold = Stopwatch.StartNew();
            BackupArchiveIndex? first = null;
            await using (var source = new CountingStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.Asynchronous), count => Interlocked.Add(ref bytesRead, count)))
            {
                first = await cache.GetOrLoadAsync("scale", token => BackupArchive.LoadIndexAsync(source, true, UnwrapDek(), token), CancellationToken.None);
            }
            var coldList = first!.List(new BackupFileListRequest($"k{folders / 5:D3}", Page: 2, PageSize: 100));
            cold.Stop();
            Assert.Equal(folders * perFolder + folders, first.EntryCount);
            Assert.Equal(perFolder, coldList.TotalCount);
            Assert.Equal(100, coldList.Items.Count);
            Assert.True(cold.Elapsed < coldBudget, $"Cold listing took {cold.ElapsedMilliseconds} ms");

            var beforeWarm = bytesRead;
            var warm = Stopwatch.StartNew();
            var second = await cache.GetOrLoadAsync("scale", _ => Task.FromResult(first), CancellationToken.None);
            var warmList = second.List(new BackupFileListRequest($"k{folders / 5:D3}", Page: 2, PageSize: 100));
            warm.Stop();
            Assert.Equal(coldList.Items.Select(i => i.Path), warmList.Items.Select(i => i.Path));
            Assert.Equal(beforeWarm, bytesRead);
            Assert.True(warm.Elapsed < TimeSpan.FromMilliseconds(200), $"Warm listing took {warm.ElapsedMilliseconds} ms");
            Assert.True(cache.TotalBytes <= BackupArchiveLimits.CacheBytes);
            var fileLength = new FileInfo(path).Length;
            Console.WriteLine($"SCALE: folders={folders} cold={cold.ElapsedMilliseconds}ms warm={warm.ElapsedMilliseconds}ms read={bytesRead}/{fileLength} cache={cache.TotalBytes}");
            Assert.True(bytesRead < fileLength * 2, $"Read {bytesRead} of {fileLength} bytes");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static void WriteFolder(Utf8JsonWriter writer, string name, string modified)
    {
        writer.WriteStartObject();
        writer.WriteString("RelativePath", name);
        writer.WriteNumber("SizeBytes", 0);
        writer.WriteString("Sha256Checksum", "");
        writer.WriteString("LastWriteTimeUtc", modified);
        writer.WriteBoolean("IsDirectory", true);
        writer.WriteBoolean("IsSymlink", false);
        writer.WriteEndObject();
    }

    private static void WriteFile(Utf8JsonWriter writer, string name, string checksum, string modified)
    {
        writer.WriteStartObject();
        writer.WriteString("RelativePath", name);
        writer.WriteNumber("SizeBytes", 1);
        writer.WriteString("Sha256Checksum", checksum);
        writer.WriteString("LastWriteTimeUtc", modified);
        writer.WriteBoolean("IsDirectory", false);
        writer.WriteBoolean("IsSymlink", false);
        writer.WriteEndObject();
    }

    private sealed class CountingStream(Stream inner, Action<int> onRead) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            onRead(read);
            return read;
        }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() => inner.Flush();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}

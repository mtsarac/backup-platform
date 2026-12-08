using System.Security.Cryptography;
using BackupPlatform.Application.Agents;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Infrastructure.Agents;

namespace BackupPlatform.UnitTests.Agents;

public sealed class FileAgentUpdateManifestStoreTests : IDisposable
{
    private const long PackageSize = 160L * 1024 * 1024;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bp-update-store-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private static AgentUpdateManifest Manifest(long size, string sha256) => new()
    {
        Payload = new() { Version = "2.0.0", Platform = "linux-x64", MinimumSupportedVersion = "1.0.0", PackageSha256 = sha256, PackageSize = size, DownloadUrl = "/x", PublishedAt = DateTimeOffset.UnixEpoch },
        KeyId = "k", SignatureBase64 = "s"
    };

    [Fact]
    public async Task A_package_far_larger_than_any_buffer_is_stored_in_small_chunks_and_verified()
    {
        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var reference = new PatternStream(PackageSize)) { var block = new byte[1 << 20]; int n; while ((n = reference.Read(block)) > 0) expected.AppendData(block, 0, n); }
        var sha = Convert.ToHexStringLower(expected.GetHashAndReset());

        using var source = new PatternStream(PackageSize);
        var store = new FileAgentUpdateManifestStore(_root);
        await store.SaveManifestAsync(Manifest(PackageSize, sha), source);

        // Memory is bounded by the largest single read the store asked for, not by the package: a buffering implementation would ask for the whole thing.
        Assert.InRange(source.LargestRead, 1, 256 * 1024);
        Assert.Equal(PackageSize, new FileInfo(Path.Combine(_root, "linux-x64", "2.0.0", "package")).Length);
        // The download side hands the endpoint a file stream positioned at the start, never a byte array of the package.
        await using var served = store.OpenPackage("linux-x64", "2.0.0");
        Assert.IsType<FileStream>(served);
        Assert.Equal(PackageSize, served.Length);
        Assert.Equal(sha, Convert.ToHexStringLower(await SHA256.HashDataAsync(served)));
        Assert.Null(store.OpenPackage("linux-x64", "9.9.9"));
    }

    [Fact]
    public async Task A_package_that_differs_from_its_manifest_is_refused_and_leaves_nothing_behind()
    {
        var store = new FileAgentUpdateManifestStore(_root);
        var wrongHash = Manifest(1024, new string('0', 64));
        var hashError = await Assert.ThrowsAsync<AgentUpdatePackageMismatchException>(() => store.SaveManifestAsync(wrongHash, new PatternStream(1024)));
        Assert.Equal("package_hash_mismatch", hashError.Code);
        var oversized = await Assert.ThrowsAsync<AgentUpdatePackageMismatchException>(() => store.SaveManifestAsync(Manifest(1024, new string('0', 64)), new PatternStream(5000)));
        Assert.Equal("package_size_mismatch", oversized.Code);
        var truncated = await Assert.ThrowsAsync<AgentUpdatePackageMismatchException>(() => store.SaveManifestAsync(Manifest(5000, new string('0', 64)), new PatternStream(1024)));
        Assert.Equal("package_size_mismatch", truncated.Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_root, "linux-x64")));
    }

    [Fact]
    public async Task Retirement_hides_release_and_package_without_affecting_other_platforms_and_is_reversible()
    {
        var bytes = "package"u8.ToArray();
        var manifest = Manifest(bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var store = new FileAgentUpdateManifestStore(_root);
        await store.SaveManifestAsync(manifest, new MemoryStream(bytes));
        var arm = manifest with { Payload = manifest.Payload with { Platform = "linux-arm64" } };
        await store.SaveManifestAsync(arm, new MemoryStream(bytes));
        Assert.True(await store.SetRetiredAsync("linux-arm64", "2.0.0", true));
        var restarted = new FileAgentUpdateManifestStore(_root);
        Assert.Null(await restarted.GetLatestManifestAsync("linux-arm64"));
        Assert.Null(restarted.OpenPackage("linux-arm64", "2.0.0"));
        Assert.Equal(manifest, await restarted.GetLatestManifestAsync("linux-x64"));
        await using (var package = restarted.OpenPackage("linux-x64", "2.0.0")) Assert.NotNull(package);
        Assert.True(await restarted.SetRetiredAsync("linux-arm64", "2.0.0", false));
        Assert.Equal(arm, await restarted.GetLatestManifestAsync("linux-arm64"));
        await using (var package = restarted.OpenPackage("linux-arm64", "2.0.0")) Assert.NotNull(package);
        Assert.False(await restarted.SetRetiredAsync("linux-arm64", "3.0.0", true));
    }

    [Fact]
    public async Task The_retired_one_zero_series_never_shadows_the_newest_usable_release()
    {
        var bytes = "package"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var store = new FileAgentUpdateManifestStore(_root);
        var usable = Manifest(bytes.Length, sha);
        usable = usable with { Payload = usable.Payload with { Version = "0.4.0" } };
        await store.SaveManifestAsync(usable, new MemoryStream(bytes));
        var retiredSeries = usable with { Payload = usable.Payload with { Version = "1.0.5" } };
        await store.SaveManifestAsync(retiredSeries, new MemoryStream(bytes));
        Assert.Equal(usable, await store.GetLatestManifestAsync("linux-x64"));
    }

    /// <summary>Deterministic bytes of a given length that are never held in memory; not seekable, so nothing can ask for its Length.</summary>
    private sealed class PatternStream(long length) : Stream
    {
        private long _position;
        public int LargestRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            LargestRead = Math.Max(LargestRead, buffer.Length);
            var count = (int)Math.Min(buffer.Length, length - _position);
            for (var i = 0; i < count; i++) buffer[i] = (byte)((_position + i) * 31 % 251);
            _position += count;
            return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

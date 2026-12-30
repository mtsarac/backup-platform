using System.Security.Cryptography;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Smb;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class SmbStorageProviderIntegrationTests
{
    private static SmbStorageOptions Options(SmbServer server, string? share = null, string? folder = null, Guid? tenant = null, Guid? connection = null) =>
        new(server.Host, share ?? server.Share, folder, tenant ?? Guid.NewGuid(), connection ?? Guid.NewGuid());

    private static SmbStorageProvider Provider(SmbServer server, string? password = null, string? share = null, string? folder = null,
        Guid? tenant = null, Guid? connection = null) =>
        new(Options(server, share, folder, tenant, connection),
            _ => ValueTask.FromResult(new SmbCredential(server.User, password ?? server.Password)),
            new SmbNetworkOptions([$"{server.Host}/32"]));

    [Fact]
    public async Task Samba_share_lifecycle_folders_readback_and_capacity()
    {
        var server = TestContainers.SmbServer;
        var tenant = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var provider = Provider(server, tenant: tenant, connection: connection);

        Assert.Equal("/backup-platform", await provider.EnsureDefaultFolderAsync(default));
        var root = await provider.ListFoldersAsync("/", default);
        Assert.Equal("/", root.CurrentFolder);
        Assert.Equal("/backup-platform", root.ResolvedBaseDirectory);
        Assert.Contains(root.Entries, entry => entry.Name == "backup-platform" && entry.CanOpen);

        var created = await provider.CreateFolderAsync("/backup-platform", "Yedekler 2026", default);
        Assert.Equal("/backup-platform/Yedekler 2026", created.Path);
        await Assert.ThrowsAsync<StorageException>(() => provider.CreateFolderAsync("/backup-platform", "Yedekler 2026", default));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/backup-platform", "../escape", default));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/backup-platform", "nested/folder", default));
        var listing = await provider.ListFoldersAsync("/backup-platform", default);
        Assert.Contains(listing.Entries, entry => entry.Path == created.Path);

        var key = new StorageObjectKey($"{tenant:N}/job/run/attempt/backup.bak");
        byte[] content = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        var checksum = ContentChecksum.Sha256(SHA256.HashData(content));
        using (var upload = new MemoryStream(content))
        {
            var metadata = await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, content.Length), null, default);
            Assert.Equal(content.Length, metadata.SizeBytes);
            Assert.Equal(checksum, metadata.Checksum);
        }
        Assert.True(await provider.ExistsAsync(key, default));
        Assert.Equal(content.Length, (await provider.GetMetadataAsync(key, default))!.SizeBytes);
        Assert.Equal(StorageVerificationStatus.Verified, (await provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), default)).Status);
        await using (var read = await provider.OpenReadAsync(key, default))
        {
            using var copy = new MemoryStream();
            await read.CopyToAsync(copy);
            Assert.Equal(content, copy.ToArray());
        }

        var chosen = Provider(server, folder: created.Path, tenant: tenant, connection: connection);
        var chosenKey = new StorageObjectKey($"{tenant:N}/job/run/attempt/chosen.bak");
        using (var upload = new MemoryStream(content))
            await chosen.PutAsync(chosenKey, upload, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, content.Length), null, default);
        Assert.Equal(StorageVerificationStatus.Verified, (await chosen.VerifyAsync(chosenKey, new StorageVerificationExpectation(content.Length, checksum), default)).Status);
        Assert.False(await provider.ExistsAsync(chosenKey, default));

        var capacity = await provider.GetCapacityAsync(default);
        Assert.True(capacity.TotalBytes > 0);
        Assert.True(capacity.FreeBytes > 0);
        Assert.InRange(capacity.UsedBytes, 0, capacity.TotalBytes);
        Assert.Equal(capacity.TotalBytes, capacity.UsedBytes + capacity.FreeBytes);

        Assert.True(await provider.DeleteAsync(key, default));
        Assert.False(await provider.ExistsAsync(key, default));
        Assert.False(await provider.DeleteAsync(key, default));
    }

    [Fact]
    public async Task Wrong_password_missing_share_and_full_disk_fail_with_distinct_failures()
    {
        var server = TestContainers.SmbServer;
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");

        var badPassword = await Assert.ThrowsAsync<StorageException>(() => Provider(server, password: "not-the-password").ExistsAsync(key, default));
        Assert.Equal(StorageFailureKind.AuthenticationFailed, badPassword.Kind);
        Assert.DoesNotContain("not-the-password", badPassword.ToString(), StringComparison.Ordinal);

        var missingShare = await Assert.ThrowsAsync<StorageException>(() => Provider(server, share: "MissingShare").ExistsAsync(key, default));
        Assert.Equal(StorageFailureKind.ShareNotFound, missingShare.Kind);

        var small = Provider(server, share: server.SmallShare, folder: "/");
        using var tooLarge = new MemoryStream(RandomNumberGenerator.GetBytes(2 * 1024 * 1024));
        var full = await Assert.ThrowsAsync<StorageException>(() => small.PutAsync(key, tooLarge, new StoragePutOptions(StorageOverwritePolicy.Fail), null, default));
        Assert.Equal(StorageFailureKind.InsufficientSpace, full.Kind);
        Assert.False(await small.ExistsAsync(key, default));
    }

    [Fact]
    public async Task Server_that_does_not_require_signing_still_works_with_client_signing_required()
    {
        await using var container = TestContainers.StartSmbContainer(requireSigning: false, maxProtocol: "SMB3_00");
        var server = new SmbServer(container, container.IpAddress, "Data", "Small", "smbtest", "smbtestpass");
        var provider = Provider(server);
        Assert.Equal("/backup-platform", await provider.EnsureDefaultFolderAsync(default));
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/signing.bak");
        byte[] content = RandomNumberGenerator.GetBytes(64 * 1024);
        var checksum = ContentChecksum.Sha256(SHA256.HashData(content));
        using (var upload = new MemoryStream(content))
            await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, content.Length), null, default);
        Assert.Equal(StorageVerificationStatus.Verified,
            (await provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), default)).Status);
        Assert.True(await provider.DeleteAsync(key, default));
    }

    [Fact]
    public async Task Lost_connection_in_the_middle_of_an_upload_is_a_network_failure()
    {
        await using var container = TestContainers.StartSmbContainer();
        var server = new SmbServer(container, container.IpAddress, "Data", "Small", "smbtest", "smbtestpass");
        var provider = Provider(server);
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/lost.bak");
        var firstWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stream = new PausingStream(RandomNumberGenerator.GetBytes(2 * 1024 * 1024), firstWritten, release);

        var upload = provider.PutAsync(key, stream, new StoragePutOptions(StorageOverwritePolicy.Fail), null, default);
        await firstWritten.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await container.StopAsync();
        release.TrySetResult();

        var error = await Assert.ThrowsAsync<StorageException>(() => upload.WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.Equal(StorageFailureKind.NetworkUnavailable, error.Kind);
    }

    private sealed class PausingStream(byte[] content, TaskCompletionSource firstWritten, TaskCompletionSource release) : Stream
    {
        private int _offset;
        private int _reads;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => content.Length;
        public override long Position { get => _offset; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_reads == 0)
            {
                _reads++;
                var count = Math.Min(buffer.Length, content.Length);
                content.AsSpan(0, count).CopyTo(buffer.Span);
                _offset = count;
                return count;
            }
            if (_reads == 1)
            {
                _reads++;
                firstWritten.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
                var count = Math.Min(buffer.Length, content.Length - _offset);
                if (count <= 0) return 0;
                content.AsSpan(_offset, count).CopyTo(buffer.Span);
                _offset += count;
                return count;
            }
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

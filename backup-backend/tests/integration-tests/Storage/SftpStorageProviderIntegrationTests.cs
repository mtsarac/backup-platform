using System.Security.Cryptography;
using BackupPlatform.IntegrationTests.Backup;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Sftp;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class SftpStorageProviderIntegrationTests
{
    private static readonly string[] AllowedNetworks = ["127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];

    private static string Host => SftpServer.Current.Host;
    private static int Port => SftpServer.Current.Port;
    private static string Username => SftpServer.Current.User;
    private static string Password => SftpServer.Current.Password;
    private static string Fingerprint => SftpServer.Current.Fingerprint;
    private static string BaseDir => SftpServer.Current.BaseDirectory;

    [Fact]
    public async Task SftpStorageProvider_FullLifecycle()
    {
        var tenantId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var options = new SftpStorageOptions(Host, Port, Username, "password", BaseDir, Fingerprint, tenantId, connectionId);
        var network = new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks);

        var provider = new SftpStorageProvider(options, _ => ValueTask.FromResult(new SftpCredential(Password, null, null)), network);

        var missingParent = new StorageObjectKey($"{tenantId:N}/missing/parent/object.bak");
        Assert.False(await provider.DeleteAsync(missingParent, CancellationToken.None));
        Assert.False(await provider.DeleteAsync(missingParent, CancellationToken.None));
        var key = new StorageObjectKey($"{tenantId:N}/job1/run1/attempt1/test_backup.bak");
        var content = RandomNumberGenerator.GetBytes(1024 * 64);
        var expectedChecksum = ContentChecksum.Sha256(SHA256.HashData(content));

        using var putStream = new MemoryStream(content);
        var meta = await provider.PutAsync(key, putStream, new StoragePutOptions(StorageOverwritePolicy.Fail, expectedChecksum, content.Length), null, CancellationToken.None);
        Assert.Equal(expectedChecksum, meta.Checksum);
        Assert.Equal(content.Length, meta.SizeBytes);

        var missingObject = new StorageObjectKey($"{tenantId:N}/job1/run1/attempt1/missing.bak");
        Assert.False(await provider.DeleteAsync(missingObject, CancellationToken.None));
        Assert.False(await provider.DeleteAsync(missingObject, CancellationToken.None));
        var exists = await provider.ExistsAsync(key, CancellationToken.None);
        Assert.True(exists);

        var readMeta = await provider.GetMetadataAsync(key, CancellationToken.None);
        Assert.NotNull(readMeta);
        Assert.Equal(content.Length, readMeta!.SizeBytes);

        var verify = await provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, expectedChecksum), CancellationToken.None);
        Assert.Equal(StorageVerificationStatus.Verified, verify.Status);

        await using (var readStream = await provider.OpenReadAsync(key, CancellationToken.None))
        {
            using var ms = new MemoryStream();
            await readStream.CopyToAsync(ms);
            Assert.Equal(content, ms.ToArray());
        }

        var deleted = await provider.DeleteAsync(key, CancellationToken.None);
        Assert.True(deleted);

        var existsAfter = await provider.ExistsAsync(key, CancellationToken.None);
        Assert.False(existsAfter);
        Assert.False(await provider.DeleteAsync(key, CancellationToken.None));
    }

    [Fact]
    public async Task Put_DoesNotReadTheUploadBack_AndVerificationReadsItOnce()
    {
        var tenantId = Guid.NewGuid();
        await using var forwarder = new TcpForwarder(Host, Port);
        forwarder.Start();
        var options = new SftpStorageOptions(forwarder.Host, forwarder.Port, Username, "password", BaseDir, Fingerprint, tenantId, Guid.NewGuid());
        var network = new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks);
        var credentials = new Func<CancellationToken, ValueTask<SftpCredential>>(_ => ValueTask.FromResult(new SftpCredential(Password, null, null)));
        var provider = new SftpStorageProvider(options, credentials, network);
        var key = new StorageObjectKey($"{tenantId:N}/job1/run1/attempt1/readback.bak");
        var content = RandomNumberGenerator.GetBytes(512 * 1024);
        var checksum = ContentChecksum.Sha256(SHA256.HashData(content));
        var beforePut = forwarder.ServerToClientBytes;

        using (var upload = new MemoryStream(content))
        {
            await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, content.Length), null, CancellationToken.None);
        }

        Assert.InRange(forwarder.ServerToClientBytes - beforePut, 0, 64 * 1024);
        var beforeVerify = forwarder.ServerToClientBytes;
        var verification = await provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), CancellationToken.None);
        Assert.Equal(StorageVerificationStatus.Verified, verification.Status);
        Assert.InRange(forwarder.ServerToClientBytes - beforeVerify, content.Length, content.Length + 64 * 1024);
        await provider.DeleteAsync(key, CancellationToken.None);
    }

    [Fact]
    public async Task DamagedUploadIsRejectedByVerification()
    {
        var tenantId = Guid.NewGuid();
        var options = new SftpStorageOptions(Host, Port, Username, "password", BaseDir, Fingerprint, tenantId, Guid.NewGuid());
        var network = new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks);
        var credentials = new Func<CancellationToken, ValueTask<SftpCredential>>(_ => ValueTask.FromResult(new SftpCredential(Password, null, null)));
        var provider = new SftpStorageProvider(options, credentials, network);
        var key = new StorageObjectKey($"{tenantId:N}/damaged/object.bak");
        var content = RandomNumberGenerator.GetBytes(64 * 1024);
        var checksum = ContentChecksum.Sha256(SHA256.HashData(content));
        using (var upload = new MemoryStream(content))
        {
            await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, content.Length), null, CancellationToken.None);
        }

        var remotePath = new SftpPathResolver(options).ResolveCheckedRemotePath(key);
        using (var client = await new SftpSessionManager(options, credentials, network).CreateConnectedClientAsync(CancellationToken.None))
        using (var remote = await client.OpenAsync(remotePath, FileMode.Open, FileAccess.Write, CancellationToken.None))
        {
            remote.WriteByte((byte)(content[0] ^ 1));
            await remote.FlushAsync(CancellationToken.None);
        }

        var verification = await provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), CancellationToken.None);
        Assert.Equal(StorageVerificationStatus.ChecksumMismatch, verification.Status);
        await provider.DeleteAsync(key, CancellationToken.None);
    }

    [Fact]
    public async Task DeleteAsync_PermissionDeniedParent_RemainsFailure()
    {
        var tenantId = Guid.NewGuid();
        var options = new SftpStorageOptions(Host, Port, Username, "password", BaseDir, Fingerprint, tenantId, Guid.NewGuid());
        var network = new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks);
        var provider = new SftpStorageProvider(options, _ => ValueTask.FromResult(new SftpCredential(Password, null, null)), network);
        var key = new StorageObjectKey($"{tenantId:N}/denied/object.bak");
        using var content = new MemoryStream([1, 2, 3]);
        await provider.PutAsync(key, content, new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None);
        var path = new SftpPathResolver(options).ResolveCheckedRemotePath(key);
        var parent = path[..path.LastIndexOf('/')];
        var sessions = new SftpSessionManager(options, _ => ValueTask.FromResult(new SftpCredential(Password, null, null)), network);
        using var client = await sessions.CreateConnectedClientAsync(CancellationToken.None);

        client.ChangePermissions(parent, 0);
        try
        {
            var exception = await Assert.ThrowsAsync<StorageException>(() => provider.DeleteAsync(key, CancellationToken.None));
            Assert.Equal(StorageFailureKind.AccessDenied, exception.Kind);
        }
        finally
        {
            client.ChangePermissions(parent, 700);
            await provider.DeleteAsync(key, CancellationToken.None);
        }
    }

    [Fact]
    public async Task DeleteAsync_AuthenticationFailure_ReleasesLock()
    {
        var tenantId = Guid.NewGuid();
        var options = new SftpStorageOptions(Host, Port, Username, "password", BaseDir, Fingerprint, tenantId, Guid.NewGuid());
        var network = new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks);
        var provider = new SftpStorageProvider(options, _ => ValueTask.FromResult(new SftpCredential(Guid.NewGuid().ToString("N"), null, null)), network);
        var key = new StorageObjectKey($"{tenantId:N}/missing/object.bak");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var exception = await Assert.ThrowsAsync<StorageException>(() => provider.DeleteAsync(key, deadline.Token));
            Assert.Equal(StorageFailureKind.AuthenticationFailed, exception.Kind);
            using var content = new MemoryStream([1, 2, 3]);
            var uploadFailure = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(key, content,
                new StoragePutOptions(StorageOverwritePolicy.Fail), null, deadline.Token));
            Assert.Equal(StorageFailureKind.AuthenticationFailed, uploadFailure.Kind);
        }
    }

    [Fact]
    public async Task AChangedHostKeyAndAWrongPasswordAreDifferentFailureKindsAndNeitherLeaksTheCredential()
    {
        var wrongPassword = Guid.NewGuid().ToString("N");
        var otherFingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData([1, 2, 3])).TrimEnd('=');
        var network = new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks);
        var tenantId = Guid.NewGuid();
        var key = new StorageObjectKey($"{tenantId:N}/object.bak");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var changedKey = new SftpStorageProvider(new SftpStorageOptions(Host, Port, Username, "password", BaseDir, otherFingerprint, tenantId, Guid.NewGuid()),
            _ => ValueTask.FromResult(new SftpCredential(Password, null, null)), network);
        var badLogin = new SftpStorageProvider(new SftpStorageOptions(Host, Port, Username, "password", BaseDir, Fingerprint, tenantId, Guid.NewGuid()),
            _ => ValueTask.FromResult(new SftpCredential(wrongPassword, null, null)), network);

        var hostKey = await Assert.ThrowsAsync<StorageException>(() => changedKey.ExistsAsync(key, deadline.Token));
        var login = await Assert.ThrowsAsync<StorageException>(() => badLogin.ExistsAsync(key, deadline.Token));

        Assert.Equal(StorageFailureKind.HostKeyMismatch, hostKey.Kind);
        Assert.Equal(StorageFailureKind.AuthenticationFailed, login.Kind);
        Assert.DoesNotContain(Password, hostKey.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(wrongPassword, login.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Fingerprint, hostKey.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PutAsync_FailedTemporaryCleanup_RetainsExactKey(bool cancel)
    {
        var tenantId = Guid.NewGuid();
        var options = new SftpStorageOptions(Host, Port, Username, "password", BaseDir, Fingerprint, tenantId, Guid.NewGuid());
        var network = new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks);
        var credentials = new Func<CancellationToken, ValueTask<SftpCredential>>(_ => ValueTask.FromResult(new SftpCredential(Password, null, null)));
        var provider = new SftpStorageProvider(options, credentials, network);
        var key = new StorageObjectKey($"{tenantId:N}/cleanup/object.bak");
        var remote = new SftpPathResolver(options).ResolveCheckedRemotePath(key);
        var parent = remote[..remote.LastIndexOf('/')];
        using var client = await new SftpSessionManager(options, credentials, network).CreateConnectedClientAsync(CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        using var content = new ExplodingReadStream(() =>
        {
            client.ChangePermissions(parent, 555);
            if (cancel) cancellation.Cancel();
        }, cancel);
        StorageException? retained = null;
        try
        {
            var exception = await Record.ExceptionAsync(() => provider.PutAsync(key, content,
                new StoragePutOptions(StorageOverwritePolicy.Fail, ExpectedLength: 3), null, cancellation.Token));
            if (cancel)
            {
                Assert.IsAssignableFrom<OperationCanceledException>(exception);
                retained = Assert.IsType<StorageException>(exception!.Data[nameof(StorageException)]);
            }
            else
            {
                retained = Assert.IsType<StorageException>(exception);
                Assert.Equal(StorageFailureKind.Io, retained.Kind);
            }
            Assert.True(retained.ObjectMayRemain);
            Assert.Equal(new StorageObjectKey($"{tenantId:N}/cleanup/{TemporaryObjectName.Fixed("object.bak")}"), retained.RemainingObjectKey);
            Assert.True(await provider.ExistsAsync(retained.RemainingObjectKey!, CancellationToken.None));
            Assert.False(await provider.ExistsAsync(key, CancellationToken.None));
        }
        finally
        {
            client.ChangePermissions(parent, 700);
            await provider.DeleteAsync(new StorageObjectKey($"{tenantId:N}/cleanup/{TemporaryObjectName.Fixed("object.bak")}"), CancellationToken.None);
        }
    }

    [Fact]
    public async Task DeleteAsync_MissingFinal_RemovesRestartPartial()
    {
        var tenantId = Guid.NewGuid();
        var options = new SftpStorageOptions(Host, Port, Username, "password", BaseDir, Fingerprint, tenantId, Guid.NewGuid());
        var network = new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks);
        var credentials = new Func<CancellationToken, ValueTask<SftpCredential>>(_ => ValueTask.FromResult(new SftpCredential(Password, null, null)));
        var provider = new SftpStorageProvider(options, credentials, network);
        var key = new StorageObjectKey($"{tenantId:N}/restart/object.bak");
        var partial = new StorageObjectKey($"{tenantId:N}/restart/{TemporaryObjectName.Fixed("object.bak")}");
        using var seed = new MemoryStream([1, 2, 3]);
        await provider.PutAsync(partial, seed, new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None);
        Assert.False(await provider.ExistsAsync(key, CancellationToken.None));
        Assert.True(await provider.ExistsAsync(partial, CancellationToken.None));

        Assert.True(await provider.DeleteAsync(key, CancellationToken.None));
        Assert.False(await provider.ExistsAsync(partial, CancellationToken.None));
        Assert.False(await provider.DeleteAsync(key, CancellationToken.None));
        Assert.False(await provider.DeleteAsync(partial, CancellationToken.None));
    }

    private sealed class ExplodingReadStream(Action beforeFailure, bool cancel) : MemoryStream(new byte[3])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            beforeFailure();
            if (cancel) throw new OperationCanceledException(cancellationToken);
            throw new IOException("Injected source read failure.");
        }
    }
}

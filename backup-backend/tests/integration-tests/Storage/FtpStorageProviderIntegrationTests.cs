using System.Net;
using System.Security.Cryptography;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Ftp;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class FtpStorageProviderIntegrationTests
{
    private static FtpStorageOptions Options(FtpServer server, string? password = null, string? folder = null, bool tls = false, string? fingerprint = null,
        Guid? tenant = null, Guid? connection = null, IReadOnlyList<string>? scope = null) =>
        new(server.Host, server.Port, server.User, folder, tls ? FtpEncryptionModes.Ftps : FtpEncryptionModes.None,
            tls ? fingerprint ?? server.Fingerprint : null, tenant ?? Guid.NewGuid(), connection ?? Guid.NewGuid(), scope);

    private static FtpStorageProvider Provider(FtpServer server, string? password = null, string? folder = null, bool tls = false, string? fingerprint = null,
        Guid? tenant = null, Guid? connection = null, IReadOnlyList<string>? scope = null) =>
        new(Options(server, password, folder, tls, fingerprint, tenant, connection, scope),
            _ => ValueTask.FromResult(new FtpCredential(password ?? server.Password)),
            new FtpNetworkOptions(IPAddress.TryParse(server.Host, out _) ? [$"{server.Host}/32"] : ["127.0.0.0/8"]));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ftp_lifecycle_put_verify_read_delete_and_no_replace_against_real_server(bool tls)
    {
        var certificate = tls ? TestContainers.CreateFtpCertificate() : null;
        await using var server = TestContainers.StartFtp(tls, certificate);
        var tenant = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var provider = Provider(server, tls: tls, tenant: tenant, connection: connection);

        Assert.Equal("/backup-platform", await provider.EnsureDefaultFolderAsync(default));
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
        Assert.Equal(StorageVerificationStatus.Verified,
            (await provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), default)).Status);
        await using (var read = await provider.OpenReadAsync(key, default))
        {
            using var copy = new MemoryStream();
            await read.CopyToAsync(copy);
            Assert.Equal(content, copy.ToArray());
        }
        using (var second = new MemoryStream(content))
        {
            var duplicate = await Assert.ThrowsAsync<StorageException>(() =>
                provider.PutAsync(key, second, new StoragePutOptions(StorageOverwritePolicy.Replace, checksum, content.Length), null, default));
            Assert.Equal(StorageFailureKind.AlreadyExists, duplicate.Kind);
        }
        var chosen = Provider(server, tls: tls, folder: "/", tenant: tenant, connection: connection);
        await chosen.EnsureDefaultFolderAsync(default);
        var chosenKey = new StorageObjectKey($"{tenant:N}/job/run/attempt/chosen.bak");
        using (var upload = new MemoryStream(content))
            await chosen.PutAsync(chosenKey, upload, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, content.Length), null, default);
        Assert.False(await provider.ExistsAsync(chosenKey, default));
        Assert.Equal(StorageVerificationStatus.Verified, (await chosen.VerifyAsync(chosenKey, new StorageVerificationExpectation(content.Length, checksum), default)).Status);

        Assert.True(await provider.DeleteAsync(key, default));
        Assert.False(await provider.ExistsAsync(key, default));
        Assert.False(await provider.DeleteAsync(key, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Folder_browser_lists_and_creates_folders_against_real_server(bool tls)
    {
        var certificate = tls ? TestContainers.CreateFtpCertificate() : null;
        await using var server = TestContainers.StartFtp(tls, certificate);
        var provider = (IFolderBrowser)Provider(server, tls: tls, folder: "/");
        var name = "folders-" + Guid.NewGuid().ToString("N")[..8];
        var created = await provider.CreateFolderAsync("/", name, default);
        Assert.Equal((name, "/" + name), (created.Name, created.Path));
        var listing = await provider.ListFoldersAsync("/", default);
        Assert.Equal(("/", "/"), (listing.LoginFolder, listing.CurrentFolder));
        Assert.Contains(listing.Entries, entry => entry.Name == name && entry.Path == "/" + name && entry.CanOpen);
        var duplicate = await Assert.ThrowsAsync<StorageException>(() => provider.CreateFolderAsync("/", name, default));
        Assert.Equal(StorageFailureKind.AlreadyExists, duplicate.Kind);
        var missing = await Assert.ThrowsAsync<StorageException>(() => provider.ListFoldersAsync("/missing-folder", default));
        Assert.Equal(StorageFailureKind.NotFound, missing.Kind);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/", "../escape", default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelled_upload_never_publishes_the_final_name(bool tls)
    {
        var certificate = tls ? TestContainers.CreateFtpCertificate() : null;
        await using var server = TestContainers.StartFtp(tls, certificate);
        var tenant = Guid.NewGuid();
        var provider = Provider(server, tls: tls, tenant: tenant, connection: Guid.NewGuid());
        await provider.EnsureDefaultFolderAsync(default);
        var key = new StorageObjectKey($"{tenant:N}/job/run/attempt/cancelled.bak");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? providerState = null;
        using var cancel = new CancellationTokenSource();
        using var stream = new PausingStream(RandomNumberGenerator.GetBytes(2 * 1024 * 1024), started, release);
        var upload = provider.PutAsync(key, stream, new StoragePutOptions(StorageOverwritePolicy.Fail)
        {
            RecordCheckpointAsync = (checkpoint, _) => { providerState = checkpoint.ProviderState; return Task.CompletedTask; }
        }, null, cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        cancel.Cancel();
        release.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload.WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.False(await provider.ExistsAsync(key, default));
        Assert.NotNull(providerState);
        await provider.AbortTransferAsync(key, providerState!, default);
        Assert.False(await provider.ExistsAsync(key, default));
    }

    [Fact]
    public async Task Ftps_accepts_only_the_confirmed_fingerprint_and_reports_untrusted_or_changed_certificates()
    {
        var first = TestContainers.CreateFtpCertificate();
        var firstServer = TestContainers.StartFtp(true, first);
        await using (firstServer)
        {
            var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/cert.bak");
            using (var content = new MemoryStream(RandomNumberGenerator.GetBytes(64 * 1024)))
                await Provider(firstServer, tls: true).PutAsync(key, content, new StoragePutOptions(StorageOverwritePolicy.Fail), null, default);
            var untrusted = await Assert.ThrowsAsync<StorageException>(() => Provider(firstServer, tls: true, fingerprint: "").ExistsAsync(key, default));
            Assert.Equal(StorageFailureKind.CertificateUntrusted, untrusted.Kind);
            var wrong = await Assert.ThrowsAsync<StorageException>(() => Provider(firstServer, tls: true, fingerprint: TestContainers.CreateFtpCertificate().Fingerprint).ExistsAsync(key, default));
            Assert.Equal(StorageFailureKind.CertificateMismatch, wrong.Kind);
        }
        var second = TestContainers.CreateFtpCertificate();
        var secondServer = TestContainers.StartFtp(true, second);
        await using (secondServer)
        {
            var changed = await Assert.ThrowsAsync<StorageException>(() =>
                Provider(secondServer, tls: true, fingerprint: first.Fingerprint).ExistsAsync(new StorageObjectKey("object.bak"), default));
            Assert.Equal(StorageFailureKind.CertificateMismatch, changed.Kind);
        }
    }

    [Fact]
    public async Task Ftps_against_a_server_without_tls_fails_instead_of_falling_back_to_plain()
    {
        await using var server = TestContainers.StartFtp(false);
        var provider = Provider(server, tls: true, fingerprint: TestContainers.CreateFtpCertificate().Fingerprint);
        var error = await Assert.ThrowsAsync<StorageException>(() =>
            provider.PutAsync(new StorageObjectKey("object.bak"), new MemoryStream([1, 2, 3]), new StoragePutOptions(StorageOverwritePolicy.Fail), null, default));
        Assert.Equal(StorageFailureKind.TlsNotOffered, error.Kind);
    }

    [Fact]
    public async Task Wrong_password_missing_folder_and_full_disk_fail_with_distinct_failures()
    {
        await using (var server = TestContainers.StartFtp(false))
        {
            var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
            var badPassword = await Assert.ThrowsAsync<StorageException>(() => Provider(server, password: "not-the-password").PutAsync(key,
                new MemoryStream([1, 2, 3]), new StoragePutOptions(StorageOverwritePolicy.Fail), null, default));
            Assert.Equal(StorageFailureKind.AuthenticationFailed, badPassword.Kind);
            Assert.DoesNotContain("not-the-password", badPassword.ToString(), StringComparison.Ordinal);

            var missingFolder = Provider(server, folder: "/missing");
            var missing = await Assert.ThrowsAsync<StorageException>(() => missingFolder.PutAsync(key, new MemoryStream([1, 2, 3]),
                new StoragePutOptions(StorageOverwritePolicy.Fail), null, default));
            Assert.Equal(StorageFailureKind.FolderNotFound, missing.Kind);
            Assert.Equal(StorageFailureKind.FolderNotFound, (await Assert.ThrowsAsync<StorageException>(() => missingFolder.EnsureDefaultFolderAsync(default))).Kind);
        }
        await using (var smallServer = TestContainers.StartFtp(false, small: true))
        {
            var small = Provider(smallServer);
            await small.EnsureDefaultFolderAsync(default);
            var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
            using var tooLarge = new MemoryStream(RandomNumberGenerator.GetBytes(2 * 1024 * 1024));
            var full = await Assert.ThrowsAsync<StorageException>(() =>
                small.PutAsync(key, tooLarge, new StoragePutOptions(StorageOverwritePolicy.Fail), null, default));
            Assert.Equal(StorageFailureKind.InsufficientSpace, full.Kind);
            Assert.False(await small.ExistsAsync(key, default));
        }
    }

    [Fact]
    public async Task Server_requiring_tls_session_reuse_refuses_an_ip_host_with_its_own_failure()
    {
        var certificate = TestContainers.CreateFtpCertificate();
        await using var server = TestContainers.StartFtp(true, certificate, requireSessionReuse: true);
        var provider = Provider(server, tls: true);
        await provider.EnsureDefaultFolderAsync(default);
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
        var error = await Assert.ThrowsAsync<StorageException>(() =>
            provider.PutAsync(key, new MemoryStream(RandomNumberGenerator.GetBytes(64 * 1024)), new StoragePutOptions(StorageOverwritePolicy.Fail), null, default));
        Assert.Equal(StorageFailureKind.TlsSessionReuseRequired, error.Kind);
    }

    [Fact]
    public async Task Server_requiring_tls_session_reuse_accepts_an_upload_when_the_host_is_a_host_name()
    {
        var certificate = TestContainers.CreateFtpCertificate();
        await using var server = TestContainers.StartFtp(true, certificate, requireSessionReuse: true, publish: true);
        Assert.False(IPAddress.TryParse(server.Host, out _));
        var provider = Provider(server, tls: true);
        await provider.EnsureDefaultFolderAsync(default);
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
        var content = RandomNumberGenerator.GetBytes(64 * 1024);
        using (var upload = new MemoryStream(content))
            await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail), null, default);
        Assert.True(await provider.ExistsAsync(key, default));
    }

    [Fact]
    public async Task Permission_denied_never_counts_as_missing_or_deleted()
    {
        await using var server = TestContainers.StartFtp(false);
        var tenant = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var provider = Provider(server, tenant: tenant, connection: connection);
        await provider.EnsureDefaultFolderAsync(default);
        var options = Options(server, tenant: tenant, connection: connection);
        var root = $"/home/vsftpd/{server.User}";
        var baseFolder = root + options.EffectiveFolder;
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
        var content = RandomNumberGenerator.GetBytes(64 * 1024);
        var checksum = ContentChecksum.Sha256(SHA256.HashData(content));
        using (var upload = new MemoryStream(content))
            await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail), null, default);
        var filePath = ContainerPath(server, options, key);
        var attemptFolder = filePath[..filePath.LastIndexOf('/')];
        try
        {
            await ChmodAsync(server, "000", filePath);
            var open = await Assert.ThrowsAsync<StorageException>(() => provider.OpenReadAsync(key, default));
            Assert.Equal(StorageFailureKind.AccessDenied, open.Kind);
            var verifyError = await Record.ExceptionAsync(async () =>
            {
                var result = await provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), default);
                Assert.NotEqual(StorageVerificationStatus.Missing, result.Status);
            });
            if (verifyError is not null) Assert.Equal(StorageFailureKind.AccessDenied, Assert.IsType<StorageException>(verifyError).Kind);
            var existsError = await Record.ExceptionAsync(async () => Assert.True(await provider.ExistsAsync(key, default)));
            if (existsError is not null) Assert.Equal(StorageFailureKind.AccessDenied, Assert.IsType<StorageException>(existsError).Kind);

            await ChmodAsync(server, "644", filePath);
            var lockedFolder = $"{baseFolder}/locked";
            await ExecAsync(server, "mkdir", "-p", lockedFolder);
            await ChmodAsync(server, "000", lockedFolder);
            var locked = Provider(server, folder: "/backup-platform/locked", tenant: tenant, connection: connection);
            await AssertDeniedAsync(() => locked.ExistsAsync(key, default));
            await AssertDeniedAsync(() => locked.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), default));
            await AssertDeniedAsync(() => locked.DeleteAsync(key, default));
            await ChmodAsync(server, "755", lockedFolder);

            await ChmodAsync(server, "000", baseFolder);
            await AssertDeniedAsync(() => provider.ExistsAsync(key, default));
            await AssertDeniedAsync(() => provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), default));
            await AssertDeniedAsync(() => provider.DeleteAsync(key, default));
            await ChmodAsync(server, "755", baseFolder);

            await ChmodAsync(server, "555", attemptFolder);
            await AssertDeniedAsync(() => provider.DeleteAsync(key, default));
            await ChmodAsync(server, "755", attemptFolder);
            Assert.True(await provider.ExistsAsync(key, default));
        }
        finally
        {
            await server.Container.ExecAsync(["sh", "-c", $"chmod 755 '{baseFolder}' 2>/dev/null; chmod 644 '{filePath}' 2>/dev/null || true"]);
        }
    }

    [Fact]
    public async Task Size_and_list_refused_with_enterable_folder_reports_access_denied_not_absent()
    {
        await using var server = TestContainers.StartFtp(false, deniedCommands: "SIZE,LIST");
        var tenant = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var provider = Provider(server, tenant: tenant, connection: connection);
        var options = Options(server, tenant: tenant, connection: connection);
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
        var filePath = ContainerPath(server, options, key);
        await CreateContainerFileAsync(server, filePath);
        await AssertDeniedAsync(() => provider.ExistsAsync(key, default));
        await AssertDeniedAsync(() => provider.DeleteAsync(key, default));
        Assert.Equal("backup", (await ExecStdoutAsync(server, "cat", filePath)).Trim());
    }

    [Fact]
    public async Task Run_folder_that_cannot_be_listed_reports_access_denied_not_absent()
    {
        await using var server = TestContainers.StartFtp(false, deniedCommands: "SIZE");
        var tenant = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var provider = Provider(server, tenant: tenant, connection: connection);
        var options = Options(server, tenant: tenant, connection: connection);
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
        var filePath = ContainerPath(server, options, key);
        await CreateContainerFileAsync(server, filePath);
        var runFolder = filePath[..filePath.LastIndexOf('/')];
        await ChmodAsync(server, "0333", runFolder);
        try
        {
            await AssertDeniedAsync(() => provider.ExistsAsync(key, default));
            await AssertDeniedAsync(() => provider.DeleteAsync(key, default));
        }
        finally
        {
            await ChmodAsync(server, "755", runFolder);
        }
    }

    [Fact]
    public async Task Account_without_list_on_root_can_create_default_folder_upload_find_and_delete()
    {
        await using var server = TestContainers.StartFtp(false);
        var root = $"/home/vsftpd/{server.User}";
        await ChmodAsync(server, "0333", root);
        try
        {
            var provider = Provider(server);
            var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
            var content = RandomNumberGenerator.GetBytes(64 * 1024);
            var checksum = ContentChecksum.Sha256(SHA256.HashData(content));
            using (var upload = new MemoryStream(content))
                await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, content.Length), null, default);
            Assert.True(await provider.ExistsAsync(key, default));
            Assert.True(await provider.DeleteAsync(key, default));
            Assert.False(await provider.ExistsAsync(key, default));
        }
        finally
        {
            await ChmodAsync(server, "755", root);
        }
    }

    [Fact]
    public async Task Account_without_list_above_configured_folder_can_upload_find_and_delete()
    {
        await using var server = TestContainers.StartFtp(false);
        var root = $"/home/vsftpd/{server.User}";
        await ExecAsync(server, "sh", "-c",
            $"mkdir -p '{root}/data/backups' && chown -R ftp:ftp '{root}/data' && chmod 755 '{root}/data/backups' && chmod 0333 '{root}/data' && chmod 0333 '{root}'");
        try
        {
            var provider = Provider(server, folder: "/data/backups");
            var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
            var content = RandomNumberGenerator.GetBytes(32 * 1024);
            using (var upload = new MemoryStream(content))
                await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail), null, default);
            Assert.True(await provider.ExistsAsync(key, default));
            Assert.True(await provider.DeleteAsync(key, default));
            Assert.False(await provider.ExistsAsync(key, default));
        }
        finally
        {
            await ChmodAsync(server, "755", root);
        }
    }

    [Fact]
    public async Task Delete_that_leaves_an_empty_folder_counts_as_deleted()
    {
        await using var server = TestContainers.StartFtp(false);
        var tenant = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var provider = Provider(server, tenant: tenant, connection: connection);
        var options = Options(server, tenant: tenant, connection: connection);
        var key = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/attempt/backup.bak");
        var content = RandomNumberGenerator.GetBytes(32 * 1024);
        using (var upload = new MemoryStream(content))
            await provider.PutAsync(key, upload, new StoragePutOptions(StorageOverwritePolicy.Fail), null, default);
        Assert.True(await provider.DeleteAsync(key, default));
        Assert.False(await provider.ExistsAsync(key, default));
        var folder = "/" + string.Join('/', options.Prefix.Concat(key.Segments.Take(key.Segments.Count - 1)));
        var listing = await ((IFolderBrowser)provider).ListFoldersAsync(folder, default);
        Assert.Empty(listing.Entries);
    }

    private static async Task CreateContainerFileAsync(FtpServer server, string path, string content = "backup")
    {
        var folder = path[..path.LastIndexOf('/')];
        await ExecAsync(server, "sh", "-c",
            $"mkdir -p '{folder}' && printf '%s' '{content}' > '{path}' && chown -R ftp:ftp '{folder}' && chmod 755 '{folder}' && chmod 644 '{path}'");
    }

    private static async Task<string> ExecStdoutAsync(FtpServer server, params string[] command)
    {
        var result = await server.Container.ExecAsync(command);
        Assert.True(result.ExitCode == 0, result.Stderr);
        return result.Stdout;
    }

    private static string ContainerPath(FtpServer server, FtpStorageOptions options, StorageObjectKey key) =>
        $"/home/vsftpd/{server.User}/{string.Join('/', options.Prefix.Concat(key.Segments))}";

    private static async Task ChmodAsync(FtpServer server, string mode, string path)
    {
        var result = await server.Container.ExecAsync(["chmod", mode, path]);
        Assert.True(result.ExitCode == 0, result.Stderr);
    }

    private static async Task ExecAsync(FtpServer server, params string[] command)
    {
        var result = await server.Container.ExecAsync(command);
        Assert.True(result.ExitCode == 0, result.Stderr);
    }

    private static async Task AssertDeniedAsync<T>(Func<Task<T>> operation)
    {
        var error = await Assert.ThrowsAsync<StorageException>(operation);
        Assert.Equal(StorageFailureKind.AccessDenied, error.Kind);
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

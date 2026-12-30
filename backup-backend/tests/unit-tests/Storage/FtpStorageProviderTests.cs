using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Ftp;
using FluentFTP.Exceptions;

namespace BackupPlatform.UnitTests.Storage;

public sealed class FtpStorageProviderTests
{
    private static readonly string Fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData([1, 2, 3, 4, 5])).TrimEnd('=');

    private static FtpStorageOptions Options(string? username = "ftpuser", string? folder = null, string encryption = FtpEncryptionModes.Ftps,
        string? fingerprint = null, IReadOnlyList<string>? scope = null) =>
        new("ftp.example.internal", 21, username ?? string.Empty, folder, encryption, fingerprint, Guid.NewGuid(), Guid.NewGuid(), scope);

    [Theory]
    [InlineData("bad\nname")]
    [InlineData("bad\rname")]
    [InlineData("bad\0name")]
    public void Validate_Rejects_LineBreaksInUserName(string username) =>
        Assert.Equal(StorageFailureKind.InvalidConfiguration, Assert.Throws<StorageException>(() => Options(username: username).Validate()).Kind);

    [Theory]
    [InlineData("/bad\nfolder")]
    [InlineData("/bad\0folder")]
    [InlineData("relative")]
    [InlineData("/bad/../escape")]
    public void Validate_Rejects_UnsafeFolders(string folder) =>
        Assert.Equal(StorageFailureKind.InvalidConfiguration, Assert.Throws<StorageException>(() => Options(folder: folder).Validate()).Kind);

    [Fact]
    public void Validate_NormalizesDefaultFolderAndRejectsInvalidEncryptionAndFingerprint()
    {
        Assert.Equal("/backup-platform", Options().Validate().EffectiveFolder);
        Assert.Equal(StorageFailureKind.InvalidConfiguration, Assert.Throws<StorageException>(() => Options(encryption: "sslv3").Validate()).Kind);
        Assert.Equal(StorageFailureKind.InvalidConfiguration, Assert.Throws<StorageException>(() => Options(fingerprint: "not-base64!").Validate()).Kind);
        Assert.Equal(StorageFailureKind.InvalidConfiguration, Assert.Throws<StorageException>(() => Options(scope: ["../escape"]).Validate()).Kind);
        Assert.Equal(Fingerprint, Options(fingerprint: Fingerprint).Validate().CertificateFingerprint);
    }

    [Theory]
    [InlineData("bad\nuser")]
    [InlineData("bad\0user")]
    public void ConnectionRules_Reject_LineBreaksInUserName(string username)
    {
        var values = new Dictionary<string, string> { ["host"] = "ftp.example.internal", ["username"] = username, ["encryption"] = "ftps" };
        var error = Assert.Throws<InvalidStorageConnectionException>(() => StorageConnectionService.ValidateConfiguration(BuiltInStorageProviders.Ftp, values));
        Assert.Equal("configuration.username", error.Field);
    }

    [Theory]
    [InlineData("/nested\nfolder")]
    [InlineData("relative")]
    [InlineData("/bad/../escape")]
    public void ConnectionRules_Reject_UnsafeFolders(string folder)
    {
        var values = new Dictionary<string, string> { ["host"] = "ftp.example.internal", ["username"] = "ftpuser", ["encryption"] = "ftps", ["folder"] = folder };
        var error = Assert.Throws<InvalidStorageConnectionException>(() => StorageConnectionService.ValidateConfiguration(BuiltInStorageProviders.Ftp, values));
        Assert.Equal("configuration.folder", error.Field);
    }

    [Fact]
    public void ConnectionRules_DefaultPortNormalizeFolderAndFingerprint()
    {
        var values = new Dictionary<string, string>
        {
            ["host"] = "ftp.example.internal", ["username"] = "ftpuser", ["encryption"] = "ftps", ["folder"] = "/backups/",
            ["certificateFingerprint"] = Fingerprint + "="
        };
        var validated = StorageConnectionService.ValidateConfiguration(BuiltInStorageProviders.Ftp, values);
        Assert.Equal("21", validated["port"]);
        Assert.Equal("/backups", validated["folder"]);
        Assert.Equal(Fingerprint, validated["certificateFingerprint"]);
    }

    [Fact]
    public void ConnectionRules_Reject_FingerprintWithPlainFtpAndBadFingerprint()
    {
        var withPrint = new Dictionary<string, string> { ["host"] = "ftp.example.internal", ["username"] = "ftpuser", ["encryption"] = "none", ["certificateFingerprint"] = Fingerprint };
        Assert.Equal("configuration.certificateFingerprint", Assert.Throws<InvalidStorageConnectionException>(() => StorageConnectionService.ValidateConfiguration(BuiltInStorageProviders.Ftp, withPrint)).Field);
        var badPrint = new Dictionary<string, string> { ["host"] = "ftp.example.internal", ["username"] = "ftpuser", ["encryption"] = "ftps", ["certificateFingerprint"] = "SHA256:abc" };
        Assert.Equal("configuration.certificateFingerprint", Assert.Throws<InvalidStorageConnectionException>(() => StorageConnectionService.ValidateConfiguration(BuiltInStorageProviders.Ftp, badPrint)).Field);
    }

    [Theory]
    [InlineData("bad\npassword")]
    [InlineData("bad\0password")]
    public async Task Provider_Rejects_LineBreaksInPassword(string password)
    {
        var provider = new FtpStorageProvider(new FtpStorageOptions("127.0.0.1", 21, "ftpuser", null, FtpEncryptionModes.None, null, Guid.NewGuid(), Guid.NewGuid()),
            _ => ValueTask.FromResult(new FtpCredential(password)), new FtpNetworkOptions(["127.0.0.0/8"]));
        var error = await Assert.ThrowsAsync<StorageException>(() => provider.ExistsAsync(new StorageObjectKey("object.bak"), default));
        Assert.Equal(StorageFailureKind.AuthenticationFailed, error.Kind);
        Assert.DoesNotContain(password, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Provider_Rejects_InvalidKeyAndForeignScopeWithoutConnecting()
    {
        var provider = new FtpStorageProvider(Options(scope: ["job", "run"]), _ => ValueTask.FromResult(new FtpCredential("secret")),
            new FtpNetworkOptions(["127.0.0.0/8"]));
        Assert.Throws<ArgumentException>(() => new StorageObjectKey("job/run/bad\nname"));
        var foreign = await Assert.ThrowsAsync<StorageException>(() => provider.ExistsAsync(new StorageObjectKey("other/run/object.bak"), default));
        Assert.Equal(StorageFailureKind.AccessDenied, foreign.Kind);
    }

    [Fact]
    public async Task Provider_Rejects_PrivateHostWhenAllowlistIsEmpty()
    {
        var provider = new FtpStorageProvider(new FtpStorageOptions("127.0.0.1", 21, "ftpuser", null, FtpEncryptionModes.None, null, Guid.NewGuid(), Guid.NewGuid()),
            _ => ValueTask.FromResult(new FtpCredential("secret")), new FtpNetworkOptions());
        var error = await Assert.ThrowsAsync<StorageException>(() => provider.ExistsAsync(new StorageObjectKey("object.bak"), default));
        Assert.Equal(StorageFailureKind.NetworkDenied, error.Kind);
    }

    [Fact]
    public async Task Readback_reports_expected_length_after_each_block_and_keeps_a_short_guard_alive()
    {
        var content = RandomNumberGenerator.GetBytes(4 * 64 * 1024);
        using var guard = new CancellationTokenSource();
        var reports = new List<long>();
        void Touch(long value)
        {
            reports.Add(value);
            guard.CancelAfter(TimeSpan.FromMilliseconds(150));
        }
        Touch(0);
        using var slow = new SlowReadStream(content, TimeSpan.FromMilliseconds(100));
        var (length, checksum) = await FtpStorageProvider.HashStreamAsync(slow, guard.Token,
            new CallbackProgress(Touch), content.Length);
        Assert.False(guard.IsCancellationRequested);
        Assert.Equal(content.Length, length);
        Assert.Equal(ContentChecksum.Sha256(SHA256.HashData(content)), checksum);
        Assert.Equal(new long[] { content.Length, content.Length, content.Length, content.Length }, reports.Skip(1));
    }

    [Fact]
    public void ExceptionMapper_ProducesDistinctFailureKinds()
    {
        Assert.Equal(StorageFailureKind.TlsNotOffered, FtpExceptionMapper.Map(new FtpSecurityNotAvailableException("AUTH TLS command failed.")).Kind);
        Assert.Equal(StorageFailureKind.AuthenticationFailed, FtpExceptionMapper.Map(new FtpAuthenticationException("530", "Login incorrect.")).Kind);
        Assert.Equal(StorageFailureKind.InsufficientSpace, FtpExceptionMapper.Map(new FtpCommandException("552", "Disk full.")).Kind);
        Assert.Equal(StorageFailureKind.AccessDenied, FtpExceptionMapper.Map(new FtpCommandException("550", "Permission denied.")).Kind);
        Assert.Equal(StorageFailureKind.AccessDenied, FtpExceptionMapper.Map(new FtpCommandException("550", "Failed to open file.")).Kind);
        Assert.Equal(StorageFailureKind.AccessDenied, FtpExceptionMapper.Map(new FtpCommandException("553", "Could not create file.")).Kind);
        Assert.Equal(StorageFailureKind.AccessDenied, FtpExceptionMapper.Map(new FtpCommandException("450", "Busy.")).Kind);
        Assert.Equal(StorageFailureKind.NotFound, FtpExceptionMapper.Map(new FtpCommandException("550", "File does not exist.")).Kind);
        Assert.Equal(StorageFailureKind.NotFound, FtpExceptionMapper.Map(new FtpCommandException("550", "No such file or directory.")).Kind);
        Assert.Equal(StorageFailureKind.NotFound, FtpExceptionMapper.Map(new FtpCommandException("450", "File not found.")).Kind);
        Assert.Equal(StorageFailureKind.AlreadyExists, FtpExceptionMapper.Map(new FtpCommandException("550", "File already exists.")).Kind);
        Assert.Equal(StorageFailureKind.TlsSessionReuseRequired, FtpExceptionMapper.Map(new FtpCommandException("522", "SSL connection failed: session reuse required")).Kind);
        Assert.Equal(StorageFailureKind.TlsSessionReuseRequired, FtpExceptionMapper.Map(new IOException("session reuse required")).Kind);
        Assert.Equal(StorageFailureKind.NetworkUnavailable, FtpExceptionMapper.Map(new SocketException((int)SocketError.ConnectionRefused)).Kind);
        Assert.Equal(StorageFailureKind.Timeout, FtpExceptionMapper.Map(new TimeoutException("Timed out.")).Kind);
        var certificate = new StorageException(StorageFailureKind.CertificateMismatch, "changed");
        Assert.Same(certificate, FtpExceptionMapper.Map(new AuthenticationException("handshake failed"), certificate));
    }

    private sealed class CallbackProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    private sealed class SlowReadStream(byte[] content, TimeSpan delay) : Stream
    {
        private int _offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => content.Length;
        public override long Position { get => _offset; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(delay, cancellationToken);
            var count = Math.Min(buffer.Length, content.Length - _offset);
            content.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

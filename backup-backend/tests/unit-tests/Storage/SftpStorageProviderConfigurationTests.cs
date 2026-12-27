using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Sftp;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;
using Xunit;

namespace BackupPlatform.UnitTests.Storage;

public sealed class SftpStorageProviderConfigurationTests
{
    private static readonly string ValidFingerprint = Convert.ToBase64String(SHA256.HashData([1, 2, 3, 4, 5]));

    [Theory]
    [InlineData("", 22, "password", "/backups", false)]
    [InlineData("sftp.example.internal", 0, "password", "/backups", false)]
    [InlineData("sftp.example.internal", 22, "oauth", "/backups", false)]
    [InlineData("sftp.example.internal", 22, "password", "backups", false)]
    [InlineData("sftp.example.internal", 22, "password", "/backups/../escaped", false)]
    [InlineData("sftp.example.internal", 22, "password", "/backups//sub", false)]
    [InlineData("sftp.example.internal", 22, "password", "/backups", true)]
    public void Validate_Rejects_InvalidOptions(string host, int port, string authType, string path, bool badFingerprint)
    {
        var fingerprint = badFingerprint ? "not-base64!" : ValidFingerprint;
        var options = new SftpStorageOptions(host, port, "backupuser", authType, path, fingerprint, Guid.NewGuid(), Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => SftpConfiguration.Validate(options));
    }

    [Fact]
    public void Validate_Rejects_WrongLengthHostKeyFingerprint()
    {
        var wrongLength = new SftpStorageOptions("sftp.example.internal", 22, "backupuser", "password", "/backups", Convert.ToBase64String([1, 2, 3]), Guid.NewGuid(), Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => SftpConfiguration.Validate(wrongLength));
    }

    [Fact]
    public void Validate_Accepts_StandardSha256Fingerprint()
    {
        var options = new SftpStorageOptions("sftp.example.internal", 2222, "backupuser", "private-key", "/data/storage", "SHA256:" + ValidFingerprint, Guid.NewGuid(), Guid.NewGuid());
        SftpConfiguration.Validate(options);
        Assert.Equal(ValidFingerprint, SftpConfiguration.NormalizeHostKeyFingerprint(options.HostKeyFingerprint));
    }
    [Fact]
    public void Empty_RemoteBaseDirectory_Resolves_To_BackupPlatform_Below_LoginFolder()
    {
        var options = new SftpStorageOptions("sftp.example.internal", 22, "backupuser", "password", "", "SHA256:" + ValidFingerprint, Guid.NewGuid(), Guid.NewGuid());
        SftpConfiguration.Validate(options);
        Assert.Equal("/home/ali/backup-platform", SftpConfiguration.ResolveRemoteBaseDirectory(options.RemoteBaseDirectory, "/home/ali"));
        Assert.Equal("/backup-platform", SftpConfiguration.ResolveRemoteBaseDirectory(null, "/"));
        Assert.Equal("/volume1/yedekler", SftpConfiguration.ResolveRemoteBaseDirectory("/volume1/yedekler", "/home/ali"));
    }

    [Theory]
    [InlineData(null, "/home/ali/backup-platform")]
    [InlineData("/volume1/Yedekler 2026", "/volume1/Yedekler 2026")]
    public void Backups_are_written_below_the_shown_folder_and_backup_platform_appears_once(string? configured, string shown)
    {
        var resolver = new SftpPathResolver(new SftpStorageOptions("sftp.example.internal", 22, "backupuser", "password", "", "SHA256:" + ValidFingerprint, Guid.NewGuid(), Guid.NewGuid()));
        var resolvedBase = SftpConfiguration.ResolveRemoteBaseDirectory(configured, "/home/ali");
        resolver.SetRemoteBaseDirectory(resolvedBase);
        Assert.Equal(shown, resolvedBase);
        Assert.StartsWith(shown + "/tenants/", resolver.ConnectionRoot, StringComparison.Ordinal);
        Assert.Equal(configured is null ? 1 : 0, resolver.ConnectionRoot.Split('/').Count(segment => segment == "backup-platform"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative")]
    [InlineData("/a/../b")]
    [InlineData("/a/./b")]
    [InlineData("/a//b")]
    [InlineData("/a/\u0001b")]
    public void NormalizeFolderPath_Rejects_UnsafePaths(string path) =>
        Assert.Throws<ArgumentException>(() => SftpConfiguration.NormalizeFolderPath(path));

    [Theory]
    [InlineData("/Yedekler 2026/İş arşivi./a\\b ")]
    [InlineData("/ spaced / folder ")]
    public void Paths_Preserve_OrdinaryNames(string path)
    {
        Assert.Equal(path, SftpConfiguration.NormalizeFolderPath(path));
        Assert.Equal(path, SftpConfiguration.NormalizeRemoteBaseDirectory(path));
        Assert.Equal(path, SftpConfiguration.ResolveRemoteBaseDirectory(path, "/home/ali"));
    }

    [Theory]
    [InlineData("/a//b")]
    [InlineData("/a/./b")]
    [InlineData("/a/../b")]
    [InlineData("/a/\u0001b")]
    public void ValidateRemoteBaseDirectory_Rejects_UnsafePaths(string path) =>
        Assert.Throws<ArgumentException>(() => SftpConfiguration.ValidateRemoteBaseDirectory(path));


    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::1")]
    [InlineData("10.1.2.3")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("::ffff:172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("::ffff:100.64.0.1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    public void NetworkValidator_Rejects_PrivateAndRestrictedIps_DirectAndMapped_WhenNotAllowed(string ipString)
    {
        var ip = IPAddress.Parse(ipString);
        var ex = Assert.Throws<StorageException>(() => SftpNetworkValidator.AssertIpPermitted(ip, []));
        Assert.Equal(StorageFailureKind.NetworkDenied, ex.Kind);
    }

    [Theory]
    [InlineData("::")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("2002:7f00:1::")]
    [InlineData("2001:db8::1")]
    [InlineData("192.0.2.1")]
    [InlineData("203.0.113.9")]
    public void NetworkValidator_Rejects_EmbeddedUnspecifiedAndDocumentationAddresses(string ipString)
    {
        var ex = Assert.Throws<StorageException>(() => SftpNetworkValidator.AssertIpPermitted(IPAddress.Parse(ipString), []));
        Assert.Equal(StorageFailureKind.NetworkDenied, ex.Kind);
    }

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("::ffff:93.184.216.34")]
    [InlineData("2606:4700:4700::1111")]
    public void NetworkValidator_Allows_PublicIps_DirectAndMapped(string ipString)
    {
        var ip = IPAddress.Parse(ipString);
        SftpNetworkValidator.AssertIpPermitted(ip, []);
    }

    [Theory]
    [InlineData("10.1.2.3", "10.0.0.0/8")]
    [InlineData("::ffff:10.1.2.3", "10.0.0.0/8")]
    [InlineData("10.1.2.3", "::ffff:10.0.0.0/104")]
    [InlineData("::ffff:10.1.2.3", "::ffff:10.0.0.0/104")]
    [InlineData("192.168.1.50", "192.168.0.0/16")]
    [InlineData("::ffff:192.168.1.50", "192.168.0.0/16")]
    [InlineData("fd00::1", "fd00::/8")]
    public void NetworkValidator_Allows_RestrictedIps_WhenExplicitlyAllowedInCidr(string ipString, string cidr)
    {
        var ip = IPAddress.Parse(ipString);
        SftpNetworkValidator.AssertIpPermitted(ip, [cidr]);
    }

    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("10.4.5.6")]
    [InlineData("172.20.0.9")]
    [InlineData("100.80.80.81")]
    [InlineData("fd12:3456::1")]
    public void AgentDefaultPrivateNetworks_PermitCustomerLan(string address) =>
        SftpNetworkValidator.AssertIpPermitted(IPAddress.Parse(address), [.. SftpNetworkOptions.AgentDefaultPrivateNetworks]);

    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("224.0.0.1")]
    [InlineData("fe80::1")]
    public void AgentDefaultPrivateNetworks_StillDenyMetadataAndMulticast(string address)
    {
        var ex = Assert.Throws<StorageException>(() =>
            SftpNetworkValidator.AssertIpPermitted(IPAddress.Parse(address), [.. SftpNetworkOptions.AgentDefaultPrivateNetworks]));
        Assert.Equal(StorageFailureKind.NetworkDenied, ex.Kind);
    }

    [Fact]
    public async Task ResolveAndPinAsync_NormalizesAndPins_DirectAndMappedHosts()
    {
        var allowedNetwork = new SftpNetworkOptions { AllowedPrivateNetworks = ["10.0.0.0/8"] };
        var restrictedNetwork = new SftpNetworkOptions { AllowedPrivateNetworks = [] };

        var mappedPermitted = await SftpNetworkValidator.ResolveAndPinAsync("::ffff:10.1.2.3", allowedNetwork, CancellationToken.None);
        Assert.Equal(IPAddress.Parse("10.1.2.3"), mappedPermitted);

        var directPermitted = await SftpNetworkValidator.ResolveAndPinAsync("10.1.2.3", allowedNetwork, CancellationToken.None);
        Assert.Equal(IPAddress.Parse("10.1.2.3"), directPermitted);

        var ex = await Assert.ThrowsAsync<StorageException>(() =>
            SftpNetworkValidator.ResolveAndPinAsync("::ffff:10.1.2.3", restrictedNetwork, CancellationToken.None));
        Assert.Equal(StorageFailureKind.NetworkDenied, ex.Kind);

        var publicMapped = await SftpNetworkValidator.ResolveAndPinAsync("::ffff:93.184.216.34", restrictedNetwork, CancellationToken.None);
        Assert.Equal(IPAddress.Parse("93.184.216.34"), publicMapped);

        var publicBracketed = await SftpNetworkValidator.ResolveAndPinAsync("[::ffff:93.184.216.34]", restrictedNetwork, CancellationToken.None);
        Assert.Equal(IPAddress.Parse("93.184.216.34"), publicBracketed);
    }
    [Fact]
    public void PathResolver_Enforces_TenantScope()
    {
        var tenantId = Guid.NewGuid();
        var options = new SftpStorageOptions("sftp.example.internal", 22, "user", "password", "/base", ValidFingerprint, tenantId, Guid.NewGuid());
        var resolver = new SftpPathResolver(options);

        var attemptKey = new StorageObjectKey($"{tenantId:N}/job1/run1/attempt1/test.bak");
        var resolved = resolver.ResolveCheckedRemotePath(attemptKey);
        Assert.Equal($"/base/tenants/{tenantId:N}/connections/{options.ConnectionId:N}/{tenantId:N}/job1/run1/attempt1/test.bak", resolved);

        var probeKey = new StorageObjectKey($"tenants/{tenantId:N}/connection-tests/{Guid.NewGuid():N}.probe");
        var probeResolved = resolver.ResolveCheckedRemotePath(probeKey);
        Assert.Equal($"/base/tenants/{tenantId:N}/connections/{options.ConnectionId:N}/{probeKey.Value}", probeResolved);

        var foreignKey = new StorageObjectKey($"{Guid.NewGuid():N}/job/run/att/test.bak");
        var ex = Assert.Throws<StorageException>(() => resolver.ResolveCheckedRemotePath(foreignKey));
        Assert.Equal(StorageFailureKind.AccessDenied, ex.Kind);

        resolver.SetRemoteBaseDirectory("/home/ali/backup-platform");
        Assert.Equal($"/home/ali/backup-platform/tenants/{tenantId:N}/connections/{options.ConnectionId:N}", resolver.ConnectionRoot);
        var otherConnection = new SftpPathResolver(options with { ConnectionId = Guid.NewGuid() });
        Assert.NotEqual(new SftpPathResolver(options).ConnectionRoot, otherConnection.ConnectionRoot);
    }

    [Fact]
    public void ExceptionMapper_Preserves_DeletionFailureClasses()
    {
        (Exception Exception, StorageFailureKind Kind)[] cases =
        [
            (new SftpPathNotFoundException("Missing"), StorageFailureKind.NotFound),
            (new SftpPermissionDeniedException("Denied"), StorageFailureKind.AccessDenied),
            (new SshAuthenticationException("Rejected"), StorageFailureKind.AuthenticationFailed),
            (new SshConnectionException("Disconnected", DisconnectReason.ConnectionLost), StorageFailureKind.NetworkUnavailable),
            (new SshConnectionException("Denied", DisconnectReason.HostNotAllowedToConnect), StorageFailureKind.AccessDenied),
            (new SocketException((int)SocketError.ConnectionRefused), StorageFailureKind.NetworkUnavailable),
            (new SocketException((int)SocketError.TimedOut), StorageFailureKind.Timeout),
            (new SshOperationTimeoutException("Timed out"), StorageFailureKind.Timeout),
            (new SshException("Failure"), StorageFailureKind.Io)
        ];

        foreach (var (exception, kind) in cases)
        {
            var mapped = SftpExceptionMapper.Map(exception);
            Assert.Equal(kind, mapped.Kind);
            Assert.Same(exception, mapped.InnerException);
        }
    }
}

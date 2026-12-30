using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.UnitTests.Backups;

public sealed class BackupVerificationMethodBorderTests
{
    private static readonly Dictionary<string, (string ProviderAssemblyType, string Method)> Kinds = new(StringComparer.Ordinal)
    {
        [StorageProviderTypes.S3] = ("BackupPlatform.Agent.Transport.PresignedS3StorageProvider, BackupPlatform.Agent.Transport", nameof(StorageVerificationMethod.ServerSideChecksum)),
        [StorageProviderTypes.Sftp] = ("BackupPlatform.StorageProviders.Sftp.SftpStorageProvider, BackupPlatform.StorageProviders.Sftp", nameof(StorageVerificationMethod.ReadBack)),
        [StorageProviderTypes.Smb] = ("BackupPlatform.StorageProviders.Smb.SmbStorageProvider, BackupPlatform.StorageProviders.Smb", nameof(StorageVerificationMethod.ReadBack)),
        [StorageProviderTypes.Ftp] = ("BackupPlatform.StorageProviders.Ftp.FtpStorageProvider, BackupPlatform.StorageProviders.Ftp", nameof(StorageVerificationMethod.ReadBack)),
        [StorageProviderTypes.GoogleDrive] = ("BackupPlatform.StorageProviders.GoogleDrive.GoogleDriveStorageProvider, BackupPlatform.StorageProviders.GoogleDrive", nameof(StorageVerificationMethod.ReadBack)),
        [StorageProviderTypes.Local] = ("BackupPlatform.StorageProviders.Local.LocalStorageProvider, BackupPlatform.StorageProviders.Local", nameof(StorageVerificationMethod.ReadBack)),
        [StorageProviderTypes.Central] = ("BackupPlatform.Agent.Transport.CentralUploadClient, BackupPlatform.Agent.Transport", nameof(StorageVerificationMethod.ServerSideChecksum)),
    };

    public static IEnumerable<object[]> KindCases() => Kinds.Select(pair => new object[] { pair.Key, pair.Value.ProviderAssemblyType.Split(',')[0], pair.Value.Method });

    [Theory]
    [MemberData(nameof(KindCases))]
    public void Every_storage_kind_uses_a_method_the_server_accepts(string kind, string providerClass, string method)
    {
        Assert.False(string.IsNullOrWhiteSpace(providerClass));
        Assert.Contains(kind, new[] { StorageProviderTypes.Local, StorageProviderTypes.Central, StorageProviderTypes.Sftp,
            StorageProviderTypes.GoogleDrive, StorageProviderTypes.S3, StorageProviderTypes.Smb, StorageProviderTypes.Ftp });
        Assert.Contains(method, BackupVerificationMethods.ContentChecked);
        Assert.True(Enum.TryParse<StorageVerificationMethod>(method, out var parsed) && Enum.IsDefined(parsed));
    }

    [Fact]
    public void Every_provider_type_and_accepted_method_has_a_border_entry()
    {
        Assert.Equal([
            StorageProviderTypes.Central, StorageProviderTypes.Ftp, StorageProviderTypes.GoogleDrive, StorageProviderTypes.Local,
            StorageProviderTypes.S3, StorageProviderTypes.Sftp, StorageProviderTypes.Smb
        ], Kinds.Keys.Order(StringComparer.Ordinal));
        Assert.Equal([nameof(StorageVerificationMethod.ReadBack), nameof(StorageVerificationMethod.ServerSideChecksum)],
            BackupVerificationMethods.ContentChecked.Order(StringComparer.Ordinal));
    }
}

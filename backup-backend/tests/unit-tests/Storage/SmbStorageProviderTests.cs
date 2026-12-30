using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Smb;
using SMBLibrary;
using Xunit;

namespace BackupPlatform.UnitTests.Storage;

public sealed class SmbStorageProviderTests
{
    [Theory]
    [InlineData("host/share", "backup")]
    [InlineData("host", "../backup")]
    [InlineData("host", "backup;delete")]
    public void Invalid_network_targets_fail_without_authentication(string host, string share)
    {
        var error = Assert.Throws<StorageException>(() => new SmbStorageProvider(new(host, share, null, Guid.NewGuid(), Guid.NewGuid()),
            _ => throw new InvalidOperationException("Credentials must not be loaded."), null));
        Assert.Equal(StorageFailureKind.InvalidConfiguration, error.Kind);
    }

    [Fact]
    public async Task Credential_injection_is_rejected_before_connecting()
    {
        var provider = new SmbStorageProvider(new("nas.example", "backups", null, Guid.NewGuid(), Guid.NewGuid()),
            _ => ValueTask.FromResult(new SmbCredential("user", "secret\nusername=admin")), null);
        var error = await Assert.ThrowsAsync<StorageException>(() => provider.ExistsAsync(new("backup.bak"), default));
        Assert.Equal(StorageFailureKind.AuthenticationFailed, error.Kind);
        Assert.DoesNotContain("secret", error.ToString());
    }

    [Fact]
    public async Task A_key_outside_the_run_scope_is_refused_before_any_credential_is_loaded()
    {
        var provider = new SmbStorageProvider(
            new("nas.example", "backups", null, Guid.NewGuid(), Guid.NewGuid(), ["tenant", "job", "run", "attempt"]),
            _ => throw new InvalidOperationException("Credentials must not be loaded."), null);
        var error = await Assert.ThrowsAsync<StorageException>(
            () => provider.ExistsAsync(new("tenant/job/another-run/attempt/backup.bak"), default));
        Assert.Equal(StorageFailureKind.AccessDenied, error.Kind);
    }

    [Theory]
    [InlineData(48, false)]
    [InlineData(48, true)]
    [InlineData(128, false)]
    [InlineData(128, true)]
    public async Task Aborting_an_upload_goes_to_the_share_instead_of_reporting_success(int length, bool encrypted)
    {
        var database = string.Concat(Enumerable.Repeat("şğü_数据", length))[..length];
        var file = BackupPlatform.Contracts.Backups.ManagedBackupLayout.StagedFileName(database, DateTimeOffset.UnixEpoch, Guid.NewGuid())
            + (encrypted ? ".bpe" : "");
        var provider = new SmbStorageProvider(new("nas.example", "backups", null, Guid.NewGuid(), Guid.NewGuid()),
            _ => ValueTask.FromResult(new SmbCredential("user", "secret\nusername=admin")), null);

        var error = await Assert.ThrowsAsync<StorageException>(
            () => provider.AbortTransferAsync(new(file), TemporaryObjectName.Unique(file), default));

        Assert.Equal(StorageFailureKind.AuthenticationFailed, error.Kind);
    }

    [Theory]
    [InlineData("backup.bak")]
    [InlineData("../.backup.bak.0123456789abcdef0123456789abcdef.partial")]
    [InlineData(".other.bak.0123456789abcdef0123456789abcdef.partial")]
    public async Task Aborting_refuses_a_name_that_is_not_a_retained_upload_of_the_key(string name)
    {
        var provider = new SmbStorageProvider(new("nas.example", "backups", null, Guid.NewGuid(), Guid.NewGuid()),
            _ => throw new InvalidOperationException("Credentials must not be loaded."), null);

        var error = await Assert.ThrowsAsync<StorageException>(() => provider.AbortTransferAsync(new("backup.bak"), name, default));

        Assert.Equal(StorageFailureKind.InvalidConfiguration, error.Kind);
    }

    [Theory]
    [InlineData(NTStatus.STATUS_LOGON_FAILURE, StorageFailureKind.AuthenticationFailed)]
    [InlineData(NTStatus.STATUS_ACCOUNT_DISABLED, StorageFailureKind.AuthenticationFailed)]
    [InlineData(NTStatus.STATUS_BAD_NETWORK_NAME, StorageFailureKind.ShareNotFound)]
    [InlineData(NTStatus.STATUS_ACCESS_DENIED, StorageFailureKind.AccessDenied)]
    [InlineData(NTStatus.STATUS_OBJECT_NAME_NOT_FOUND, StorageFailureKind.NotFound)]
    [InlineData(NTStatus.STATUS_OBJECT_NAME_COLLISION, StorageFailureKind.AlreadyExists)]
    [InlineData(NTStatus.STATUS_DISK_FULL, StorageFailureKind.InsufficientSpace)]
    [InlineData(NTStatus.STATUS_NOT_SUPPORTED, StorageFailureKind.UnsupportedSecurity)]
    public void Server_status_maps_to_a_distinguishable_failure(NTStatus status, StorageFailureKind expected) =>
        Assert.Equal(expected, SmbUserSpaceStore.Map(status).Kind);
}

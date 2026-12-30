using System.Security.Cryptography;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Encryption;
using BackupPlatform.IntegrationTests.PostgreSql;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.IntegrationTests.Recovery;

public sealed class StorageOnlyRecoveryIntegrationTests(PostgreSqlProviderFixture provider) : IClassFixture<PostgreSqlProviderFixture>, IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bp643_storage_").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task ACustomerArtifactFromCentralStorageAloneIsOpenedByTheRecoveryFileAndRestored()
    {
        var source = await provider.DatabaseAsync(populated: true);
        var dump = await provider.DumpAsync(source);
        using var platformRecovery = RSA.Create(4096);
        var code = RecoveryFile.GenerateCode();
        var recoveryFile = RecoveryFile.Encrypt(platformRecovery, code);
        var storage = new CentralStorageProvider(new CentralStorageOptions(_root, "tenant-a"));
        var key = new StorageObjectKey("backups/customer.dump.bpe");

        long artifactLength;
        using (var wrapKey = RSA.Create(4096))
        {
            await using var plaintext = File.OpenRead(dump.AgentPath.Value);
            await using var artifact = new MemoryStream();
            await BpeEncryptor.EncryptAsync(plaintext, artifact, new FileInfo(dump.AgentPath.Value).Length,
                [new(BpeRecipientType.PlatformRecovery, 1, platformRecovery), new(BpeRecipientType.TenantWrap, 1, wrapKey)]);
            artifactLength = artifact.Length;
            artifact.Position = 0;
            await storage.PutAsync(key, artifact, new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None);
        }

        File.Delete(dump.AgentPath.Value);
        Assert.True(await storage.ExistsAsync(key, CancellationToken.None));
        using var recoveredKey = RecoveryFile.Import(recoveryFile, code);
        var recoveredPath = Path.Combine(_root, "customer.dump");
        await using (var stored = await storage.OpenReadAsync(key, CancellationToken.None))
        await using (var plaintext = File.Create(recoveredPath))
        {
            await BpeDecryptor.DecryptAsync(stored, plaintext, recoveredKey);
        }

        Assert.Equal(artifactLength, new FileInfo(Path.Combine(_root, "tenants", "tenant-a", "backups", "customer.dump.bpe")).Length);
        var recoveredFile = new StagedBackupFile(new DatabaseServerPath(recoveredPath), new AgentPath(recoveredPath), "customer.dump", new FileInfo(recoveredPath).Length);
        var inspection = await provider.InspectAsync(recoveredFile);
        Assert.Equal(source, inspection.Header.DatabaseName);

        var target = provider.Name();
        var request = await provider.RequestAsync(target, recoveredFile, inspection: inspection);
        var restored = await provider.Restore.ExecuteRestoreAsync(provider.Settings, provider.Credential, request, null, CancellationToken.None);

        Assert.True(restored.Status == DatabaseRestoreStatus.Succeeded, restored.Failure?.ReasonCode + ": " + restored.Failure?.Message);
        Assert.Equal(await provider.SnapshotAsync(source), await provider.SnapshotAsync(target));
    }
}

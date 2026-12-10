using System.Security.Cryptography;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Encryption;
using BackupPlatform.IntegrationTests.PostgreSql;
using Npgsql;

namespace BackupPlatform.IntegrationTests.Recovery;

/// <summary>
/// Disaster drill against a real server: the platform database is dumped and rebuilt as a new server from that dump,
/// and a customer artifact sealed to the platform recovery key is opened with the offline Shamir shares (the wrap
/// key is gone) and restored into a fresh database.
/// </summary>
public sealed class DisasterRecoveryIntegrationTests(PostgreSqlFixture platform, PostgreSqlProviderFixture provider)
    : IClassFixture<PostgreSqlFixture>, IClassFixture<PostgreSqlProviderFixture>, IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bp643_recovery_").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Path(string name) => System.IO.Path.Combine(_root, name);

    private static string PlatformDatabaseName(PostgreSqlFixture platform) =>
        new NpgsqlConnectionStringBuilder(platform.ConnectionString).Database!;

    [Fact]
    public async Task ALostPlatformServerIsRebuiltFromItsDumpAndKeepsItsAccounts()
    {
        await using (var world = await AgentWorld.CreateAsync(platform))
        {
            var account = await world.SeedUserAsync(platformAdmin: true);
            var dump = await provider.DumpAsync(PlatformDatabaseName(platform), "platform.dump");

            await platform.ExecuteAsync($"DELETE FROM password_credentials WHERE \"UserId\" = '{account.UserId.Value}'; DELETE FROM users WHERE \"Id\" = '{account.UserId.Value}';");

            var recovered = provider.Name("bp_recovered_platform");
            var request = await provider.RequestAsync(recovered, dump);
            var restored = await provider.Restore.ExecuteRestoreAsync(provider.Settings, provider.Credential, request, null, CancellationToken.None);

            Assert.True(restored.Status == DatabaseRestoreStatus.Succeeded, restored.Failure?.ReasonCode + ": " + restored.Failure?.Message);
            Assert.Equal(1, await provider.ScalarAsync<int>(recovered, $"SELECT count(*) FROM users WHERE \"Id\" = '{account.UserId.Value}'"));
            Assert.Equal(1, await provider.ScalarAsync<int>(recovered, $"SELECT count(*) FROM password_credentials WHERE \"UserId\" = '{account.UserId.Value}'"));
            Assert.Equal(0, await provider.ScalarAsync<int>(PlatformDatabaseName(platform), $"SELECT count(*) FROM users WHERE \"Id\" = '{account.UserId.Value}'"));
        }
    }

    [Fact]
    public async Task ACustomerBackupIsOpenedByTheRecoverySharesAndRestoredOnTheNewServer()
    {
        var source = await provider.DatabaseAsync(populated: true);
        var dump = await provider.DumpAsync(source);
        var ceremony = BpeRecoveryKey.Generate();
        using var platformRecovery = RSA.Create();
        platformRecovery.ImportFromPem(ceremony.PublicKeyPem);
        var artifactPath = Path("customer.dump.bpe");

        using (var wrapKey = RSA.Create(4096))
        {
            await using var input = File.OpenRead(dump.AgentPath.Value);
            await using var artifact = File.Create(artifactPath);
            await BpeEncryptor.EncryptAsync(input, artifact, new FileInfo(dump.AgentPath.Value).Length,
                [new(BpeRecipientType.PlatformRecovery, 1, platformRecovery), new(BpeRecipientType.TenantWrap, 1, wrapKey)]);
        }

        File.Delete(dump.AgentPath.Value);
        using var recoveredKey = BpeRecoveryKey.FromShares([ceremony.Shares[0], ceremony.Shares[2], ceremony.Shares[4]]);
        var recoveredPath = Path("customer.dump");
        await using (var artifact = File.OpenRead(artifactPath))
        await using (var plaintext = File.Create(recoveredPath))
        {
            await BpeDecryptor.DecryptAsync(artifact, plaintext, recoveredKey);
        }

        var recoveredFile = new StagedBackupFile(new DatabaseServerPath(recoveredPath), new AgentPath(recoveredPath), "customer.dump", new FileInfo(recoveredPath).Length);
        var target = provider.Name();
        var request = await provider.RequestAsync(target, recoveredFile);
        var restored = await provider.Restore.ExecuteRestoreAsync(provider.Settings, provider.Credential, request, null, CancellationToken.None);

        Assert.True(restored.Status == DatabaseRestoreStatus.Succeeded, restored.Failure?.ReasonCode + ": " + restored.Failure?.Message);
        Assert.Equal(await provider.SnapshotAsync(source), await provider.SnapshotAsync(target));
    }
}

using BackupPlatform.Api.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Secrets;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.SecretProviders.DataProtection;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.StorageProviders.Sftp;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class UndecryptableSecretFlaggingIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private DbContextOptions<PlatformDbContext> DbOptions => new DbContextOptionsBuilder<PlatformDbContext>()
        .UseNpgsql(fixture.ConnectionString).Options;

    private static readonly SftpNetworkOptions Network = new()
    {
        AllowedPrivateNetworks = ["127.0.0.1/32", "::1/128"],
        ConnectionTimeout = TimeSpan.FromSeconds(1),
        OperationTimeout = TimeSpan.FromSeconds(2),
        TransferTimeout = TimeSpan.FromSeconds(5)
    };

    [Fact]
    public async Task SftpBackupRunFlagsReauthorizationRequiredWhenTheStoredSecretCannotBeDecrypted()
    {
        var (connection, wrongSecrets) = await SeedAsync(StorageProviderTypes.Sftp,
            new Dictionary<string, string>
            {
                ["host"] = "127.0.0.1", ["port"] = "22", ["username"] = "backupuser",
                ["authenticationType"] = "password", ["remoteBaseDirectory"] = "/backups",
                ["hostKeyFingerprint"] = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU"
            },
            "{\"password\":\"secret-pass\"}");

        var failure = await Assert.ThrowsAsync<StorageException>(() =>
            BuildResolver(wrongSecrets).Resolve(connection.TenantId, StorageProviderTypes.Sftp, connection.Id.ToString())!
                .ExistsAsync(new StorageObjectKey($"tenants/{connection.TenantId.Value:N}/backup.bin"), default));

        Assert.Equal(StorageFailureKind.AuthenticationFailed, failure.Kind);
        Assert.Contains("cannot be decrypted", failure.Message, StringComparison.Ordinal);
        Assert.Equal("true", await PersistedReauthorizationRequiredAsync(connection));
    }

    [Fact]
    public async Task S3BackupRunFlagsReauthorizationRequiredWhenTheStoredSecretCannotBeDecrypted()
    {
        var (connection, wrongSecrets) = await SeedAsync(StorageProviderTypes.S3,
            new Dictionary<string, string>
            {
                ["endpoint"] = "https://s3.example.test", ["bucket"] = "backups", ["region"] = "eu-test-1"
            },
            "{\"accessKey\":\"key\",\"secretKey\":\"secret\"}");

        var failure = await Assert.ThrowsAsync<StorageException>(() =>
            BuildResolver(wrongSecrets).Resolve(connection.TenantId, StorageProviderTypes.S3, connection.Id.ToString())!
                .ExistsAsync(new StorageObjectKey($"{connection.TenantId.Value:N}/missing.bak"), default));

        Assert.Equal(StorageFailureKind.AuthenticationFailed, failure.Kind);
        Assert.Contains("cannot be decrypted", failure.Message, StringComparison.Ordinal);
        Assert.Equal("true", await PersistedReauthorizationRequiredAsync(connection));
    }

    [Fact]
    public async Task SmbBackupRunFlagsReauthorizationRequiredWhenTheStoredSecretCannotBeDecrypted()
    {
        var (connection, wrongSecrets) = await SeedAsync(StorageProviderTypes.Smb,
            new Dictionary<string, string> { ["host"] = "nas.example.test", ["share"] = "backups" },
            "{\"username\":\"user\",\"password\":\"secret\"}");

        var failure = await Assert.ThrowsAsync<StorageException>(() =>
            BuildResolver(wrongSecrets).Resolve(connection.TenantId, StorageProviderTypes.Smb, connection.Id.ToString())!
                .ExistsAsync(new StorageObjectKey($"{connection.TenantId.Value:N}/missing.bak"), default));

        Assert.Equal(StorageFailureKind.AuthenticationFailed, failure.Kind);
        Assert.Contains("cannot be decrypted", failure.Message, StringComparison.Ordinal);
        Assert.Equal("true", await PersistedReauthorizationRequiredAsync(connection));
    }

    private async Task<(StorageConnection Connection, ISecretStore WrongRingSecrets)> SeedAsync(
        string providerType, Dictionary<string, string> configuration, string secretJson)
    {
        var tenant = new Tenant(TenantId.New(), $"Undecryptable Flagging {Guid.NewGuid():N}");
        var connection = new StorageConnection(Guid.NewGuid(), tenant.Id, "Drive", providerType,
            StorageOwnership.TenantManaged, "tenant", configuration, isDefault: false, DateTimeOffset.UtcNow);
        connection.AttachSecret($"sc-{connection.Id:N}-{Guid.NewGuid():N}", ["secret"], DateTimeOffset.UtcNow);
        var repository = new PostgreSqlSecretCiphertextRepository(DbOptions, TimeProvider.System);
        var correctSecrets = new DataProtectionSecretStore(new EphemeralDataProtectionProvider(), repository);
        await correctSecrets.SetAsync(new SecretReference(connection.SecretReference!), new SecretValue(secretJson), default);
        await using var db = fixture.CreatePlatformContext();
        db.Tenants.Add(tenant);
        db.StorageConnections.Add(connection);
        await db.SaveChangesAsync();
        var lostKeySecrets = new DataProtectionSecretStore(new EphemeralDataProtectionProvider(), repository);
        return (connection, lostKeySecrets);
    }

    private ConfiguredBackupStorageResolver BuildResolver(ISecretProvider wrongRingSecrets)
    {
        var services = new ServiceCollection();
        services.AddSingleton(DbOptions);
        services.AddSingleton<IStorageConnectionPlatformStore>(new StorageConnectionStoreFacade(DbOptions, TimeProvider.System));
        services.AddSingleton<ISecretProvider>(wrongRingSecrets);
        services.AddSingleton<IHttpClientFactory>(new StubHttpClientFactory());
        var provider = services.BuildServiceProvider();
        var options = new BackupStorageOptions();
        var catalog = new TestAreaCatalog();
        return new ConfiguredBackupStorageResolver(options, new BackupPlatform.Api.Storage.StorageAreaWorkspaceResolver(catalog, options), catalog,
            provider.GetRequiredService<IServiceScopeFactory>(),
            new SftpConnectionProviderFactory(Network),
            network: new NetworkStorageConnectionProviderFactory(provider.GetRequiredService<IHttpClientFactory>()));
    }

    private async Task<string?> PersistedReauthorizationRequiredAsync(StorageConnection connection)
    {
        await using var db = fixture.CreatePlatformContext();
        var persisted = await db.StorageConnections.SingleAsync(row => row.Id == connection.Id);
        return persisted.Configuration.GetValueOrDefault("reauthorizationRequired");
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}

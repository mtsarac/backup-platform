using System.Globalization;
using System.Security.Cryptography;
using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Encryption;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.IntegrationTests.Notifications;
using Microsoft.Extensions.Configuration;

namespace BackupPlatform.IntegrationTests.Recovery;

/// <summary>
/// Breach drill: after a key is stolen, rotating it must stop the stolen key from opening new backups while the
/// historical backups stay recoverable with the key that already opens them.
/// </summary>
public sealed class BreachKeyRotationIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly UserId Actor = UserId.New();

    private static IConfiguration PlatformConfig(string pem, int version) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ArtifactRecoveryConfiguration.PemKey] = pem,
            [ArtifactRecoveryConfiguration.VersionKey] = version.ToString(CultureInfo.InvariantCulture)
        }).Build();

    private static RSA Public(byte[] spki)
    {
        var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(spki, out _);
        return rsa;
    }

    private static async Task<byte[]> Seal(byte[] data, params BpeRecipient[] recipients)
    {
        await using var output = new MemoryStream();
        await BpeEncryptor.EncryptAsync(new MemoryStream(data), output, data.Length, recipients);
        return output.ToArray();
    }

    private static async Task<byte[]> Open(byte[] artifact, RSA key)
    {
        await using var output = new MemoryStream();
        await BpeDecryptor.DecryptAsync(new MemoryStream(artifact), output, key);
        return output.ToArray();
    }

    private async Task<UserId> UserAsync()
    {
        var user = new User(UserId.New(), "Breach drill", UserRole.UserAdmin);
        await using var context = fixture.CreatePlatformContext();
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user.Id;
    }

    private async Task<TenantId> TenantAsync()
    {
        var tenant = new Tenant(TenantId.New(), $"Tenant {Guid.NewGuid():N}");
        await using var context = fixture.CreatePlatformContext();
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();
        return tenant.Id;
    }

    [Fact]
    public async Task RotatingThePlatformRecoveryKeyKeepsOldBackupsOpenableAndLocksTheStolenKeyOutOfNewOnes()
    {
        var oldCeremony = BpeRecoveryKey.Generate();
        var newCeremony = BpeRecoveryKey.Generate();
        var oldRecipient = ArtifactRecoveryConfiguration.Load(PlatformConfig(oldCeremony.PublicKeyPem, 1)).PlatformRecovery!;
        var newRecipient = ArtifactRecoveryConfiguration.Load(PlatformConfig(newCeremony.PublicKeyPem, 2)).PlatformRecovery!;
        Assert.NotEqual(oldRecipient.KeyId, newRecipient.KeyId);
        Assert.Equal((1, 2), (oldRecipient.Version, newRecipient.Version));

        using var oldPublic = Public(oldRecipient.PublicKeySpki);
        using var newPublic = Public(newRecipient.PublicKeySpki);
        using var wrap = RSA.Create(4096);
        var historical = RandomNumberGenerator.GetBytes(200_000);
        var afterRotation = RandomNumberGenerator.GetBytes(200_000);
        var oldArtifact = await Seal(historical, new(BpeRecipientType.PlatformRecovery, oldRecipient.Version, oldPublic), new(BpeRecipientType.TenantWrap, 1, wrap));
        var newArtifact = await Seal(afterRotation, new(BpeRecipientType.PlatformRecovery, newRecipient.Version, newPublic), new(BpeRecipientType.TenantWrap, 1, wrap));

        using var stolen = BpeRecoveryKey.FromShares([oldCeremony.Shares[0], oldCeremony.Shares[1], oldCeremony.Shares[2]]);
        Assert.Equal(historical, await Open(oldArtifact, stolen));
        await Assert.ThrowsAsync<BpeFormatException>(() => Open(newArtifact, stolen));

        using var replacement = BpeRecoveryKey.FromShares([newCeremony.Shares[2], newCeremony.Shares[3], newCeremony.Shares[4]]);
        Assert.Equal(afterRotation, await Open(newArtifact, replacement));
        await Assert.ThrowsAsync<BpeFormatException>(() => Open(oldArtifact, replacement));
    }

    [Fact]
    public async Task RotatingTheTenantWrapKeyLocksTheStolenOldKeyOutOfNewArtifacts()
    {
        var tenant = await TenantAsync();
        var secrets = new InMemorySecretStore();
        var store = new TenantWrapKeyStoreFacade(fixture.Options, secrets, TimeProvider.System);
        var first = await store.EnsureActiveAsync(tenant, CancellationToken.None);
        var rotation = await store.RotateAsync(tenant, Actor, CancellationToken.None);
        var active = await store.EnsureActiveAsync(tenant, CancellationToken.None);
        Assert.Equal(rotation.Key.KeyId, active.KeyId);
        Assert.NotEqual(first.KeyId, active.KeyId);

        var stolenPem = (await secrets.ResolveAsync(new SecretReference($"twk-{tenant.Value:N}-{first.Version}"), CancellationToken.None)).Reveal();
        using var stolen = RSA.Create();
        stolen.ImportFromPem(stolenPem);
        using var current = Public(active.PublicKeySpki);
        var currentPem = (await secrets.ResolveAsync(new SecretReference($"twk-{tenant.Value:N}-{active.Version}"), CancellationToken.None)).Reveal();
        using var currentPrivate = RSA.Create();
        currentPrivate.ImportFromPem(currentPem);
        var data = RandomNumberGenerator.GetBytes(200_000);
        var artifact = await Seal(data, new BpeRecipient(BpeRecipientType.TenantWrap, active.Version, current));

        await Assert.ThrowsAsync<BpeFormatException>(() => Open(artifact, stolen));
        Assert.Equal(data, await Open(artifact, currentPrivate));
    }

    [Fact]
    public async Task ReplacingTheTenantRecoveryKeyLocksTheStolenOldKeyOutOfNewArtifacts()
    {
        var tenant = await TenantAsync();
        var actor = await UserAsync();
        var store = new PostgreSqlTenantRecoveryKeyStore(fixture.Options, new MutableTenantContext(tenant), TimeProvider.System);
        using var old = RSA.Create(4096);
        using var replacement = RSA.Create(4096);
        var first = await store.SetAsync(tenant, actor, old.ExportSubjectPublicKeyInfoPem(), CancellationToken.None);
        var second = await store.SetAsync(tenant, actor, replacement.ExportSubjectPublicKeyInfoPem(), CancellationToken.None);
        Assert.Equal((1, 2), (first.Version, second.Version));
        Assert.NotEqual(first.KeyId, second.KeyId);

        var data = RandomNumberGenerator.GetBytes(200_000);
        var artifact = await Seal(data, new BpeRecipient(BpeRecipientType.TenantRecovery, second.Version, replacement));

        await Assert.ThrowsAsync<BpeFormatException>(() => Open(artifact, old));
        Assert.Equal(data, await Open(artifact, replacement));
    }
}

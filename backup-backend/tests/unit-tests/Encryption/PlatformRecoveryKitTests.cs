using System.Security.Cryptography;
using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Encryption;
using Microsoft.Extensions.Configuration;

namespace BackupPlatform.UnitTests.Encryption;

public sealed class PlatformRecoveryKitTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("bp-kit-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private static ArtifactRecoveryOptions Unconfigured() => new(null);

    private static ArtifactRecoveryOptions Configured(RSA rsa) =>
        new(new PlatformRecoveryKey(1, BpeKeyId.FromSpki(rsa.ExportSubjectPublicKeyInfo()), rsa.ExportSubjectPublicKeyInfo()));

    private static IConfiguration Configuration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(value => value.Key, value => value.Value)).Build();

    [Fact]
    public async Task InstallProvisionsAKitThePlatformLoadsAndNeverRegeneratesIt()
    {
        using var output = new StringWriter();

        var generated = await PlatformRecoveryKit.EnsureAsync(directory, Unconfigured(), output);

        Assert.Equal(PlatformRecoveryKitOutcome.Generated, generated.Outcome);
        Assert.True(File.Exists(Path.Combine(directory, RecoveryKit.PublicKeyFileName)));
        var shares = Directory.GetFiles(directory, "*.bpshare");
        Assert.Equal(5, shares.Length);
        if (!OperatingSystem.IsWindows())
        {
            foreach (var share in shares) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(share));
        }

        var loaded = ArtifactRecoveryConfiguration.Load(Configuration((ArtifactRecoveryConfiguration.KitDirectoryKey, directory)));
        Assert.NotNull(loaded.PlatformRecovery);
        Assert.Equal(generated.KeyId, loaded.PlatformRecovery!.KeyId);

        var publicBefore = await File.ReadAllTextAsync(Path.Combine(directory, RecoveryKit.PublicKeyFileName));
        var second = await PlatformRecoveryKit.EnsureAsync(directory, loaded, output);

        Assert.Equal(PlatformRecoveryKitOutcome.AlreadyPresent, second.Outcome);
        Assert.Equal(generated.KeyId, second.KeyId);
        Assert.Equal(publicBefore, await File.ReadAllTextAsync(Path.Combine(directory, RecoveryKit.PublicKeyFileName)));
        Assert.Equal(5, Directory.GetFiles(directory, "*.bpshare").Length);
    }

    [Fact]
    public async Task AConfiguredKeyWithoutAKitIsNeverRegenerated()
    {
        using var rsa = RSA.Create(4096);
        using var output = new StringWriter();

        var result = await PlatformRecoveryKit.EnsureAsync(directory, Configured(rsa), output);

        Assert.Equal(PlatformRecoveryKitOutcome.KeyConfiguredElsewhere, result.Outcome);
        Assert.Empty(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task AnExistingKitIsKeptWhenAnotherKeyIsConfigured()
    {
        using var output = new StringWriter();
        var generated = await PlatformRecoveryKit.EnsureAsync(directory, Unconfigured(), output);
        using var other = RSA.Create(4096);

        var result = await PlatformRecoveryKit.EnsureAsync(directory, Configured(other), output);

        Assert.Equal(PlatformRecoveryKitOutcome.AlreadyPresent, result.Outcome);
        Assert.Equal(generated.KeyId, result.KeyId);
        Assert.Equal(5, Directory.GetFiles(directory, "*.bpshare").Length);
    }

    [Fact]
    public async Task APrivateKeyInTheKitFileIsRefused()
    {
        using var rsa = RSA.Create(4096);
        await File.WriteAllTextAsync(Path.Combine(directory, RecoveryKit.PublicKeyFileName), rsa.ExportPkcs8PrivateKeyPem());
        using var output = new StringWriter();

        await Assert.ThrowsAsync<InvalidRecoveryKeyException>(() => PlatformRecoveryKit.EnsureAsync(directory, Unconfigured(), output));
        Assert.DoesNotContain(rsa.ExportSubjectPublicKeyInfoPem(), await File.ReadAllTextAsync(Path.Combine(directory, RecoveryKit.PublicKeyFileName)));
    }

    [Fact]
    public void TheConfiguredPemWinsOverTheKitFile()
    {
        var ceremony = BpeRecoveryKey.Generate();
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, RecoveryKit.PublicKeyFileName), ceremony.PublicKeyPem);
        using var explicitKey = RSA.Create(4096);

        var loaded = ArtifactRecoveryConfiguration.Load(Configuration(
            (ArtifactRecoveryConfiguration.KitDirectoryKey, directory),
            (ArtifactRecoveryConfiguration.PemKey, explicitKey.ExportSubjectPublicKeyInfoPem())));

        Assert.Equal(BpeKeyId.FromSpki(explicitKey.ExportSubjectPublicKeyInfo()), loaded.PlatformRecovery!.KeyId);
    }
}

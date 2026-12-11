using BackupPlatform.Application.Backups;
using BackupPlatform.Encryption;
using BackupPlatform.Infrastructure.Backups;

namespace BackupPlatform.Api.Backups;

public static class ArtifactRecoveryConfiguration
{
    public const string PemKey = "Encryption:PlatformRecoveryPublicKeyPem";
    public const string KitDirectoryKey = "Encryption:PlatformRecoveryKitDirectory";
    public const string VersionKey = "Encryption:PlatformRecoveryKeyVersion";

    public static ArtifactRecoveryOptions Load(IConfiguration configuration)
    {
        var pem = configuration[PemKey];
        if (string.IsNullOrWhiteSpace(pem) && configuration[KitDirectoryKey] is { } kitDirectory && !string.IsNullOrWhiteSpace(kitDirectory))
        {
            var publicPath = Path.Combine(kitDirectory, RecoveryKit.PublicKeyFileName);
            if (File.Exists(publicPath)) pem = File.ReadAllText(publicPath);
        }

        if (string.IsNullOrWhiteSpace(pem)) return new ArtifactRecoveryOptions(null);
        var version = configuration.GetValue(VersionKey, 1);
        if (version < 1) throw new InvalidOperationException($"{VersionKey} must be at least 1.");
        try
        {
            var (spki, keyId) = RecoveryPublicKeyParser.Parse(pem.Replace("\\n", "\n"));
            return new ArtifactRecoveryOptions(new PlatformRecoveryKey(version, keyId, spki));
        }
        catch (InvalidRecoveryKeyException exception)
        {
            throw new InvalidOperationException($"{PemKey} is not a usable recovery public key ({exception.Code}).");
        }
    }
}

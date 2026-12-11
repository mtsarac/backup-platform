using BackupPlatform.Application.Backups;
using BackupPlatform.Encryption;
using BackupPlatform.Infrastructure.Backups;

namespace BackupPlatform.Api.Backups;

public enum PlatformRecoveryKitOutcome { Generated, AlreadyPresent, KeyConfiguredElsewhere }

public sealed record PlatformRecoveryKitResult(PlatformRecoveryKitOutcome Outcome, string KeyId);

/// <summary>
/// Ensures the install has an offline recovery kit in <c>Encryption:PlatformRecoveryKitDirectory</c>. It generates one only when neither a kit nor a configured
/// recovery key exists: an existing kit is never replaced, because its shares are the only way to open artifacts already sealed to it.
/// </summary>
public static class PlatformRecoveryKit
{
    public static async Task<PlatformRecoveryKitResult> EnsureAsync(string directory, ArtifactRecoveryOptions configured, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var publicPath = Path.Combine(directory, RecoveryKit.PublicKeyFileName);
        if (File.Exists(publicPath))
        {
            var (_, keyId) = RecoveryPublicKeyParser.Parse(await File.ReadAllTextAsync(publicPath, cancellationToken));
            await output.WriteLineAsync($"Existing recovery kit for platform recovery key {keyId} in {directory}; nothing was regenerated.");
            await GuideAsync(output, directory);
            return new(PlatformRecoveryKitOutcome.AlreadyPresent, keyId);
        }

        if (configured.PlatformRecovery is { } existing)
        {
            await output.WriteLineAsync($"Platform recovery key {existing.KeyId} is configured, but no recovery kit is present in {directory}. Nothing was generated: its shares were created elsewhere.");
            return new(PlatformRecoveryKitOutcome.KeyConfiguredElsewhere, existing.KeyId);
        }

        var ceremony = BpeRecoveryKey.Generate();
        await RecoveryKit.WriteAsync(directory, ceremony, cancellationToken);
        await output.WriteLineAsync($"Platform recovery key {ceremony.KeyId} generated: {ceremony.Threshold}-of-{ceremony.Shares.Count} shares in {directory}.");
        await GuideAsync(output, directory);
        return new(PlatformRecoveryKitOutcome.Generated, ceremony.KeyId);
    }

    private static async Task GuideAsync(TextWriter output, string directory)
    {
        await output.WriteLineAsync("Copy every share to separate offline media held by a different custodian, then delete the share files from this machine.");
        await output.WriteLineAsync($"Keep {Path.Combine(directory, RecoveryKit.PublicKeyFileName)} on the server: the platform seals new encrypted backups to it.");
        await output.WriteLineAsync("Drill the offline copy with: bp-recovery verify --public recovery-public.pem --share <share> --share <share> --share <share> --artifact <backup.bpe>");
    }
}

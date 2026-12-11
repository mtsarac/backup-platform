using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed record TenantWrapPublicKey(int Version, string KeyId, byte[] PublicKeySpki);

public sealed record TenantWrapKeyView(int Version, string KeyId, TenantWrapKeyState State, DateTimeOffset CreatedAt, int ArtifactCount);

public sealed record TenantWrapKeyRotation(TenantWrapKeyView Key, TenantWrapKeyView? PreviousKey);

public enum TenantWrapKeyRetireOutcome { Retired, NotFound, ActiveKey, AlreadyRetired }

public sealed record TenantWrapKeyRetirement(TenantWrapKeyRetireOutcome Outcome, TenantWrapKeyView? Key = null);

public sealed class TenantWrapKeyUnavailableException() : InvalidOperationException("The tenant wrap key is unavailable.");

public interface ITenantWrapKeyOperations
{
    Task<TenantWrapPublicKey> EnsureActiveAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<bool> OwnsKeyAsync(TenantId tenantId, string keyId, int version, CancellationToken cancellationToken);
    Task<byte[]> UnwrapDekAsync(TenantId tenantId, string targetType, Guid targetId, string keyId, byte[] wrappedDek, CancellationToken cancellationToken);
    Task<IReadOnlyList<TenantWrapKeyView>> ListAsync(TenantId tenantId, CancellationToken cancellationToken);
}

public interface ITenantWrapKeyStore : ITenantWrapKeyOperations
{

}

public interface ITenantWrapKeyPlatformStore : ITenantWrapKeyOperations
{
    Task<TenantWrapKeyRotation> RotateAsync(TenantId tenantId, UserId actor, CancellationToken cancellationToken);
    Task<TenantWrapKeyRetirement> RetireAsync(TenantId tenantId, int version, UserId actor, CancellationToken cancellationToken);
}

public sealed record PlatformRecoveryKey(int Version, string KeyId, byte[] PublicKeySpki);

public sealed class ArtifactRecoveryOptions(PlatformRecoveryKey? platformRecovery)
{
    public PlatformRecoveryKey? PlatformRecovery { get; } = platformRecovery;
}

public sealed record TenantRecoveryKeyInfo(int Version, string KeyId, byte[] PublicKeySpki, DateTimeOffset CreatedAt);

public sealed class InvalidRecoveryKeyException(string code) : ArgumentException("The recovery key is invalid.")
{
    public string Code { get; } = code;
}

public interface ITenantRecoveryKeyReader
{
    Task<TenantRecoveryKeyInfo?> GetAsync(TenantId tenantId, CancellationToken cancellationToken);
}

public interface ITenantRecoveryKeyStore : ITenantRecoveryKeyReader
{
    Task<TenantRecoveryKeyInfo> SetAsync(TenantId tenantId, UserId actor, string publicKeyPem, CancellationToken cancellationToken);
    Task<bool> RemoveAsync(TenantId tenantId, UserId actor, CancellationToken cancellationToken);
}

public interface ITenantRecoveryKeyPlatformStore : ITenantRecoveryKeyReader
{

}

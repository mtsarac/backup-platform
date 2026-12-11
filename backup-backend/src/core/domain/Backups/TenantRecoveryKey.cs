using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public sealed class TenantRecoveryKey : ITenantOwned
{
    private TenantRecoveryKey() { TenantId = null!; KeyId = null!; PublicKeySpki = null!; CreatedBy = null!; }

    public TenantRecoveryKey(Guid id, TenantId tenantId, int version, string keyId, byte[] publicKeySpki, UserId createdBy, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(publicKeySpki);
        ArgumentNullException.ThrowIfNull(createdBy);
        if (id == Guid.Empty || version < 1 || keyId.Length != 32 || !keyId.All(c => char.IsAsciiHexDigitLower(c)) || publicKeySpki.Length == 0)
            throw new ArgumentException("Invalid tenant recovery key.");
        Id = id;
        TenantId = tenantId;
        Version = version;
        KeyId = keyId;
        PublicKeySpki = publicKeySpki;
        CreatedBy = createdBy;
        CreatedAt = BackupGuard.Timestamp(createdAt);
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public int Version { get; private set; }
    public string KeyId { get; private set; }
    public byte[] PublicKeySpki { get; private set; }
    public UserId CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public void Replace(string keyId, byte[] publicKeySpki, UserId by, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(publicKeySpki);
        ArgumentNullException.ThrowIfNull(by);
        if (keyId.Length != 32 || !keyId.All(c => char.IsAsciiHexDigitLower(c)) || publicKeySpki.Length == 0) throw new ArgumentException("Invalid tenant recovery key.");
        Version++;
        KeyId = keyId;
        PublicKeySpki = publicKeySpki;
        CreatedBy = by;
        CreatedAt = BackupGuard.Timestamp(at);
    }
}

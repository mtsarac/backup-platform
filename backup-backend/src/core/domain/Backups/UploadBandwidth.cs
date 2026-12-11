using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public enum UploadBandwidthScope
{
    Tenant = 1,

    Agent,

    Job
}

public static class UploadBandwidth
{
    public const long MinimumBytesPerSecond = 16_000;
    public const long MaximumBytesPerSecond = 100_000_000_000;

    public const long MinimumShareBytesPerSecond = 1_000;

    public static bool IsValid(long bytesPerSecond) => bytesPerSecond is >= MinimumBytesPerSecond and <= MaximumBytesPerSecond;

    public static long Validate(long bytesPerSecond) => IsValid(bytesPerSecond)
        ? bytesPerSecond
        : throw new ArgumentOutOfRangeException(nameof(bytesPerSecond), "The upload limit is outside the supported range.");

    public static long Share(long tenantLimit, int otherUploads, long grantedToOthers)
    {
        var fair = tenantLimit / (otherUploads + 1);
        var share = Math.Min(fair, Math.Max(0, tenantLimit - grantedToOthers));
        return share < MinimumShareBytesPerSecond ? 0 : share;
    }
}

public sealed class UploadBandwidthLimit : ITenantOwned
{
    private UploadBandwidthLimit() { TenantId = null!; }

    public UploadBandwidthLimit(TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, long bytesPerSecond, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        if (!Enum.IsDefined(scope)) throw new ArgumentOutOfRangeException(nameof(scope));
        if (scopeId == Guid.Empty || scope == UploadBandwidthScope.Tenant && scopeId != tenantId.Value)
            throw new ArgumentException("The scope identity is invalid.", nameof(scopeId));
        TenantId = tenantId;
        Scope = scope;
        ScopeId = scopeId;
        BytesPerSecond = UploadBandwidth.Validate(bytesPerSecond);
        UpdatedAt = now;
    }

    public TenantId TenantId { get; private set; }
    public UploadBandwidthScope Scope { get; private set; }
    public Guid ScopeId { get; private set; }
    public long BytesPerSecond { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Change(long bytesPerSecond, DateTimeOffset now)
    {
        BytesPerSecond = UploadBandwidth.Validate(bytesPerSecond);
        UpdatedAt = now;
    }
}

public sealed class UploadBandwidthGrant : ITenantOwned
{
    private UploadBandwidthGrant() { TenantId = null!; }

    public UploadBandwidthGrant(TenantId tenantId, Guid uploadId, Guid attemptId, long bytesPerSecond, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        if (uploadId == Guid.Empty || attemptId == Guid.Empty || bytesPerSecond < 0 || expiresAt <= now) throw new ArgumentException("The grant is invalid.");
        TenantId = tenantId;
        UploadId = uploadId;
        AttemptId = attemptId;
        BytesPerSecond = bytesPerSecond;
        UpdatedAt = now;
        ExpiresAt = expiresAt;
    }

    public TenantId TenantId { get; private set; }
    public Guid UploadId { get; private set; }
    public Guid AttemptId { get; private set; }

    public long BytesPerSecond { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }

    public void Renew(long bytesPerSecond, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        if (bytesPerSecond < 0 || expiresAt <= now) throw new ArgumentException("The grant is invalid.");
        BytesPerSecond = bytesPerSecond;
        UpdatedAt = now;
        ExpiresAt = expiresAt;
    }
}

using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.ManagedService.Quota;

public sealed class TenantStorageUsage : ITenantOwned
{
    private TenantStorageUsage()
    {
        TenantId = null!;
        PolicyId = null!;
    }

    public TenantId TenantId { get; private set; }
    public long UsedBytes { get; private set; }
    public long ReservedBytes { get; private set; }
    public DateTimeOffset CalculatedAt { get; private set; }
    public QuotaAccountingMode AccountingMode { get; private set; }
    public QuotaPolicyId PolicyId { get; private set; }
    public int PolicyVersion { get; private set; }
    public bool PackageEnforced { get; private set; }
    public long Revision { get; private set; }
}

public sealed class QuotaReservation : ITenantOwned
{
    public const string ReasonRunFinished = "run_finished";
    public const string ReasonExpired = "expired";
    public const string ReasonNotCreated = "run_not_created";
    public const string ReasonOrphaned = "orphaned";

    private QuotaReservation()
    {
        TenantId = null!;
    }

    public Guid RunId { get; private set; }
    public TenantId TenantId { get; private set; }
    public long Bytes { get; private set; }
    public bool Measured { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ReleasedAt { get; private set; }
    public string? ReleaseReason { get; private set; }
}

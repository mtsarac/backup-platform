using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Agents.Enrollment;

public sealed class TenantAgentEnrollmentPolicy : ITenantOwned
{
    public const bool EnabledByDefault = true;

    private TenantAgentEnrollmentPolicy()
    {
        TenantId = null!;
        ChangedBy = null!;
    }

    public TenantAgentEnrollmentPolicy(TenantId tenantId, bool isEnabled, UserId changedBy, DateTimeOffset changedAt)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(changedBy);
        TenantId = tenantId;
        IsEnabled = isEnabled;
        ChangedBy = changedBy;
        ChangedAt = changedAt.ToUniversalTime();
    }

    public TenantId TenantId { get; private set; }
    public bool IsEnabled { get; private set; }
    public UserId ChangedBy { get; private set; }
    public DateTimeOffset ChangedAt { get; private set; }

    public bool Set(bool isEnabled, UserId changedBy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(changedBy);
        if (IsEnabled == isEnabled)
        {
            return false;
        }
        IsEnabled = isEnabled;
        ChangedBy = changedBy;
        ChangedAt = now.ToUniversalTime();
        return true;
    }
}

public sealed record EnrollmentPolicyState(TenantId TenantId, bool IsEnabled, DateTimeOffset? ChangedAt);

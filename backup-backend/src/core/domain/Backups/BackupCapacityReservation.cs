using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public sealed class BackupCapacityReservation : ITenantOwned
{
    private BackupCapacityReservation() { TenantId = null!; AgentId = null!; }
    public BackupCapacityReservation(Guid attemptId, TenantId tenantId, AgentId agentId, DateTimeOffset reservedAt)
    {
        AttemptId = attemptId;
        TenantId = tenantId;
        AgentId = agentId;
        ReservedAt = reservedAt;
    }
    public Guid AttemptId { get; private set; }
    public TenantId TenantId { get; private set; }
    public AgentId AgentId { get; private set; }
    public DateTimeOffset ReservedAt { get; private set; }
}

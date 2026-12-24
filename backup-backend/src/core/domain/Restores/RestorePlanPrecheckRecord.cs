using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Restores;

public sealed class RestorePlanPrecheck : ITenantOwned
{
    private RestorePlanPrecheck()
    {
        TenantId = null!;
        Plan = null!;
    }

    public RestorePlanPrecheck(Guid id, TenantId tenantId, Guid jobId, RestorePlan plan, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(plan);
        if (id == Guid.Empty) throw new ArgumentException("A precheck identifier is required.", nameof(id));
        if (jobId == Guid.Empty) throw new ArgumentException("A backup job is required.", nameof(jobId));
        Id = id;
        TenantId = tenantId;
        JobId = jobId;
        Plan = plan;
        CreatedAt = createdAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid JobId { get; private set; }
    public RestorePlan Plan { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid? SupersededByPrecheckId { get; private set; }

    public bool IsSuperseded => SupersededByPrecheckId is not null;

    public void Supersede(Guid byPrecheckId)
    {
        if (byPrecheckId == Guid.Empty) throw new ArgumentException("A replacement precheck is required.", nameof(byPrecheckId));
        SupersededByPrecheckId ??= byPrecheckId;
    }
}

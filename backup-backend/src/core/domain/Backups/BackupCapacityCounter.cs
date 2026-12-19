namespace BackupPlatform.Domain.Backups;

public static class BackupCapacityScopes
{
    public const string Global = "global";
    public const string Tenant = "tenant";
    public const string Agent = "agent";
}

public sealed class BackupCapacityCounter
{
    private BackupCapacityCounter() { Scope = null!; }
    public BackupCapacityCounter(string scope, Guid tenantId, Guid agentId, int held, DateTimeOffset updatedAt)
    {
        Scope = scope;
        TenantId = tenantId;
        AgentId = agentId;
        Held = held;
        UpdatedAt = updatedAt;
    }
    public string Scope { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid AgentId { get; private set; }
    public int Held { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}

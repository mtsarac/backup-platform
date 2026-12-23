namespace BackupPlatform.Domain.Backups;

public sealed class BackupCapacityCounter
{
    private BackupCapacityCounter() { Scope = null!; }
    public string Scope { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid AgentId { get; private set; }
    public int Held { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}

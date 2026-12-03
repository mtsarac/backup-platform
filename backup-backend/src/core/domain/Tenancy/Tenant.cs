using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Tenancy;

public sealed class Tenant
{
    public Tenant(TenantId id, string name)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Id = id;
        Name = name.Trim();
    }

    public TenantId Id { get; }
    public string Name { get; private set; }
    public DateTimeOffset? BackupDeletionStartsAt { get; private set; }
    public DateTimeOffset? BackupDeletionDeadline { get; private set; }
    public bool BackupDeletionPaused { get; private set; }
    public DateTimeOffset? DeletionRequestedAt { get; private set; }

    public void RequestDeletion(DateTimeOffset now) => DeletionRequestedAt ??= now.ToUniversalTime();

    public void ScheduleBackupDeletion(DateTimeOffset? subscriptionEnd, TimeSpan grace)
    {
        BackupDeletionStartsAt = subscriptionEnd;
        BackupDeletionDeadline = subscriptionEnd?.Add(grace);
    }

    public void SetBackupDeletionPaused(bool paused) => BackupDeletionPaused = paused;

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}

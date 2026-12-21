using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Storage;

public sealed class WorkspaceFence
{
    private WorkspaceFence()
    {
        WorkspaceId = null!;
    }

    public WorkspaceFence(TenantId workspaceId, DateTimeOffset acquiredAt)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        WorkspaceId = workspaceId;
        AcquiredAt = acquiredAt.ToUniversalTime();
    }

    public TenantId WorkspaceId { get; private set; }
    public DateTimeOffset AcquiredAt { get; private set; }
}

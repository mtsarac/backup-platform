using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Storage;

public sealed class WorkspaceMountAccess
{
    private WorkspaceMountAccess()
    {
        WorkspaceId = null!;
    }

    public WorkspaceMountAccess(TenantId workspaceId, DateTimeOffset enabledAt)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        WorkspaceId = workspaceId;
        EnabledAt = enabledAt.ToUniversalTime();
    }

    public TenantId WorkspaceId { get; private set; }
    public DateTimeOffset EnabledAt { get; private set; }
}

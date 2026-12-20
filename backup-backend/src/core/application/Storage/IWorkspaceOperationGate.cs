using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Storage;

public static class WorkspaceFenceRefusal
{
    public const string StorageMoving = "storage_moving";
    public const string WorkspaceBusy = "workspace_busy";
    public const string MountAccessActive = "mount_access_active";

    public const string StorageMovingMessage = "Storage for this workspace is being moved. Retry in a few minutes.";
    public const string WorkspaceBusyMessage = "The workspace is busy and could not be drained. Retry in a few minutes.";
    public const string MountAccessActiveMessage = "Direct mount access is active for this workspace. Disable it and retry.";
}

public enum WorkspaceFenceOutcome
{
    Acquired,
    AlreadyFenced,
    Busy,
    MountAccessActive
}

public interface IWorkspaceOperationLease : IAsyncDisposable
{
}

public interface IWorkspaceMountAccessLease : IAsyncDisposable
{
}

public interface IWorkspaceOperationGate
{
    bool IsFenced(Guid workspaceId);

    Task<IWorkspaceOperationLease?> TryEnterAsync(TenantId workspaceId, CancellationToken cancellationToken);

    Task<WorkspaceFenceOutcome> AcquireAsync(TenantId workspaceId, CancellationToken cancellationToken);

    Task ReleaseAsync(TenantId workspaceId, CancellationToken cancellationToken);

    Task EnableMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken);

    Task DisableMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken);

    Task<IWorkspaceMountAccessLease?> TryEnterMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken);
}

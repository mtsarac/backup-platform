using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Storage;

public static class WorkspaceFenceRefusal
{
    public const string StorageMoving = "storage_moving";
    public const string StorageMovingMessage = "Storage for this workspace is being moved. Retry in a few minutes.";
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

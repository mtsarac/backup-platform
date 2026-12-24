using System.Collections.Concurrent;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Storage;

public sealed class WorkspaceMoveOptions
{
    public const int DefaultDrainTimeoutSeconds = 60;
    public const int MaximumDrainTimeoutSeconds = 3600;

    public int DrainTimeoutSeconds { get; set; } = DefaultDrainTimeoutSeconds;

    public int PollSeconds { get; set; } = 5;

    public bool WorkerEnabled { get; set; } = true;

    public TimeSpan DrainTimeout => TimeSpan.FromSeconds(DrainTimeoutSeconds);

    public void ThrowIfInvalid()
    {
        if (DrainTimeoutSeconds is < 1 or > MaximumDrainTimeoutSeconds)
            throw new InvalidOperationException($"Storage:Move:DrainTimeoutSeconds must be between 1 and {MaximumDrainTimeoutSeconds}.");
        if (PollSeconds is < 1 or > 3600)
            throw new InvalidOperationException("Storage:Move:PollSeconds must be between 1 and 3600.");
    }
}

public sealed class WorkspaceOperationGate(
    DbContextOptions<PlatformDbContext> options,
    WorkspaceMoveOptions moveOptions,
    TimeProvider time,
    ILogger<WorkspaceOperationGate> logger) : IWorkspaceOperationGate, IHostedService
{
    private readonly ConcurrentDictionary<Guid, WorkspaceSlot> _slots = new();
    private readonly ConcurrentDictionary<Guid, byte> _fenced = new();
    private readonly TaskCompletionSource _restored = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsFenced(Guid workspaceId) => _fenced.ContainsKey(workspaceId);

    public Task StartAsync(CancellationToken cancellationToken) => RestoreAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task RestoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            var fences = await context.WorkspaceFences.AsNoTracking().Select(fence => fence.WorkspaceId).ToListAsync(cancellationToken);
            foreach (var workspace in fences) _fenced[workspace.Value] = 0;
            logger.LogInformation("Restored {FenceCount} workspace fences before serving work.", fences.Count);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Workspace fence restore failed ({ExceptionType}); the durable gate stays closed until it can be read.", exception.GetType().Name);
        }
        finally
        {
            _restored.TrySetResult();
        }
    }

    public async Task<IWorkspaceOperationLease?> TryEnterAsync(TenantId workspaceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        await _restored.Task.WaitAsync(cancellationToken);
        var slot = Slot(workspaceId.Value);
        await slot.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var context = PlatformDbContext.ForTenant(options, new TenantScopeContext(workspaceId));
            if (await FencedAsync(context, workspaceId, cancellationToken))
            {
                _fenced[workspaceId.Value] = 0;
                return null;
            }
            _fenced.TryRemove(workspaceId.Value, out _);
            slot.Active++;
            return new OperationLease(slot);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    public async Task<WorkspaceFenceOutcome> AcquireAsync(TenantId workspaceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        await _restored.Task.WaitAsync(cancellationToken);
        var slot = Slot(workspaceId.Value);
        Task drained;
        DateTimeOffset acquiredAt;
        await slot.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var context = PlatformDbContext.ForTenant(options, new TenantScopeContext(workspaceId));
            if (await FencedAsync(context, workspaceId, cancellationToken))
            {
                _fenced[workspaceId.Value] = 0;
                return WorkspaceFenceOutcome.AlreadyFenced;
            }
            if (await MountAccessEnabledAsync(context, workspaceId, cancellationToken) || slot.MountActive > 0)
                return WorkspaceFenceOutcome.MountAccessActive;
            acquiredAt = time.GetUtcNow();
            var inserted = await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO workspace_fences ("WorkspaceId", "AcquiredAt")
                VALUES ({workspaceId.Value}, {acquiredAt})
                ON CONFLICT DO NOTHING
                """, cancellationToken);
            if (inserted == 0)
            {
                _fenced[workspaceId.Value] = 0;
                return WorkspaceFenceOutcome.AlreadyFenced;
            }
            _fenced[workspaceId.Value] = 0;
            drained = slot.Active == 0 ? Task.CompletedTask : (slot.Drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        finally
        {
            slot.Gate.Release();
        }

        try
        {
            await drained.WaitAsync(moveOptions.DrainTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            await ReleaseOwnedAsync(workspaceId, acquiredAt);
            return WorkspaceFenceOutcome.Busy;
        }
        catch (OperationCanceledException)
        {
            await ReleaseOwnedAsync(workspaceId, acquiredAt);
            throw;
        }
        return WorkspaceFenceOutcome.Acquired;
    }

    public async Task ReleaseAsync(TenantId workspaceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        await using var context = PlatformDbContext.ForTenant(options, new TenantScopeContext(workspaceId));
        await context.WorkspaceFences.Where(fence => fence.WorkspaceId == workspaceId).ExecuteDeleteAsync(cancellationToken);
        _fenced.TryRemove(workspaceId.Value, out _);
    }

    private async Task ReleaseOwnedAsync(TenantId workspaceId, DateTimeOffset acquiredAt)
    {
        await using var context = PlatformDbContext.ForTenant(options, new TenantScopeContext(workspaceId));
        var deleted = await context.WorkspaceFences
            .Where(fence => fence.WorkspaceId == workspaceId && fence.AcquiredAt == acquiredAt)
            .ExecuteDeleteAsync(CancellationToken.None);
        if (deleted > 0) _fenced.TryRemove(workspaceId.Value, out _);
    }

    public async Task EnableMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        var slot = Slot(workspaceId.Value);
        await slot.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var context = PlatformDbContext.ForTenant(options, new TenantScopeContext(workspaceId));
            if (await FencedAsync(context, workspaceId, cancellationToken))
                throw new InvalidOperationException("Direct mount access cannot be enabled while the workspace is fenced.");
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO workspace_mount_access ("WorkspaceId", "EnabledAt")
                VALUES ({workspaceId.Value}, {time.GetUtcNow()})
                ON CONFLICT DO NOTHING
                """, cancellationToken);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    public async Task DisableMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        await using var context = PlatformDbContext.ForTenant(options, new TenantScopeContext(workspaceId));
        await context.WorkspaceMountAccesses.Where(access => access.WorkspaceId == workspaceId).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IWorkspaceMountAccessLease?> TryEnterMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        await _restored.Task.WaitAsync(cancellationToken);
        var slot = Slot(workspaceId.Value);
        await slot.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var context = PlatformDbContext.ForTenant(options, new TenantScopeContext(workspaceId));
            if (await FencedAsync(context, workspaceId, cancellationToken))
            {
                _fenced[workspaceId.Value] = 0;
                return null;
            }
            if (!await MountAccessEnabledAsync(context, workspaceId, cancellationToken)) return null;
            slot.MountActive++;
            return new MountAccessLease(slot);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    private WorkspaceSlot Slot(Guid workspaceId) => _slots.GetOrAdd(workspaceId, _ => new WorkspaceSlot());

    private static Task<bool> FencedAsync(PlatformDbContext context, TenantId workspaceId, CancellationToken cancellationToken) =>
        context.WorkspaceFences.AsNoTracking().AnyAsync(fence => fence.WorkspaceId == workspaceId, cancellationToken);

    private static Task<bool> MountAccessEnabledAsync(PlatformDbContext context, TenantId workspaceId, CancellationToken cancellationToken) =>
        context.WorkspaceMountAccesses.AsNoTracking().AnyAsync(access => access.WorkspaceId == workspaceId, cancellationToken);

    private sealed class WorkspaceSlot
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int Active { get; set; }
        public int MountActive { get; set; }
        public TaskCompletionSource? Drained { get; set; }

        public void CompleteDrain()
        {
            Drained?.TrySetResult();
            Drained = null;
        }
    }

    private sealed class OperationLease(WorkspaceSlot slot) : IWorkspaceOperationLease
    {
        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            await slot.Gate.WaitAsync();
            try
            {
                slot.Active--;
                if (slot.Active == 0) slot.CompleteDrain();
            }
            finally
            {
                slot.Gate.Release();
            }
        }
    }

    private sealed class MountAccessLease(WorkspaceSlot slot) : IWorkspaceMountAccessLease
    {
        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            await slot.Gate.WaitAsync();
            try
            {
                slot.MountActive--;
            }
            finally
            {
                slot.Gate.Release();
            }
        }
    }
}

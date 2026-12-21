using System.Security.Cryptography;
using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Central;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Storage;

public enum WorkspaceMoveOutcome
{
    Started,
    Refused
}

public sealed record WorkspaceMoveStartResult(WorkspaceMoveOutcome Outcome, Guid MoveId = default, string? Code = null);

public enum WorkspaceMoveRetryOutcome
{
    Retried,
    AlreadyCleaned,
    NotFound,
    NotRetryable
}
public sealed class WorkspaceMoveEngine(

    DbContextOptions<PlatformDbContext> options,
    StorageAreaCatalog catalog,
    CentralStorageCapacityClient capacity,
    IWorkspaceOperationGate gate,
    BackupStorageOptions storage,
    TimeProvider time,
    ILogger<WorkspaceMoveEngine> logger)
{
    private const int CopyBufferSize = 81920;
    private static readonly TimeSpan ProgressSaveInterval = TimeSpan.FromSeconds(2);

    public async Task<WorkspaceMoveStartResult> StartAsync(
        TenantId workspaceId, Guid targetAreaId, UserId actor, bool maintenanceConfirmed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        if (!maintenanceConfirmed)
            return await RefuseAsync(workspaceId, targetAreaId, null, actor, WorkspaceMoveCodes.MaintenanceNotConfirmed, null, cancellationToken);
        await catalog.EnsureLoadedAsync(cancellationToken);
        var target = catalog.Areas.FirstOrDefault(area => area.Id == targetAreaId);
        if (target is null)
            return await RefuseAsync(workspaceId, targetAreaId, null, actor, WorkspaceMoveCodes.AreaNotFound, null, cancellationToken);
        if (!target.Enabled)
            return await RefuseAsync(workspaceId, targetAreaId, null, actor, WorkspaceMoveCodes.AreaDisabled, null, cancellationToken);
        if (!catalog.WorkspaceAreaIds.TryGetValue(workspaceId.Value, out var sourceId)
            || catalog.Areas.FirstOrDefault(area => area.Id == sourceId) is not { } source)
            return await RefuseAsync(workspaceId, targetAreaId, null, actor, WorkspaceMoveCodes.StorageUnavailable, null, cancellationToken);
        if (source.Id == target.Id)
            return await RefuseAsync(workspaceId, targetAreaId, source.Id, actor, WorkspaceMoveCodes.SameArea, null, cancellationToken);
        if (ScopeFor(workspaceId) is not { } scope)
            return await RefuseAsync(workspaceId, targetAreaId, source.Id, actor, WorkspaceMoveCodes.StorageUnavailable, null, cancellationToken);
        var sourcePath = WorkspacePath(source, scope);
        var targetPath = WorkspacePath(target, scope);
        if (Directory.Exists(targetPath))
            return await RefuseAsync(workspaceId, targetAreaId, source.Id, actor, WorkspaceMoveCodes.StorageUnavailable, null, cancellationToken);
        var total = DirectorySize(sourcePath);
        var moveId = Guid.NewGuid();

        await using (var context = PlatformOperationsDbContext.Create(options))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            await WorkspaceLockAsync(context, workspaceId, cancellationToken);
            var now = time.GetUtcNow();
            string? refusal = null;
            if (await context.WorkspaceMoves.AnyAsync(move => move.TenantId == workspaceId && move.State != WorkspaceMoveState.Completed && move.State != WorkspaceMoveState.Failed, cancellationToken))
                refusal = WorkspaceMoveCodes.MoveInProgress;
            else if (await context.WorkspaceMoves.AnyAsync(move => move.TenantId == workspaceId
                && move.State == WorkspaceMoveState.Failed && move.CleanupState != WorkspaceMoveCleanupState.Done, cancellationToken))
                refusal = WorkspaceMoveCodes.PreviousMoveUncleaned;
            else if (await HasRunningAttemptAsync(context, workspaceId, cancellationToken))
                refusal = WorkspaceMoveCodes.WorkspaceBusy;
            else if (await HasOpenUploadAsync(context, workspaceId, cancellationToken))
                refusal = WorkspaceMoveCodes.WorkspaceBusy;
            else if (await context.WorkspaceMountAccesses.AnyAsync(access => access.WorkspaceId == workspaceId, cancellationToken))
                refusal = WorkspaceMoveCodes.MountAccessActive;
            else if (!capacity.TryReserveMove(moveId, target.Id, total))
                refusal = WorkspaceMoveCodes.InsufficientSpace;
            if (refusal is not null)
            {
                context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.StorageMoveRequested,
                    workspaceId, "workspace", workspaceId.ToString(), RefusalDetails(workspaceId, source.Id, target.Id, refusal, total)));
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Refused(refusal);
            }

            var move = new WorkspaceMove(moveId, workspaceId, source.Id, target.Id, StagingIdentity(moveId), total, now);
            context.WorkspaceMoves.Add(move);
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.StorageMoveRequested,
                workspaceId, "workspace_move", move.Id.ToString("D"), Details(move, "requested")));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                capacity.ReleaseMoveReservation(moveId);
                throw;
            }
        }

        var fence = await gate.AcquireAsync(workspaceId, cancellationToken);
        if (fence != WorkspaceFenceOutcome.Acquired)
        {
            capacity.ReleaseMoveReservation(moveId);
            await RollbackAsync(moveId, fence == WorkspaceFenceOutcome.MountAccessActive
                ? WorkspaceMoveCodes.MountAccessActive
                : WorkspaceMoveCodes.WorkspaceBusy, cancellationToken);
            return Refused(fence == WorkspaceFenceOutcome.MountAccessActive
                ? WorkspaceMoveCodes.MountAccessActive
                : WorkspaceMoveCodes.WorkspaceBusy, moveId);
        }
        return new(WorkspaceMoveOutcome.Started, moveId);
    }

    public async Task<bool> ProcessAsync(Guid moveId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var move = await context.WorkspaceMoves.AsNoTracking().SingleOrDefaultAsync(item => item.Id == moveId, cancellationToken);
        if (move is null || move.IsTerminal) return false;
        var firstAttempt = move.AttemptCount == 0;
        await context.WorkspaceMoves.Where(item => item.Id == moveId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.AttemptCount, item => item.AttemptCount + 1)
                .SetProperty(item => item.UpdatedAt, time.GetUtcNow()), cancellationToken);
        if (firstAttempt)
        {
            context.RecordAudit(AuditEvent.Record(time.GetUtcNow(), UserId.System, AuditActorKind.System, AuditActions.StorageMoveStarted,
                move.TenantId, "workspace_move", move.Id.ToString("D"), Details(move, "started")));
            await context.SaveChangesAsync(cancellationToken);
        }

        try
        {
            return move.State switch
            {
                WorkspaceMoveState.Pending => await BeginCopyAsync(moveId, cancellationToken),
                WorkspaceMoveState.Copying => await CopyAsync(moveId, cancellationToken),
                WorkspaceMoveState.Verifying => await VerifyAsync(moveId, cancellationToken),
                WorkspaceMoveState.Committing => await CommitAsync(moveId, cancellationToken),
                WorkspaceMoveState.Cleaning => await CleanupAsync(moveId, cancellationToken),
                _ => false
            };
        }
        catch (MoveFailure failure)
        {
            await RollbackAsync(moveId, failure.Code, cancellationToken);
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Workspace move {MoveId} failed in {State} ({ExceptionType}).", moveId, move.State, exception.GetType().Name);
            var code = move.State switch
            {
                WorkspaceMoveState.Copying => WorkspaceMoveCodes.CopyFailed,
                WorkspaceMoveState.Verifying => WorkspaceMoveCodes.VerificationFailed,
                WorkspaceMoveState.Committing => WorkspaceMoveCodes.CommitFailed,
                _ => WorkspaceMoveCodes.CleanupFailed
            };
            await RollbackAsync(moveId, code, cancellationToken);
            return false;
        }
    }

    public async Task<int> RestoreAsync(CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var active = await context.WorkspaceMoves.AsNoTracking()
            .Where(move => move.State != WorkspaceMoveState.Completed && move.State != WorkspaceMoveState.Failed)
            .OrderBy(move => move.CreatedAt)
            .ToListAsync(cancellationToken);
        foreach (var move in active)
        {
            capacity.RestoreMoveReservation(move.Id, move.TargetAreaId, move.ReservedBytes);
            if (move.NeedsFence) await gate.AcquireAsync(move.TenantId, cancellationToken);
        }
        return active.Count;
    }

    public async Task<WorkspaceMove?> FindAsync(Guid moveId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.WorkspaceMoves.AsNoTracking().SingleOrDefaultAsync(item => item.Id == moveId, cancellationToken);
    }

    public async Task<WorkspaceMoveRetryOutcome> RetryCleanupAsync(Guid moveId, UserId actor, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var move = await context.WorkspaceMoves.SingleOrDefaultAsync(item => item.Id == moveId, cancellationToken);
        if (move is null) return WorkspaceMoveRetryOutcome.NotFound;
        if (move.State == WorkspaceMoveState.Completed && move.CleanupState == WorkspaceMoveCleanupState.Done)
            return WorkspaceMoveRetryOutcome.AlreadyCleaned;
        if (move.State != WorkspaceMoveState.Cleaning || move.CleanupState != WorkspaceMoveCleanupState.Failed)
            return WorkspaceMoveRetryOutcome.NotRetryable;
        var now = time.GetUtcNow();
        move.Enter(WorkspaceMoveState.Cleaning, "cleanup", now);
        move.CleanupStarted(now);
        context.RecordAudit(AuditEvent.Record(now, actor, actor == UserId.System ? AuditActorKind.System : AuditActorKind.PlatformAdmin,
            AuditActions.StorageMoveCleanupRetried, move.TenantId, "workspace_move", move.Id.ToString("D"), Details(move, "cleanup_retried")));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return WorkspaceMoveRetryOutcome.Retried;
    }

    private async Task<bool> BeginCopyAsync(Guid moveId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var move = await context.WorkspaceMoves.SingleAsync(item => item.Id == moveId, cancellationToken);
        if (move.NeedsFence)
        {
            var fence = await gate.AcquireAsync(move.TenantId, cancellationToken);
            if (fence is WorkspaceFenceOutcome.Busy or WorkspaceFenceOutcome.MountAccessActive)
                throw new MoveFailure(fence == WorkspaceFenceOutcome.MountAccessActive
                    ? WorkspaceMoveCodes.MountAccessActive
                    : WorkspaceMoveCodes.WorkspaceBusy);
        }
        var scope = ScopeFor(move.TenantId) ?? throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
        var (source, target) = await AreasAsync(move, cancellationToken);
        var measured = DirectorySize(WorkspacePath(source, scope));
        var previous = move.TotalBytes;
        if (measured > previous)
        {
            if (!capacity.TryReserveMoveExtra(move.Id, measured - previous))
                throw new MoveFailure(WorkspaceMoveCodes.InsufficientSpace);
            move.RebaseTotal(measured, time.GetUtcNow());
        }
        else if (measured < previous)
        {
            move.RebaseTotal(measured, time.GetUtcNow());
            capacity.ReleaseMoveReservationBytes(move.Id, previous - measured);
        }
        move.Enter(WorkspaceMoveState.Copying, "copy", time.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<bool> CopyAsync(Guid moveId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var move = await context.WorkspaceMoves.SingleAsync(item => item.Id == moveId, cancellationToken);
        var (source, target) = await AreasAsync(move, cancellationToken);
        var scope = ScopeFor(move.TenantId) ?? throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
        var sourcePath = WorkspacePath(source, scope);
        var stagingPath = StagingPath(target, move);
        Directory.CreateDirectory(stagingPath);
        var checksums = await RecordedChecksumsAsync(context, move.TenantId, cancellationToken);

        var files = Directory.Exists(sourcePath)
            ? Directory.EnumerateFiles(sourcePath, "*", SearchOption.AllDirectories).ToList()
            : [];
        long staged = 0;
        foreach (var file in files)
        {
            var destination = Path.Combine(stagingPath, RelativeKey(sourcePath, file));
            if (!File.Exists(destination)) continue;
            var length = new FileInfo(file).Length;
            if (new FileInfo(destination).Length == length) staged += length;
            else File.Delete(destination);
        }
        capacity.SetMoveReservation(move.Id, move.TotalBytes - staged);
        long copied = staged;
        var savedAt = DateTimeOffset.UtcNow;
        if (Directory.Exists(sourcePath))
        {
            foreach (var directory in Directory.EnumerateDirectories(sourcePath, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(stagingPath, Path.GetRelativePath(sourcePath, directory)));
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = RelativeKey(sourcePath, file);
                var destination = Path.Combine(stagingPath, relative);
                var length = new FileInfo(file).Length;
                var sourceHash = await HashAsync(file, cancellationToken);
                if (File.Exists(destination) && new FileInfo(destination).Length == length
                    && string.Equals(await HashAsync(destination, cancellationToken), sourceHash, StringComparison.OrdinalIgnoreCase))
                {
                    copied += length;
                    if (!capacity.ReduceMoveReservation(move.Id, length)) throw new MoveFailure(WorkspaceMoveCodes.InsufficientSpace);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    var written = await CopyHashedAsync(file, destination, cancellationToken);
                    var readBack = await HashAsync(destination, cancellationToken);
                    if (!string.Equals(written, readBack, StringComparison.OrdinalIgnoreCase)
                        || new FileInfo(destination).Length != length)
                        throw new MoveFailure(WorkspaceMoveCodes.VerificationFailed);
                    if (checksums.TryGetValue(relative, out var recorded)
                        && !string.Equals(recorded, sourceHash, StringComparison.OrdinalIgnoreCase))
                        throw new MoveFailure(WorkspaceMoveCodes.VerificationFailed);
                    copied += length;
                    if (!capacity.ReduceMoveReservation(move.Id, length)) throw new MoveFailure(WorkspaceMoveCodes.InsufficientSpace);
                }
                var now = time.GetUtcNow();
                move.RecordProgress(copied, move.VerifiedBytes, move.TotalBytes - copied, now);
                if (now - savedAt >= ProgressSaveInterval)
                {
                    await context.SaveChangesAsync(cancellationToken);
                    savedAt = now;
                }
            }
        }
        move.RecordProgress(copied, move.VerifiedBytes, move.TotalBytes - copied, time.GetUtcNow());
        move.Enter(WorkspaceMoveState.Verifying, "verify", time.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<bool> VerifyAsync(Guid moveId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var move = await context.WorkspaceMoves.SingleAsync(item => item.Id == moveId, cancellationToken);
        var (source, target) = await AreasAsync(move, cancellationToken);
        var scope = ScopeFor(move.TenantId) ?? throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
        var sourcePath = WorkspacePath(source, scope);
        var targetPath = WorkspacePath(target, scope);
        var stagingPath = StagingPath(target, move);
        var published = Directory.Exists(targetPath) && !Directory.Exists(stagingPath);
        var verifiedPath = published ? targetPath : stagingPath;
        if (!published && !Directory.Exists(stagingPath)) Directory.CreateDirectory(stagingPath);
        var checksums = await RecordedChecksumsAsync(context, move.TenantId, cancellationToken);
        long verified = 0;
        if (Directory.Exists(sourcePath))
        {
            foreach (var file in Directory.EnumerateFiles(sourcePath, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = RelativeKey(sourcePath, file);
                var staged = Path.Combine(verifiedPath, relative);
                if (!File.Exists(staged)) throw new MoveFailure(WorkspaceMoveCodes.VerificationFailed);
                var length = new FileInfo(file).Length;
                if (new FileInfo(staged).Length != length) throw new MoveFailure(WorkspaceMoveCodes.VerificationFailed);
                var sourceHash = await HashAsync(file, cancellationToken);
                var stagedHash = await HashAsync(staged, cancellationToken);
                if (!string.Equals(sourceHash, stagedHash, StringComparison.OrdinalIgnoreCase))
                    throw new MoveFailure(WorkspaceMoveCodes.VerificationFailed);
                if (checksums.TryGetValue(relative, out var recorded)
                    && (!string.Equals(recorded, sourceHash, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(recorded, stagedHash, StringComparison.OrdinalIgnoreCase)))
                    throw new MoveFailure(WorkspaceMoveCodes.VerificationFailed);
                verified += length;
                move.RecordProgress(move.TotalBytes, verified, move.ReservedBytes, time.GetUtcNow());
            }
        }
        if (!published)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            if (Directory.Exists(targetPath)) throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
            Directory.Move(stagingPath, targetPath);
        }
        if (move.PublishedAt is null) move.MarkPublished(time.GetUtcNow());
        move.Enter(WorkspaceMoveState.Committing, "commit", time.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<bool> CommitAsync(Guid moveId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await WorkspaceLockAsync(context, (await context.WorkspaceMoves.AsNoTracking().Where(item => item.Id == moveId)
            .Select(item => item.TenantId).SingleAsync(cancellationToken)), cancellationToken);
        var move = await context.WorkspaceMoves.SingleAsync(item => item.Id == moveId, cancellationToken);
        var binding = await context.WorkspaceStorageBindings.SingleOrDefaultAsync(item => item.TenantId == move.TenantId, cancellationToken)
            ?? throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
        var now = time.GetUtcNow();
        if (binding.StorageAreaId == move.TargetAreaId)
        {
            if (move.CommittedAt is null) move.Commit(now);
        }
        else if (binding.StorageAreaId == move.SourceAreaId)
        {
            if (move.PublishedAt is null) throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
            binding.Assign(move.TargetAreaId, now);
            move.Commit(now);
            context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.StorageMoveCommitted,
                move.TenantId, "workspace_move", move.Id.ToString("D"), Details(move, "committed")));
        }
        else
        {
            throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        try
        {
            await catalog.RefreshAsync(cancellationToken);
            await gate.ReleaseAsync(move.TenantId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Workspace move {MoveId} committed but its catalog refresh or fence release failed ({ExceptionType}).",
                moveId, exception.GetType().Name);
        }
        return true;
    }

    private async Task<bool> CleanupAsync(Guid moveId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var move = await context.WorkspaceMoves.SingleAsync(item => item.Id == moveId, cancellationToken);
        var binding = await context.WorkspaceStorageBindings.AsNoTracking()
            .SingleOrDefaultAsync(item => item.TenantId == move.TenantId, cancellationToken);
        if (binding is null || binding.StorageAreaId != move.TargetAreaId)
            throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
        var (source, _) = await AreasAsync(move, cancellationToken);
        var scope = ScopeFor(move.TenantId) ?? throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
        var sourcePath = WorkspacePath(source, scope);

        move.CleanupStarted(time.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken);
        try
        {
            if (Directory.Exists(sourcePath)) Directory.Delete(sourcePath, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new MoveFailure(WorkspaceMoveCodes.CleanupFailed);
        }
        move.Complete(time.GetUtcNow());
        capacity.ReleaseMoveReservation(move.Id);
        context.RecordAudit(AuditEvent.Record(time.GetUtcNow(), UserId.System, AuditActorKind.System, AuditActions.StorageMoveCompleted,
            move.TenantId, "workspace_move", move.Id.ToString("D"), Details(move, "completed")));
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task RollbackAsync(Guid moveId, string code, CancellationToken cancellationToken)
    {
        try
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            var move = await context.WorkspaceMoves.SingleOrDefaultAsync(item => item.Id == moveId, cancellationToken);
            if (move is null || move.IsTerminal) return;
            if (move.CommittedAt is not null)
            {
                await RecordCleanupFailureAsync(moveId, code, cancellationToken);
                return;
            }
            var scope = ScopeFor(move.TenantId);
            try
            {
                var (_, target) = await AreasAsync(move, cancellationToken);
                if (scope is not null)
                {
                    DeleteDirectory(StagingPath(target, move));
                    var targetPath = WorkspacePath(target, scope);
                    var binding = await context.WorkspaceStorageBindings.AsNoTracking()
                        .SingleOrDefaultAsync(item => item.TenantId == move.TenantId, cancellationToken);
                    if (move.PublishedAt is not null && binding?.StorageAreaId != target.Id) DeleteDirectory(targetPath);
                }
            }
            catch (MoveFailure)
            {
                logger.LogWarning("Workspace move {MoveId} could not reclaim its staging because a storage area is missing.", moveId);
            }
            move.Rollback(code, time.GetUtcNow());
            capacity.ReleaseMoveReservation(move.Id);
            context.RecordAudit(AuditEvent.Record(time.GetUtcNow(), UserId.System, AuditActorKind.System, AuditActions.StorageMoveFailed,
                move.TenantId, "workspace_move", move.Id.ToString("D"), Details(move, code)));
            await context.SaveChangesAsync(cancellationToken);
            await gate.ReleaseAsync(move.TenantId, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DbUpdateException)
        {
            logger.LogWarning("Workspace move {MoveId} rollback recorded a pending failure ({ExceptionType}).", moveId, exception.GetType().Name);
        }
    }

    private async Task RecordCleanupFailureAsync(Guid moveId, string code, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var move = await context.WorkspaceMoves.SingleOrDefaultAsync(item => item.Id == moveId, cancellationToken);
        if (move is null || move.IsTerminal) return;
        move.Enter(WorkspaceMoveState.Cleaning, "cleanup", time.GetUtcNow());
        move.CleanupFailed(code == WorkspaceMoveCodes.CleanupFailed ? code : WorkspaceMoveCodes.CleanupFailed, time.GetUtcNow());
        context.RecordAudit(AuditEvent.Record(time.GetUtcNow(), UserId.System, AuditActorKind.System, AuditActions.StorageMoveCleanupFailed,
            move.TenantId, "workspace_move", move.Id.ToString("D"), Details(move, WorkspaceMoveCodes.CleanupFailed)));
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<(StorageAreaEntry Source, StorageAreaEntry Target)> AreasAsync(WorkspaceMove move, CancellationToken cancellationToken)
    {
        await catalog.EnsureLoadedAsync(cancellationToken);
        var source = catalog.Areas.FirstOrDefault(area => area.Id == move.SourceAreaId);
        var target = catalog.Areas.FirstOrDefault(area => area.Id == move.TargetAreaId);
        if (source is null || target is null) throw new MoveFailure(WorkspaceMoveCodes.StorageUnavailable);
        return (source, target);
    }

    private string? ScopeFor(TenantId workspaceId) => storage.Central?.ScopeFor(workspaceId.Value);

    private static string WorkspacePath(StorageAreaEntry area, string scope) =>
        Path.Combine(area.RootDirectory, CentralStorageProvider.TenantsDirectory, scope);

    private static string StagingIdentity(Guid moveId) => Path.Combine(".workspace-moves", moveId.ToString("N"));

    private string StagingPath(StorageAreaEntry target, WorkspaceMove move) =>
        Path.Combine(target.RootDirectory, move.StagingIdentity);

    private static string RelativeKey(string root, string file) =>
        Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');

    private static long DirectorySize(string path)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            total = checked(total + new FileInfo(file).Length);
        return total;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[CopyBufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            hash.AppendData(buffer, 0, read);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<string> CopyHashedAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[CopyBufferSize];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        await output.FlushAsync(cancellationToken);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<Dictionary<string, string>> RecordedChecksumsAsync(
        PlatformDbContext context, TenantId workspaceId, CancellationToken cancellationToken)
    {
        var rows = await (from replica in context.BackupReplicas.AsNoTracking()
                          join connection in context.StorageConnections.AsNoTracking()
                              on new { replica.StorageConnectionId, replica.TenantId } equals new { StorageConnectionId = connection.Id, connection.TenantId }
                          where replica.TenantId == workspaceId && connection.ProviderType == StorageProviderTypes.Central
                          select new { replica.Key, replica.Checksum }).ToListAsync(cancellationToken);
        return rows.GroupBy(row => row.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Checksum, StringComparer.Ordinal);
    }

    private static Task<bool> HasRunningAttemptAsync(PlatformDbContext context, TenantId workspaceId, CancellationToken cancellationToken) =>
        context.Database.SqlQuery<int>($"""
            SELECT (
                (SELECT count(*) FROM backup_run_attempts WHERE "TenantId" = {workspaceId.Value} AND "Status" IN (2, 3))
                + (SELECT count(*) FROM restore_attempts WHERE "TenantId" = {workspaceId.Value} AND "Status" IN ('Pending', 'Leased', 'Running'))
            )::int AS "Value"
            """).Select(value => value > 0).SingleAsync(cancellationToken);

    private static Task<bool> HasOpenUploadAsync(PlatformDbContext context, TenantId workspaceId, CancellationToken cancellationToken) =>
        context.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM central_upload_sessions
            WHERE "TenantId" = {workspaceId.Value} AND "State" IN ('Open', 'Publishing')
            """).Select(value => value > 0).SingleAsync(cancellationToken);

    private static Task WorkspaceLockAsync(PlatformDbContext context, TenantId workspaceId, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({workspaceId.Value}::text, 0))", cancellationToken);

    private static Dictionary<string, object?> Details(WorkspaceMove move, string outcome) => new()
    {
        ["workspaceId"] = move.TenantId.ToString(),
        ["sourceAreaId"] = move.SourceAreaId.ToString("D"),
        ["targetAreaId"] = move.TargetAreaId.ToString("D"),
        ["bytes"] = move.TotalBytes,
        ["copiedBytes"] = move.CopiedBytes,
        ["outcome"] = outcome
    };

    private async Task<WorkspaceMoveStartResult> RefuseAsync(
        TenantId workspaceId, Guid targetAreaId, Guid? sourceAreaId, UserId actor, string code, long? bytes,
        CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        context.RecordAudit(AuditEvent.Record(time.GetUtcNow(), actor, AuditActorKind.PlatformAdmin, AuditActions.StorageMoveRequested,
            workspaceId, "workspace", workspaceId.ToString(), RefusalDetails(workspaceId, sourceAreaId, targetAreaId, code, bytes)));
        await context.SaveChangesAsync(cancellationToken);
        return Refused(code);
    }

    private static Dictionary<string, object?> RefusalDetails(
        TenantId workspaceId, Guid? sourceAreaId, Guid targetAreaId, string code, long? bytes)
    {
        var details = new Dictionary<string, object?>
        {
            ["workspaceId"] = workspaceId.ToString(),
            ["targetAreaId"] = targetAreaId.ToString("D"),
            ["outcome"] = "refused",
            ["code"] = code
        };
        if (sourceAreaId is { } source) details["sourceAreaId"] = source.ToString("D");
        if (bytes is { } value) details["bytes"] = value;
        return details;
    }

    private static WorkspaceMoveStartResult Refused(string code, Guid moveId = default) =>
        new(WorkspaceMoveOutcome.Refused, moveId, code);

    private sealed class MoveFailure(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }
}

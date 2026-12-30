using System.Text.Json;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Storage;
using BackupPlatform.Notifications;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Storage;

public sealed class PostgreSqlStorageCapacityTaskQueue(DbContextOptions<PlatformDbContext> options,
    AgentConnectivityOptions connectivity, NotificationEngine notifications, TimeProvider time) : IStorageCapacityTaskQueue
{
    public async Task<bool> CanUseSnapshotAsync(TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = PlatformOperationsDbContext.Create(options);
        var connection = await db.StorageConnections.AsNoTracking().SingleOrDefaultAsync(c => c.TenantId == tenantId && c.Id == connectionId, cancellationToken);
        return connection is not null && await StorageCapacityAgentRouting.CanUseSnapshotAsync(db, connection, now, connectivity, cancellationToken);
    }

    public async Task<StorageCapacityResponse> EnqueueAsync(TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = PlatformOperationsDbContext.Create(options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, tenantId, connectionId, cancellationToken);
        var pending = await PendingAsync(db, tenantId, connectionId, now, cancellationToken);
        var connection = await db.StorageConnections.SingleOrDefaultAsync(c => c.Id == connectionId && c.TenantId == tenantId, cancellationToken);
        var agents = connection is null ? [] : await StorageCapacityAgentRouting.ResolveAsync(db, connection, now, connectivity, cancellationToken);
        if (pending.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return pending.FirstOrDefault(t => agents.Contains(t.AgentId)) is { } online ? Pending(online) : Unavailable(connectionId, now, pending[0].Id);
        }
        StorageCapacityResponse response;
        if (agents.Count == 0)
        {
            var snapshot = StorageCapacitySnapshot.UnavailableResult(tenantId, connectionId, now, "No authorized compatible online agent is available.");
            await PostgreSqlStorageCapacitySnapshotStore.SaveInTransactionAsync(db, snapshot, notifications, time, cancellationToken);
            response = StorageCapacityResponse.From(snapshot);
        }
        else
        {
            var round = Guid.NewGuid();
            var tasks = agents.Select(agent => new StorageCapacityTask(tenantId, connectionId, agent, now, round)).ToList();
            db.StorageCapacityTasks.AddRange(tasks);
            response = Pending(tasks[0]);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return response;
    }

    public async Task<StorageCapacityResponse?> RefreshPendingAsync(TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = PlatformOperationsDbContext.Create(options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, tenantId, connectionId, cancellationToken);
        var pending = await PendingAsync(db, tenantId, connectionId, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return pending.Count == 0 ? null : Pending(pending[0]);
    }

    public async Task<StorageCapacityResponse?> GetPendingAsync(TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = PlatformOperationsDbContext.Create(options);
        var tasks = await db.StorageCapacityTasks.AsNoTracking().Where(t => t.TenantId == tenantId && t.ConnectionId == connectionId && t.CompletedAt == null)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(cancellationToken);
        if (tasks.Count == 0) return null;
        var connection = await db.StorageConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == connectionId && c.TenantId == tenantId, cancellationToken);
        IReadOnlyList<Guid> agents = connection is null ? [] : await StorageCapacityAgentRouting.ResolveAsync(db, connection, now, connectivity, cancellationToken);
        StorageCapacityTask? retained = null;
        foreach (var task in tasks)
        {
            if (!await IsPendingAsync(db, task, now, cancellationToken)) continue;
            retained ??= task;
            if (agents.Contains(task.AgentId)) return Pending(task);
        }
        return new StorageCapacityResponse
        {
            ConnectionId = connectionId, Status = StorageCapacityStatus.CapacityUnavailable, ReportedAt = now, TaskId = retained?.Id,
            ErrorMessage = "Capacity probe expired or its authorized agent is unavailable."
        };
    }

    public async Task<CapacityProbeTaskRequest?> ClaimAsync(AgentIdentity identity, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = PlatformOperationsDbContext.Create(options);
        var connectionIds = await db.StorageCapacityTasks.AsNoTracking()
            .Where(t => t.TenantId == identity.TenantId && t.AgentId == identity.AgentId.Value && t.CompletedAt == null)
            .OrderBy(t => t.CreatedAt).Select(t => t.ConnectionId).Take(32).ToListAsync(cancellationToken);
        foreach (var connectionId in connectionIds)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await LockAsync(db, identity.TenantId, connectionId, cancellationToken);
            var task = (await PendingAsync(db, identity.TenantId, connectionId, now, cancellationToken)).SingleOrDefault(t => t.AgentId == identity.AgentId.Value);
            var connection = await db.StorageConnections.SingleOrDefaultAsync(c => c.Id == connectionId && c.TenantId == identity.TenantId, cancellationToken);
            CapacityProbeTaskRequest? request = null;
            if (task is not null && task.AgentId == identity.AgentId.Value && (task.LeaseExpiresAt is null || task.LeaseExpiresAt <= now)
                && connection is not null
                && (await StorageCapacityAgentRouting.ResolveAsync(db, connection, now, connectivity, cancellationToken)).Contains(identity.AgentId.Value))
            {
                task.Claim(now, connection.UpdatedAt);
                request = new CapacityProbeTaskRequest
                {
                    TaskId = task.Id, ConnectionId = task.ConnectionId, TenantId = identity.TenantId.Value, AgentId = task.AgentId,
                    LeaseToken = task.LeaseToken!.Value, LeaseExpiresAt = task.LeaseExpiresAt!.Value,
                    ProviderType = connection.ProviderType, Configuration = connection.Configuration
                };
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (request is not null) return request;
        }
        return null;
    }

    public async Task<bool> IsLiveAsync(AgentIdentity identity, Guid taskId, Guid token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = PlatformOperationsDbContext.Create(options);
        var task = await db.StorageCapacityTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId && t.TenantId == identity.TenantId, cancellationToken);
        return task is not null && await IsLiveAsync(db, identity, task, token, now, cancellationToken);
    }

    public async Task<BackupMutationResult> CompleteAsync(AgentIdentity identity, Guid taskId, CapacityProbeCompletionRequest request,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = PlatformOperationsDbContext.Create(options);
        var connectionId = await db.StorageCapacityTasks.Where(t => t.Id == taskId && t.TenantId == identity.TenantId)
            .Select(t => (Guid?)t.ConnectionId).SingleOrDefaultAsync(cancellationToken);
        if (connectionId is null) return BackupMutationResult.NotFound;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, identity.TenantId, connectionId.Value, cancellationToken);
        var task = await db.StorageCapacityTasks.SingleOrDefaultAsync(t => t.Id == taskId && t.TenantId == identity.TenantId, cancellationToken);
        if (task is null) return BackupMutationResult.NotFound;
        if (request.Result is null) return BackupMutationResult.Conflict;
        var result = request.Result with { ErrorMessage = null };
        if (task.AgentId != identity.AgentId.Value || task.LeaseToken != request.LeaseToken || request.LeaseToken == Guid.Empty
            || result.TaskId != taskId || result.ConnectionId != task.ConnectionId || !Valid(result)) return BackupMutationResult.Conflict;
        var json = JsonSerializer.Serialize(result);
        if (task.CompletedAt is not null) return task.CompletionJson is { } saved && JsonSerializer.Deserialize<CapacityProbeTaskResult>(saved) == result ? BackupMutationResult.Accepted : BackupMutationResult.Conflict;
        if (!await IsLiveAsync(db, identity, task, request.LeaseToken, now, cancellationToken)) return BackupMutationResult.Conflict;
        task.Complete(now, json);
        await SettleRoundAsync(db, task, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return BackupMutationResult.Accepted;
    }

    private async Task<IReadOnlyList<StorageCapacityTask>> PendingAsync(PlatformDbContext db, TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tasks = await db.StorageCapacityTasks.Where(t => t.TenantId == tenantId && t.ConnectionId == connectionId && t.CompletedAt == null)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(cancellationToken);
        var live = new List<StorageCapacityTask>();
        var closed = new List<StorageCapacityTask>();
        foreach (var task in tasks)
        {
            if (await IsPendingAsync(db, task, now, cancellationToken)) live.Add(task);
            else
            {
                task.Complete(now, null);
                closed.Add(task);
            }
        }
        foreach (var task in closed.Where(task => live.All(other => other.RoundId != task.RoundId)).DistinctBy(task => task.RoundId))
            await SettleRoundAsync(db, task, now, cancellationToken);
        return live;
    }

    private async Task SettleRoundAsync(PlatformDbContext db, StorageCapacityTask finished, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var round = await db.StorageCapacityTasks.Where(t => t.TenantId == finished.TenantId && t.ConnectionId == finished.ConnectionId && t.RoundId == finished.RoundId)
            .ToListAsync(cancellationToken);
        if (round.Any(t => t.CompletedAt is null)) return;
        var results = round.Where(t => t.CompletionJson is not null).OrderBy(t => t.CompletedAt).ThenBy(t => t.Id)
            .Select(t => JsonSerializer.Deserialize<CapacityProbeTaskResult>(t.CompletionJson!)!).ToList();
        if (results.Count == 0) return;
        var measured = results.Where(r => r.Succeeded).MinBy(r => r.FreeBytes);
        var snapshot = measured is not null
            ? StorageCapacitySnapshot.AvailableResult(finished.TenantId, finished.ConnectionId, measured.TotalBytes, measured.UsedBytes, measured.FreeBytes, now)
            : StorageCapacitySnapshot.UnavailableResult(finished.TenantId, finished.ConnectionId, now, results[0].ErrorCode);
        await PostgreSqlStorageCapacitySnapshotStore.SaveInTransactionAsync(db, snapshot, notifications, time, cancellationToken);
    }

    private async Task<bool> IsLiveAsync(PlatformDbContext db, AgentIdentity identity, StorageCapacityTask task, Guid token,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (task.CompletedAt is not null || task.AgentId != identity.AgentId.Value || task.LeaseToken != token || token == Guid.Empty
            || task.LeaseExpiresAt <= now || task.ExpiresAt <= now) return false;
        var connection = await db.StorageConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == task.ConnectionId && c.TenantId == identity.TenantId, cancellationToken);
        return connection is not null && connection.UpdatedAt == task.ConnectionUpdatedAt
            && (await StorageCapacityAgentRouting.ResolveAsync(db, connection, now, connectivity, cancellationToken)).Contains(task.AgentId);
    }

    private async Task<bool> IsPendingAsync(PlatformDbContext db, StorageCapacityTask task, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (task.ExpiresAt <= now || task.Attempts >= 3 && task.LeaseExpiresAt <= now) return false;
        var connection = await db.StorageConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == task.ConnectionId && c.TenantId == task.TenantId, cancellationToken);
        return connection is not null
            && await StorageCapacityAgentRouting.IsEligibleAsync(db, connection, task.AgentId, now, connectivity, cancellationToken);
    }

    private static Task LockAsync(PlatformDbContext db, TenantId tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"capacity:{tenantId.Value:N}:{connectionId:N}"}, 0))", cancellationToken);

    private static StorageCapacityResponse Pending(StorageCapacityTask task) => new()
    {
        ConnectionId = task.ConnectionId, TaskId = task.Id, Status = "Pending", ReportedAt = task.CreatedAt
    };

    private static StorageCapacityResponse Unavailable(Guid connectionId, DateTimeOffset now, Guid? taskId = null) => new()
    {
        ConnectionId = connectionId, Status = StorageCapacityStatus.CapacityUnavailable, ReportedAt = now, TaskId = taskId,
        ErrorMessage = "No authorized compatible online agent is available."
    };

    private static bool Valid(CapacityProbeTaskResult result) => result.Succeeded
        ? result.TotalBytes is > 0 && result.UsedBytes is >= 0 && result.FreeBytes is >= 0
            && result.UsedBytes <= result.TotalBytes && result.FreeBytes <= result.TotalBytes
            && result.UsedBytes == result.TotalBytes - result.FreeBytes && result.ErrorCode is null && result.ErrorMessage is null
        : result.TotalBytes is null && result.UsedBytes is null && result.FreeBytes is null
            && result.ErrorCode is CapacityProbeFailureCodes.CapacityUnavailable or CapacityProbeFailureCodes.TargetNotFound
                or CapacityProbeFailureCodes.InvalidConfiguration or CapacityProbeFailureCodes.AuthenticationFailed or CapacityProbeFailureCodes.ConnectionFailed;
}

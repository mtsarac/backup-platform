using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Discovery;
using BackupPlatform.Contracts.Discovery;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Discovery;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Discovery;

public sealed class PostgreSqlDiscoveryPlatformStore(DbContextOptions<PlatformDbContext> options) : IDiscoveryPlatformStore
{
    private const int ScanTimeoutSeconds = 120;

    private PlatformOperationsDbContext Open() => PlatformOperationsDbContext.Create(options);

    public async Task<string?> GetDueReasonAsync(AgentIdentity caller, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open();
        var state = await context.DiscoveryAgentStates.AsNoTracking()
            .SingleOrDefaultAsync(row => row.TenantId == caller.TenantId && row.AgentId == caller.AgentId, cancellationToken);
        if (state is not null)
        {
            var due = state.DueReason(now, DiscoveryScanReasons.Periodic);
            return due is not null && due != DiscoveryScanReasons.Manual && await AgentBusyAsync(context, caller.TenantId, caller.AgentId, now, cancellationToken) ? null : due;
        }
        context.DiscoveryAgentStates.Add(DiscoveryAgentState.CreateInitial(caller.TenantId, caller.AgentId, DiscoveryScanReasons.Initial, now));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (BackupRunQueries.IsUniqueViolation(exception))
        {
        }
        return await AgentBusyAsync(context, caller.TenantId, caller.AgentId, now, cancellationToken) ? null : DiscoveryScanReasons.Initial;
    }

    public async Task<AgentDiscoveryPlan?> ClaimAsync(AgentIdentity caller, Guid scanId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await DiscoveryStoreShared.LockAgentAsync(context, caller.TenantId, caller.AgentId, cancellationToken))
        {
            return null;
        }
        var state = await context.DiscoveryAgentStates.SingleOrDefaultAsync(row => row.TenantId == caller.TenantId && row.AgentId == caller.AgentId, cancellationToken);
        if (state is null || !state.TryClaim(now, scanId, DiscoveryScanReasons.Periodic, out var reason))
        {
            return null;
        }
        if (reason != DiscoveryScanReasons.Manual && await AgentBusyAsync(context, caller.TenantId, caller.AgentId, now, cancellationToken))
        {
            return null;
        }
        var onlyInstanceKey = state.TakeRequestedInstanceKey();
        var bindings = await context.DiscoveredInstances.AsNoTracking()
            .Where(instance => instance.TenantId == caller.TenantId && instance.AgentId == caller.AgentId
                && (instance.CredentialReference != null || instance.IntegratedSecurity))
            .OrderBy(instance => instance.InstanceKey)
            .Select(instance => new AgentDiscoveryBinding
            {
                InstanceKey = instance.InstanceKey,
                Engine = instance.Engine,
                CredentialReference = instance.CredentialReference,
                IntegratedSecurity = instance.IntegratedSecurity,
                Encrypt = instance.Encrypt,
                TrustServerCertificate = instance.TrustServerCertificate
            })
            .ToListAsync(cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AgentDiscoveryPlan
        {
            ScanId = scanId,
            Reason = reason,
            IncludeDocker = state.IncludeDocker,
            TimeoutSeconds = ScanTimeoutSeconds,
            OnlyInstanceKey = onlyInstanceKey,
            Bindings = bindings
        };
    }

    public async Task<ReportStatus> ApplyReportAsync(
        AgentIdentity caller, Guid scanId, AgentDiscoveryReport report, string sourcesJson, double jitter, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await DiscoveryStoreShared.LockAgentAsync(context, caller.TenantId, caller.AgentId, cancellationToken))
        {
            return ReportStatus.AgentNotFound;
        }
        var state = await context.DiscoveryAgentStates.SingleOrDefaultAsync(row => row.TenantId == caller.TenantId && row.AgentId == caller.AgentId, cancellationToken);
        if (state is null || !state.Complete(scanId, now, report.Outcome, report.FailureCode, sourcesJson, jitter))
        {
            return ReportStatus.Superseded;
        }
        if (report.Outcome != DiscoveryOutcomes.Failed)
        {
            var instances = await context.DiscoveredInstances
                .Where(instance => instance.TenantId == caller.TenantId && instance.AgentId == caller.AgentId)
                .ToListAsync(cancellationToken);
            var instanceIds = instances.Select(instance => instance.Id).ToList();
            var databases = await context.DiscoveredDatabases
                .Where(database => database.TenantId == caller.TenantId && instanceIds.Contains(database.InstanceId))
                .ToListAsync(cancellationToken);
            var merge = DiscoveryMerger.Apply(caller.TenantId, caller.AgentId, instances, databases, report, now);
            context.DiscoveredInstances.AddRange(merge.NewInstances);
            context.DiscoveredDatabases.AddRange(merge.NewDatabases);
            context.DiscoveredDatabases.RemoveRange(merge.PurgedDatabases);
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ReportStatus.Applied;
    }

    private static async Task<bool> AgentBusyAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await context.BackupRunAttempts.AsNoTracking().AnyAsync(attempt => attempt.TenantId == tenantId && attempt.AgentId == agentId
            && (attempt.Status == BackupStatus.Leased || attempt.Status == BackupStatus.Running) && attempt.LeaseExpiresAt > now, cancellationToken)
        || await context.RestoreAttempts.AsNoTracking().AnyAsync(attempt => attempt.TenantId == tenantId && attempt.AgentId == agentId
            && (attempt.Status == RestoreStatus.Leased || attempt.Status == RestoreStatus.Running) && attempt.LeaseExpiresAt > now, cancellationToken);
}

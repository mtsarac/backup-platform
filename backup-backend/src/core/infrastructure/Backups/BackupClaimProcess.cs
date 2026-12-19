using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Storage;
using BackupPlatform.ManagedService.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BackupPlatform.Infrastructure.Backups;

internal static class BackupClaimProcess
{
    private static string ClaimLockName(TenantId tenantId) => "backup-claim:" + tenantId.Value.ToString("N");

    internal static async Task<BackupClaim?> RunAsync(PlatformDbContext context, IDbContextTransaction transaction, BackupExecutionOptions limits,
        TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, Func<double> jitter, CancellationToken cancellationToken)
    {
        if (!await ClaimAgentGate.IsActiveAsync(context, tenantId, agentId, cancellationToken)) return null;
        var preview = await ClaimCandidates.PreviewAsync(context, tenantId, agentId, now, cancellationToken);
        if (preview is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({ClaimLockName(tenantId)}, 0))", cancellationToken);
        if (!await ClaimAgentGate.AllowsAsync(context, tenantId, agentId, cancellationToken)) return null;
        await ClaimHeldLeases.ExpireAsync(context, tenantId, agentId, now, jitter, cancellationToken);
        if (await ClaimRestoreExclusion.AppliesAsync(context, tenantId, agentId, now, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        var candidate = await ClaimCandidates.ConfirmAsync(context, tenantId, agentId, preview.Run.Id, now, cancellationToken);
        if (candidate is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        await BackupCapacityLedger.ReleaseExpiredAsync(context, now, cancellationToken);
        if (!await BackupCapacityLedger.TryAdmitAsync(context, tenantId, agentId, limits, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        candidate.Run.Claim(Guid.NewGuid(), now, leaseDuration);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new BackupClaim(candidate.Run, candidate.Run.CurrentAttempt)
        {
            MaxArtifactBytes = candidate.MaxArtifactBytes,
            QuotaDecisionRequired = candidate.MaxArtifactBytes == 0 && await TenantUsageEngine.IsSizeDecisionPendingAsync(context, candidate.Run, now, cancellationToken)
        };
    }
}

internal static class ClaimAgentGate
{
    internal static Task<bool> IsActiveAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, CancellationToken cancellationToken) =>
        context.Agents.AsNoTracking().AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Active, cancellationToken);

    internal static async Task<bool> AllowsAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, CancellationToken cancellationToken) =>
        await BackupRunQueries.LockAgentAsync(context, tenantId, agentId, cancellationToken)
        && await context.Agents.AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Active, cancellationToken);
}

internal static class ClaimHeldLeases
{
    internal static async Task ExpireAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, DateTimeOffset now, Func<double> jitter, CancellationToken cancellationToken)
    {
        var held = await BackupRunQueries.Runs(context).Where(run => run.TenantId == tenantId && run.AgentId == agentId &&
            (run.Status == BackupStatus.Leased || run.Status == BackupStatus.Running)).ToListAsync(cancellationToken);
        foreach (var run in held)
        {
            var wasTerminal = run.IsTerminal;
            var attemptWasTerminal = run.CurrentAttempt.IsTerminal;
            run.Expire(now, jitter());
            BackupAudit.RecordCompletion(context, run, wasTerminal, attemptWasTerminal, now);
        }
        await context.SaveChangesAsync(cancellationToken);
    }
}

internal static class ClaimRestoreExclusion
{
    internal static Task<bool> AppliesAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, DateTimeOffset now, CancellationToken cancellationToken) =>
        context.RestoreAttempts.AsNoTracking().AnyAsync(attempt => attempt.TenantId == tenantId && attempt.AgentId == agentId &&
            (attempt.Status == RestoreStatus.Leased || attempt.Status == RestoreStatus.Running) && attempt.LeaseExpiresAt > now, cancellationToken);
}

internal sealed record ClaimCandidate(BackupRun Run, long? MaxArtifactBytes);

internal static class ClaimCandidates
{
    private const int BatchSize = 16;

    internal static Task<ClaimCandidate?> PreviewAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        SelectAsync(context, tenantId, agentId, now, onlyRunId: null, lockJob: false, track: false, cancellationToken);

    internal static Task<ClaimCandidate?> ConfirmAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId,
        Guid runId, DateTimeOffset now, CancellationToken cancellationToken) =>
        SelectAsync(context, tenantId, agentId, now, runId, lockJob: true, track: true, cancellationToken);

    private static async Task<ClaimCandidate?> SelectAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId,
        DateTimeOffset now, Guid? onlyRunId, bool lockJob, bool track, CancellationToken cancellationToken)
    {
        var query = from attempt in context.BackupRunAttempts
                    join run in context.BackupRuns on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                    join job in context.BackupJobs on new { run.JobId, run.TenantId } equals new { JobId = job.Id, job.TenantId }
                    where attempt.TenantId == tenantId && attempt.AgentId == agentId && attempt.Status == BackupStatus.Pending && run.Status == BackupStatus.Pending && job.Enabled && job.ArchivedAt == null
                       && (run.ClaimDeadline == null || run.ClaimDeadline >= now || attempt.Number > 1 || attempt.LeasedAt != null)
                    orderby attempt.EligibleAt, run.CreatedAt, run.Id
                    select run.Id;
        if (onlyRunId is { } runId) query = query.Where(id => id == runId);
        var candidateIds = await query.Take(BatchSize).ToListAsync(cancellationToken);
        var rules = new ClaimCandidateRules(context, tenantId, agentId);
        var runs = track ? BackupRunQueries.Runs(context) : BackupRunQueries.Runs(context).AsNoTracking();
        foreach (var candidateId in candidateIds)
        {
            var candidate = await runs.SingleAsync(run => run.TenantId == tenantId && run.Id == candidateId, cancellationToken);
            if (!await rules.HasEnabledJobAsync(candidate.JobId, lockJob, cancellationToken)) continue;
            if (!await rules.EngineIsSupportedAsync(candidate, cancellationToken)) continue;
            if (!await rules.MultiDestinationIsSupportedAsync(cancellationToken)) continue;
            if (!await rules.DestinationsAreSupportedAsync(candidate, cancellationToken)) continue;
            if (!await rules.UploadLimitIsSupportedAsync(candidate, cancellationToken)) continue;
            var (quotaBoundSupported, bound) = await rules.QuotaBoundAsync(candidate, now, cancellationToken);
            if (!quotaBoundSupported) continue;
            return new ClaimCandidate(candidate, bound);
        }
        return null;
    }
}

internal sealed class ClaimCandidateRules(PlatformDbContext context, TenantId tenantId, AgentId agentId)
{
    private bool? supportsMultiDestination;
    private bool? supportsQuotaBound;
    private bool? supportsUploadLimits;

    internal Task<bool> HasEnabledJobAsync(Guid jobId, bool lockJob, CancellationToken cancellationToken) =>
        lockJob
            ? BackupRunQueries.LockEnabledJobAsync(context, tenantId, jobId, cancellationToken)
            : context.BackupJobs.AsNoTracking().AnyAsync(job => job.TenantId == tenantId && job.Id == jobId && job.Enabled && job.ArchivedAt == null, cancellationToken);

    internal async Task<bool> EngineIsSupportedAsync(BackupRun candidate, CancellationToken cancellationToken) =>
        candidate.Configuration.Engine is not (DatabaseEngines.PostgreSql or DatabaseEngines.FileSystem) || await context.AgentCapabilities.AsNoTracking().AnyAsync(
            capability => capability.TenantId == tenantId && capability.AgentId == agentId &&
                capability.Identifier == candidate.Configuration.Engine + ".backup.full" && capability.Support == BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, cancellationToken);

    internal async Task<bool> MultiDestinationIsSupportedAsync(CancellationToken cancellationToken)
    {
        supportsMultiDestination ??= await StorageTargetGate.SupportsMultiDestinationAsync(context, tenantId, agentId, cancellationToken);
        return supportsMultiDestination == true;
    }

    internal async Task<bool> DestinationsAreSupportedAsync(BackupRun candidate, CancellationToken cancellationToken)
    {
        if (!candidate.Configuration.Destinations.Any(destination => StorageProviderTypes.AgentExecuted(destination.StorageProvider))) return true;
        if (candidate.Configuration.Destinations.Any(destination => StorageProviderTypes.AgentExecuted(destination.StorageProvider) && !destination.Direct)) return false;
        return await StorageTargetGate.SupportsDirectStorageAsync(context, tenantId, agentId, cancellationToken);
    }

    internal async Task<bool> UploadLimitIsSupportedAsync(BackupRun candidate, CancellationToken cancellationToken)
    {
        if (!candidate.Configuration.Destinations.Any(destination => destination.StorageExecutionLocation == BackupStorageExecutionLocation.Agent)) return true;
        if (!await UploadBandwidthStoreCore.AnyAsync(context, tenantId, agentId, candidate.JobId, cancellationToken)) return true;
        supportsUploadLimits ??= await UploadBandwidthStoreCore.SupportsAsync(context, tenantId, agentId, cancellationToken);
        return supportsUploadLimits == true;
    }

    internal async Task<(bool Supported, long? Bound)> QuotaBoundAsync(BackupRun candidate, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var bound = await TenantUsageEngine.ReadRunMaxArtifactBytesAsync(context, candidate, now, cancellationToken);
        if (bound is null) return (true, null);
        supportsQuotaBound ??= await TenantUsageEngine.SupportsQuotaBoundedUploadAsync(context, tenantId, agentId, cancellationToken);
        return (supportsQuotaBound == true, bound);
    }
}

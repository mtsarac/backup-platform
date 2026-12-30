using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlUploadBandwidthPlatformStore(DbContextOptions<PlatformDbContext> options) : IUploadBandwidthPlatformStore
{
    private PlatformOperationsDbContext Open() => PlatformOperationsDbContext.Create(options);

    public async Task<AttemptUploadLimits?> GrantAsync(BackupLeaseCommand lease, UploadSliceAction action, TimeSpan grantTtl, CancellationToken cancellationToken)
    {
        await using var context = Open();
        var now = lease.Now;
        var uploadId = lease.UploadId ?? lease.AttemptId;
        var jobId = await RunningJobAsync(context, lease.TenantId, lease.AgentId, lease.AttemptId, lease.LeaseToken, now, cancellationToken);
        if (jobId is null) return null;
        var limits = await LimitsAsync(context, lease.TenantId, lease.AgentId, jobId.Value, now, cancellationToken);
        if (action == UploadSliceAction.Observe) return limits;
        if (action == UploadSliceAction.Release || limits.Tenant is null || limits.PauseRequested)
        {
            await context.UploadBandwidthGrants.Where(grant => grant.TenantId == lease.TenantId && grant.UploadId == uploadId).ExecuteDeleteAsync(cancellationToken);
            return limits;
        }
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"upload-bandwidth:" + lease.TenantId.Value.ToString("N")}, 0))", cancellationToken);
        if (await RunningJobAsync(context, lease.TenantId, lease.AgentId, lease.AttemptId, lease.LeaseToken, now, cancellationToken) is null) return null;
        var dbNow = await context.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(cancellationToken);
        await context.UploadBandwidthGrants.Where(grant => grant.TenantId == lease.TenantId && grant.ExpiresAt <= dbNow).ExecuteDeleteAsync(cancellationToken);
        var mine = await context.UploadBandwidthGrants.SingleOrDefaultAsync(grant => grant.TenantId == lease.TenantId && grant.UploadId == uploadId, cancellationToken);
        var others = await (from grant in context.UploadBandwidthGrants.AsNoTracking()
                            join attempt in context.BackupRunAttempts.AsNoTracking() on grant.AttemptId equals attempt.Id
                            where grant.TenantId == lease.TenantId && grant.UploadId != uploadId && grant.ExpiresAt > dbNow
                                && attempt.Status == BackupStatus.Running && attempt.LeaseExpiresAt > now
                            select grant.BytesPerSecond).ToListAsync(cancellationToken);
        var share = UploadBandwidth.Share(limits.Tenant.Value, others.Count, others.Sum());
        if (mine is null) context.UploadBandwidthGrants.Add(new UploadBandwidthGrant(lease.TenantId, uploadId, lease.AttemptId, share, dbNow, dbNow + grantTtl));
        else mine.Renew(share, dbNow, dbNow + grantTtl);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return limits with { TenantShare = share };
    }

    private static async Task<Guid?> RunningJobAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, Guid attemptId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken) =>
        leaseToken == Guid.Empty ? null : await (from attempt in context.BackupRunAttempts.AsNoTracking()
                                                 join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                                                 where attempt.TenantId == tenantId && attempt.AgentId == agentId && attempt.Id == attemptId
                                                     && attempt.Status == BackupStatus.Running && attempt.LeaseToken == leaseToken && attempt.LeaseExpiresAt > now
                                                 select (Guid?)run.JobId).SingleOrDefaultAsync(cancellationToken);

    private static async Task<AttemptUploadLimits> LimitsAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var rows = await context.UploadBandwidthLimits.AsNoTracking().Where(limit => limit.TenantId == tenantId && (
            limit.Scope == UploadBandwidthScope.Tenant && limit.ScopeId == tenantId.Value
            || limit.Scope == UploadBandwidthScope.Agent && limit.ScopeId == agentId.Value
            || limit.Scope == UploadBandwidthScope.Job && limit.ScopeId == jobId)).ToListAsync(cancellationToken);

        var staticJob = rows.SingleOrDefault(limit => limit.Scope == UploadBandwidthScope.Job)?.BytesPerSecond;
        var staticAgent = rows.SingleOrDefault(limit => limit.Scope == UploadBandwidthScope.Agent)?.BytesPerSecond;
        var staticTenant = rows.SingleOrDefault(limit => limit.Scope == UploadBandwidthScope.Tenant)?.BytesPerSecond;

        var assignments = await context.BandwidthProfileAssignments.AsNoTracking().Where(a => a.TenantId == tenantId && (
            a.Scope == UploadBandwidthScope.Job && a.ScopeId == jobId
            || a.Scope == UploadBandwidthScope.Agent && a.ScopeId == agentId.Value
            || a.Scope == UploadBandwidthScope.Tenant && a.ScopeId == tenantId.Value)).ToListAsync(cancellationToken);

        var assignment = assignments.SingleOrDefault(a => a.Scope == UploadBandwidthScope.Job)
            ?? assignments.SingleOrDefault(a => a.Scope == UploadBandwidthScope.Agent)
            ?? assignments.SingleOrDefault(a => a.Scope == UploadBandwidthScope.Tenant);

        TimeSpan? nextTransition = null;
        long? profileJob = null, profileAgent = null, profileTenant = null;
        if (assignment is not null)
        {
            var profile = await context.BandwidthProfiles.Include(p => p.Windows).AsNoTracking().SingleOrDefaultAsync(p => p.TenantId == tenantId && p.Id == assignment.ProfileId, cancellationToken);
            if (profile != null)
            {
                var (profileLimit, transitionInstant) = profile.Evaluate(now);
                if (transitionInstant != null)
                {
                    var remaining = transitionInstant.Value - now;
                    if (remaining > TimeSpan.Zero) nextTransition = remaining;
                }
                if (assignment.Scope == UploadBandwidthScope.Job) profileJob = profileLimit;
                else if (assignment.Scope == UploadBandwidthScope.Agent) profileAgent = profileLimit;
                else profileTenant = profileLimit;
            }
        }

        return new AttemptUploadLimits(Lower(profileJob, staticJob), Lower(profileAgent, staticAgent), Lower(profileTenant, staticTenant), NextTransition: nextTransition);
    }

    private static long? Lower(long? profile, long? ceiling) => profile is null ? ceiling : ceiling is null ? profile : Math.Min(profile.Value, ceiling.Value);
}

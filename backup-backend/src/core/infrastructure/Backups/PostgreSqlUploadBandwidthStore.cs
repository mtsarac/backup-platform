using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlUploadBandwidthStore(DbContextOptions<PlatformDbContext> options, ITenantContext tenant) : IUploadBandwidthStore
{
    private PlatformDbContext Open(TenantId tenantId) => PlatformDbContext.ForTenant(options, tenant, tenantId);

    public async Task<UploadBandwidthSettings> GetAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var rows = await context.UploadBandwidthLimits.AsNoTracking().Where(limit => limit.TenantId == tenantId).ToListAsync(cancellationToken);
        var assignments = await context.BandwidthProfileAssignments.AsNoTracking().Where(a => a.TenantId == tenantId).ToListAsync(cancellationToken);
        return new UploadBandwidthSettings(
            rows.SingleOrDefault(limit => limit.Scope == UploadBandwidthScope.Tenant)?.BytesPerSecond,
            rows.Where(limit => limit.Scope == UploadBandwidthScope.Agent).ToDictionary(limit => limit.ScopeId, limit => limit.BytesPerSecond),
            rows.Where(limit => limit.Scope == UploadBandwidthScope.Job).ToDictionary(limit => limit.ScopeId, limit => limit.BytesPerSecond),
            assignments.SingleOrDefault(a => a.Scope == UploadBandwidthScope.Tenant)?.ProfileId,
            assignments.Where(a => a.Scope == UploadBandwidthScope.Agent).ToDictionary(a => a.ScopeId, a => a.ProfileId),
            assignments.Where(a => a.Scope == UploadBandwidthScope.Job).ToDictionary(a => a.ScopeId, a => a.ProfileId));
    }

    public async Task<bool> SetAsync(TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, long? bytesPerSecond, UserId actor, DateTimeOffset now, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var context = Open(tenantId);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            if (!await OwnsScopeAsync(context, tenantId, scope, scopeId, cancellationToken)) return false;
            await EnsureVersionAsync(context, tenantId, scope, scopeId, expectedVersion, cancellationToken);
            var existing = await context.UploadBandwidthLimits.SingleOrDefaultAsync(limit => limit.TenantId == tenantId && limit.Scope == scope && limit.ScopeId == scopeId, cancellationToken);
            var before = existing?.BytesPerSecond;
            if (before == bytesPerSecond) return true;
            if (bytesPerSecond is not { } value) context.UploadBandwidthLimits.Remove(existing!);
            else if (existing is null) context.UploadBandwidthLimits.Add(new UploadBandwidthLimit(tenantId, scope, scopeId, value, now));
            else existing.Change(value, now);
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.UserAdmin, AuditActions.UploadBandwidthLimitChanged, tenantId,
                scope switch { UploadBandwidthScope.Tenant => "tenant", UploadBandwidthScope.Agent => "agent", _ => "backup_job" }, scopeId.ToString("D"),
                new Dictionary<string, object?>
                {
                    ["result"] = "succeeded", ["scope"] = scope.ToString(), ["previousBytesPerSecond"] = before, ["bytesPerSecond"] = bytesPerSecond
                }));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateException exception) when (attempt == 0 && BackupRunQueries.IsUniqueViolation(exception))
            {
            }
        }
    }

    public async Task<IReadOnlyList<BandwidthProfileView>> ListProfilesAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var profiles = await context.BandwidthProfiles.Include(p => p.Windows).AsNoTracking()
            .Where(p => p.TenantId == tenantId).OrderBy(p => p.Name).ToListAsync(cancellationToken);
        return profiles.Select(ToView).ToList();
    }

    public async Task<BandwidthProfileView?> GetProfileAsync(TenantId tenantId, Guid profileId, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var profile = await context.BandwidthProfiles.Include(p => p.Windows).AsNoTracking()
            .SingleOrDefaultAsync(p => p.TenantId == tenantId && p.Id == profileId, cancellationToken);
        return profile == null ? null : ToView(profile);
    }

    public async Task<BandwidthProfileView> SaveProfileAsync(TenantId tenantId, Guid? profileId, string name, string timeZoneId,
        IEnumerable<TransferScheduleWindowDto> windows, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        BandwidthProfile profile;
        var isNew = false;
        if (profileId is null || profileId == Guid.Empty)
        {
            profile = new BandwidthProfile(Guid.NewGuid(), tenantId, name, timeZoneId, now);
            isNew = true;
            context.BandwidthProfiles.Add(profile);
        }
        else
        {
            profile = await context.BandwidthProfiles.Include(p => p.Windows)
                .SingleOrDefaultAsync(p => p.TenantId == tenantId && p.Id == profileId.Value, cancellationToken)
                ?? throw new KeyNotFoundException($"Bandwidth profile '{profileId}' not found.");
            profile.Update(name, timeZoneId, now);
        }

        var domainWindows = windows.Select(w => new TransferScheduleWindow(Guid.NewGuid(), profile.Id, w.DayOfWeek, w.StartTime, w.EndTime, w.BytesPerSecond)).ToList();
        profile.SetWindows(domainWindows);

        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.UserAdmin,
            isNew ? AuditActions.BandwidthProfileCreated : AuditActions.BandwidthProfileUpdated, tenantId,
            "bandwidth_profile", profile.Id.ToString("D"),
            new Dictionary<string, object?> { ["name"] = profile.Name, ["timeZoneId"] = profile.TimeZoneId, ["windowCount"] = domainWindows.Count }));

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToView(profile);
    }

    public async Task<bool> DeleteProfileAsync(TenantId tenantId, Guid profileId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var profile = await context.BandwidthProfiles.SingleOrDefaultAsync(p => p.TenantId == tenantId && p.Id == profileId, cancellationToken);
        if (profile is null) return false;

        await context.BandwidthProfileAssignments.Where(a => a.TenantId == tenantId && a.ProfileId == profileId).ExecuteDeleteAsync(cancellationToken);
        context.BandwidthProfiles.Remove(profile);

        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.UserAdmin,
            AuditActions.BandwidthProfileDeleted, tenantId, "bandwidth_profile", profile.Id.ToString("D"),
            new Dictionary<string, object?> { ["name"] = profile.Name }));

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> AssignProfileAsync(TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, Guid? profileId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        await using var context = Open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await OwnsScopeAsync(context, tenantId, scope, scopeId, cancellationToken)) return false;
        await EnsureVersionAsync(context, tenantId, scope, scopeId, expectedVersion, cancellationToken);

        if (profileId != null && !await context.BandwidthProfiles.AnyAsync(p => p.TenantId == tenantId && p.Id == profileId.Value, cancellationToken))
            return false;

        var existing = await context.BandwidthProfileAssignments.SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Scope == scope && a.ScopeId == scopeId, cancellationToken);
        if (profileId is null)
        {
            if (existing != null) context.BandwidthProfileAssignments.Remove(existing);
        }
        else if (existing is null)
        {
            context.BandwidthProfileAssignments.Add(new BandwidthProfileAssignment(tenantId, scope, scopeId, profileId.Value, now));
        }
        else
        {
            existing.ChangeProfile(profileId.Value, now);
        }

        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.UserAdmin,
            AuditActions.BandwidthProfileAssigned, tenantId,
            scope switch { UploadBandwidthScope.Tenant => "tenant", UploadBandwidthScope.Agent => "agent", _ => "backup_job" }, scopeId.ToString("D"),
            new Dictionary<string, object?> { ["scope"] = scope.ToString(), ["profileId"] = profileId }));

        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation }
            or DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } })
        {
            return false;
        }
        return true;
    }

    private static async Task<bool> OwnsScopeAsync(PlatformDbContext context, TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, CancellationToken cancellationToken) =>
        scope switch
        {
            UploadBandwidthScope.Tenant => scopeId == tenantId.Value && await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken),
            UploadBandwidthScope.Agent => await context.Agents.AnyAsync(agent => agent.TenantId == tenantId && agent.Id == new AgentId(scopeId), cancellationToken),
            UploadBandwidthScope.Job => await context.BackupJobs.AnyAsync(job => job.TenantId == tenantId && job.Id == scopeId, cancellationToken),
            _ => false
        };

    private static async Task EnsureVersionAsync(PlatformDbContext context, TenantId tenantId, UploadBandwidthScope scope, Guid scopeId, uint? expectedVersion, CancellationToken cancellationToken)
    {
        if (scope != UploadBandwidthScope.Job || expectedVersion is not { } version) return;
        var updated = await context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE backup_jobs SET \"Name\" = \"Name\" WHERE \"Id\" = {scopeId} AND \"TenantId\" = {tenantId.Value} AND xmin::text = {version.ToString()}", cancellationToken);
        if (updated == 0) throw new JobVersionConflictException();
    }

    private static BandwidthProfileView ToView(BandwidthProfile profile) =>
        new(profile.Id, profile.Name, profile.TimeZoneId,
            profile.Windows.Select(w => new TransferScheduleWindowDto(w.DayOfWeek, w.StartTime, w.EndTime, w.BytesPerSecond)).ToList());
}

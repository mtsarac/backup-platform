using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Discovery;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Contracts.Discovery;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Discovery;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Discovery;

public sealed class PostgreSqlDiscoveryStore(DbContextOptions<PlatformDbContext> options, ITenantContext tenant) : IDiscoveryStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private PlatformDbContext Open(TenantId tenantId) => PlatformDbContext.ForTenant(options, tenant, tenantId);

    public async Task<IReadOnlyList<DiscoveryAgentStatus>> ListAgentsAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var states = await context.DiscoveryAgentStates.AsNoTracking().Where(state => state.TenantId == tenantId).ToListAsync(cancellationToken);
        var counts = await InstanceCountsAsync(context, tenantId, cancellationToken);
        return states.OrderBy(state => state.AgentId.Value).Select(state => ToStatus(state, counts.GetValueOrDefault(state.AgentId.Value), now)).ToList();
    }

    public async Task<IReadOnlyList<DiscoveryInstanceSummary>> ListInstancesAsync(
        TenantId tenantId, Guid? agentId, string? engine, bool includeMissing, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var query = context.DiscoveredInstances.AsNoTracking().Where(instance => instance.TenantId == tenantId);
        if (agentId is { } agent)
        {
            var typed = new AgentId(agent);
            query = query.Where(instance => instance.AgentId == typed);
        }
        if (engine is not null)
        {
            query = query.Where(instance => instance.Engine == engine);
        }
        if (!includeMissing)
        {
            query = query.Where(instance => instance.Presence == DiscoveryPresence.Present);
        }
        var instances = await query.OrderBy(instance => instance.DisplayName).ThenBy(instance => instance.InstanceKey).ToListAsync(cancellationToken);
        var ids = instances.Select(instance => instance.Id).ToList();
        var counts = await context.DiscoveredDatabases.AsNoTracking()
            .Where(database => database.TenantId == tenantId && ids.Contains(database.InstanceId) && database.Presence == DiscoveryPresence.Present)
            .GroupBy(database => database.InstanceId)
            .Select(group => new
            {
                group.Key,
                Total = group.Count(),
                User = group.Count(database => !database.IsSystem),
                Eligible = group.Count(database => !database.IsSystem && database.State == DiscoveryDatabaseStates.Online && database.FullBackup != DiscoverySupportNames.Unsupported)
            })
            .ToDictionaryAsync(row => row.Key, cancellationToken);
        return instances
            .Select(instance => ToSummary(instance, counts.TryGetValue(instance.Id, out var row) ? new DiscoveryDatabaseCounts(row.Total, row.User, row.Eligible) : new DiscoveryDatabaseCounts(0, 0, 0)))
            .ToList();
    }

    public async Task<DiscoveryInstanceDetail?> GetInstanceAsync(TenantId tenantId, Guid instanceId, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var instance = await context.DiscoveredInstances.AsNoTracking().SingleOrDefaultAsync(row => row.TenantId == tenantId && row.Id == instanceId, cancellationToken);
        if (instance is null)
        {
            return null;
        }
        var databases = await context.DiscoveredDatabases.AsNoTracking()
            .Where(database => database.TenantId == tenantId && database.InstanceId == instanceId)
            .OrderBy(database => database.Name)
            .ToListAsync(cancellationToken);
        var jobs = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == tenantId && job.AgentId == instance.AgentId && job.ArchivedAt == null).ToListAsync(cancellationToken);
        var present = databases.Where(database => database.Presence == DiscoveryPresence.Present).ToList();
        var counts = new DiscoveryDatabaseCounts(
            present.Count, present.Count(database => !database.IsSystem),
            present.Count(database => !database.IsSystem && database.State == DiscoveryDatabaseStates.Online && database.FullBackup != DiscoverySupportNames.Unsupported));
        var views = databases.Select(database => new DiscoveryDatabaseView(
            database.Name, database.IsSystem, database.State, database.FullBackup, database.FullBackupReasonCode, database.RecoveryModel, database.Presence.ToString(), database.LastSeenAt,
            jobs.Where(job => DiscoveryJobMatcher.Covers(job.Configuration, instance, database.Name))
                .Select(job => new DiscoveryJobReference(job.Id, job.Name, job.Enabled)).ToList())).ToList();
        return new DiscoveryInstanceDetail(ToSummary(instance, counts), views);
    }

    public async Task<RescanOutcome> RequestRescanAsync(
        TenantId tenantId, AgentId? agentId, Guid? instanceId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var tenantContext = Open(tenantId);
        await using var transaction = await tenantContext.Database.BeginTransactionAsync(cancellationToken);
        var context = tenantContext.PlatformSide();
        string? instanceKey = null;
        if (instanceId is { } id)
        {
            var instance = await context.DiscoveredInstances.AsNoTracking().SingleOrDefaultAsync(row => row.TenantId == tenantId && row.Id == id, cancellationToken);
            if (instance is null)
            {
                return new RescanOutcome(RescanStatus.NotFound);
            }
            if (!instance.HasBinding)
            {
                return new RescanOutcome(RescanStatus.CredentialsRequired);
            }
            agentId = instance.AgentId;
            instanceKey = instance.InstanceKey;
        }
        if (agentId is null || !await DiscoveryStoreShared.LockAgentAsync(context, tenantId, agentId, cancellationToken))
        {
            return new RescanOutcome(RescanStatus.NotFound);
        }
        var state = await context.DiscoveryAgentStates.SingleOrDefaultAsync(row => row.TenantId == tenantId && row.AgentId == agentId, cancellationToken);
        if (state is null)
        {
            state = DiscoveryAgentState.CreateInitial(tenantId, agentId, DiscoveryScanReasons.Initial, now);
            context.DiscoveryAgentStates.Add(state);
        }
        else if (!state.Enabled)
        {
            return new RescanOutcome(RescanStatus.Disabled);
        }
        else if (instanceKey is null && state.RequestedInstanceKey is null && state.StateAt(now) != DiscoveryScanState.Idle)
        {
            return new RescanOutcome(RescanStatus.Requested, ToStatus(state, await InstanceCountAsync(context, tenantId, agentId, cancellationToken), now));
        }
        else if (instanceKey is null && !state.CanRequestManual(now))
        {
            return new RescanOutcome(RescanStatus.TooSoon, RetryAfter: state.ManualRetryAfter(now));
        }
        state.RequestScan(DiscoveryScanReasons.Manual, instanceKey, now);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.User, AuditActions.DiscoveryRescanRequested, tenantId, "agent", agentId.Value.ToString("D"),
            new Dictionary<string, object?> { ["result"] = "requested", ["instanceKey"] = instanceKey }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RescanOutcome(RescanStatus.Requested, ToStatus(state, await InstanceCountAsync(context, tenantId, agentId, cancellationToken), now));
    }

    public async Task<DiscoveryAgentStatus?> ChangeSettingsAsync(
        TenantId tenantId, AgentId agentId, bool enabled, int scanIntervalMinutes, bool includeDocker, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var tenantContext = Open(tenantId);
        await using var transaction = await tenantContext.Database.BeginTransactionAsync(cancellationToken);
        var context = tenantContext.PlatformSide();
        if (!await DiscoveryStoreShared.LockAgentAsync(context, tenantId, agentId, cancellationToken))
        {
            return null;
        }
        var state = await context.DiscoveryAgentStates.SingleOrDefaultAsync(row => row.TenantId == tenantId && row.AgentId == agentId, cancellationToken);
        if (state is null)
        {
            state = DiscoveryAgentState.CreateInitial(tenantId, agentId, DiscoveryScanReasons.Initial, now);
            context.DiscoveryAgentStates.Add(state);
        }
        state.ChangeSettings(enabled, scanIntervalMinutes, includeDocker, now);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.UserAdmin, AuditActions.DiscoverySettingsChanged, tenantId, "agent", agentId.Value.ToString("D"),
            new Dictionary<string, object?> { ["result"] = "succeeded", ["enabled"] = enabled, ["scanIntervalMinutes"] = scanIntervalMinutes, ["includeDocker"] = includeDocker }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToStatus(state, await InstanceCountAsync(context, tenantId, agentId, cancellationToken), now);
    }

    public async Task<BindOutcome> BindCredentialAsync(
        TenantId tenantId, Guid instanceId, string? credentialReference, bool integratedSecurity, bool encrypt, bool trustServerCertificate,
        UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var tenantContext = Open(tenantId);
        await using var transaction = await tenantContext.Database.BeginTransactionAsync(cancellationToken);
        var context = tenantContext.PlatformSide();
        var instance = await context.DiscoveredInstances.SingleOrDefaultAsync(row => row.TenantId == tenantId && row.Id == instanceId, cancellationToken);
        if (instance is null)
        {
            return new BindOutcome(BindStatus.NotFound);
        }
        await using var login = await StoredLogins.TryHoldAsync(tenantContext, credentialReference, cancellationToken);
        if (login is null)
        {
            return new BindOutcome(BindStatus.LoginGone);
        }
        var previous = instance.CredentialReference;
        try
        {
            instance.Bind(credentialReference, integratedSecurity, encrypt, trustServerCertificate);
        }
        catch (ArgumentException)
        {
            return new BindOutcome(BindStatus.Invalid);
        }
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.User, AuditActions.DiscoveryCredentialBound, tenantId, "discovery_instance", instanceId.ToString("D"),
            new Dictionary<string, object?>
            {
                ["result"] = "succeeded", ["credentialReference"] = credentialReference, ["integratedSecurity"] = integratedSecurity,
                ["encrypt"] = encrypt, ["trustServerCertificate"] = trustServerCertificate
            }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new BindOutcome(BindStatus.Bound, ToSummary(instance, await CountsAsync(context, tenantId, instanceId, cancellationToken)),
            previous == credentialReference ? null : previous);
    }

    private static async Task<Dictionary<Guid, int>> InstanceCountsAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken) =>
        await context.DiscoveredInstances.AsNoTracking()
            .Where(instance => instance.TenantId == tenantId && instance.Presence == DiscoveryPresence.Present)
            .GroupBy(instance => instance.AgentId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Key.Value, row => row.Count, cancellationToken);

    private static Task<int> InstanceCountAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, CancellationToken cancellationToken) =>
        context.DiscoveredInstances.AsNoTracking()
            .CountAsync(instance => instance.TenantId == tenantId && instance.AgentId == agentId && instance.Presence == DiscoveryPresence.Present, cancellationToken);

    private static async Task<DiscoveryDatabaseCounts> CountsAsync(PlatformDbContext context, TenantId tenantId, Guid instanceId, CancellationToken cancellationToken)
    {
        var present = await context.DiscoveredDatabases.AsNoTracking()
            .Where(database => database.TenantId == tenantId && database.InstanceId == instanceId && database.Presence == DiscoveryPresence.Present)
            .ToListAsync(cancellationToken);
        return new DiscoveryDatabaseCounts(
            present.Count, present.Count(database => !database.IsSystem),
            present.Count(database => !database.IsSystem && database.State == DiscoveryDatabaseStates.Online && database.FullBackup != DiscoverySupportNames.Unsupported));
    }

    private static DiscoveryAgentStatus ToStatus(DiscoveryAgentState state, int instanceCount, DateTimeOffset now)
    {
        var scanState = state.StateAt(now);
        return new DiscoveryAgentStatus(
            state.AgentId.Value, state.Enabled, state.ScanIntervalMinutes, state.IncludeDocker, scanState.ToString(),
            scanState == DiscoveryScanState.Running ? state.ScanReason : state.ScanRequestReason,
            state.LastScanAt, state.LastSuccessfulScanAt, state.LastOutcome, state.LastFailureCode, state.NextScanDueAt, instanceCount,
            JsonSerializer.Deserialize<List<DiscoverySourceView>>(state.SourcesJson, Json) ?? []);
    }

    private static DiscoveryInstanceSummary ToSummary(DiscoveredInstance instance, DiscoveryDatabaseCounts counts) => new(
        instance.Id, instance.AgentId.Value, instance.InstanceKey, instance.Engine, instance.Source, instance.DisplayName, instance.InstanceName, instance.Host, instance.Port,
        instance.Version, instance.Edition, instance.HostPlatform, instance.ContainerName, instance.ContainerImage, instance.Presence.ToString(), instance.Reachability,
        instance.Access, instance.AccessReasonCode, instance.FullBackup, instance.FullBackupReasonCode,
        new DiscoveryCredentialView(instance.HasBinding, instance.CredentialReference, instance.IntegratedSecurity, instance.Encrypt, instance.TrustServerCertificate),
        instance.FirstSeenAt, instance.LastSeenAt,
        instance.LastChangeKind is { } kind && instance.LastChangeAt is { } at ? new DiscoveryLastChangeView(kind.ToString(), at) : null,
        instance.DatabasesCheckedAt, counts);
}

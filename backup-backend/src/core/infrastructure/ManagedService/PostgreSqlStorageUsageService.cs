using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService.Administration;
using BackupPlatform.ManagedService.Entitlement;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.ManagedService.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Infrastructure.ManagedService;

public sealed class PostgreSqlStorageUsageService(
    DbContextOptions<PlatformDbContext> options, QuotaOptions quota, ILogger<PostgreSqlStorageUsageService> logger) : IStorageUsageService
{
    public async Task<TenantStorageUsageView?> GetUsageAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        if (!await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken))
        {
            return null;
        }
        var current = await ReadCurrentAsync(context, tenantId, cancellationToken);
        return current ?? await InitializeAsync(context, tenantId, cancellationToken);
    }

    public async Task<TenantQuotaStatus?> GetQuotaStatusAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        if (!await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken))
        {
            return null;
        }
        var view = await ReadCurrentAsync(context, tenantId, cancellationToken) ?? await InitializeAsync(context, tenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, tenantId, now, cancellationToken);
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        return TenantQuotaStatus.Resolve(entitlement, policy, view.UsedBytes, view.ReservedBytes, view.CalculatedAt) with
        {
            Plan = await ReadPlanSummaryAsync(context, entitlement, cancellationToken)
        };
    }

    private sealed class Standing
    {
        public required TenantId TenantId { get; init; }
        public required string Name { get; init; }
        public long? Used { get; init; }
        public long? Limit { get; init; }
        public QuotaState? State { get; init; }
        public EntitlementStatus Status { get; init; }
        public TenantSubscription? Subscription { get; init; }
        public Plan? Plan { get; init; }
        public QuotaPolicy? PlanPolicy { get; init; }
        public TenantStorageUsage? Usage { get; init; }
    }

    private static readonly SortMap<Standing> StandingSorts = SortMap<Standing>.Create()
        .Text("tenant", row => row.Name)
        .Value("used", row => row.Used)
        .Value("quota", row => row.Limit)
        .Ordinal("state", row => row.State, QuotaState.OverQuota, QuotaState.Critical, QuotaState.Normal, QuotaState.Unlimited, QuotaState.Warning);

    private static IQueryable<Standing> Standings(
        PlatformDbContext context, IQueryable<Tenant> tenants, QuotaPolicy defaultPolicy, DateTimeOffset now) =>
        from tenant in tenants
        from subscription in context.TenantSubscriptions.AsNoTracking().Where(row => row.TenantId == tenant.Id)
            .OrderBy(PostgreSqlTenantEntitlementReader.OpenFirst).ThenByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Take(1).DefaultIfEmpty()
        join plan in context.Plans.AsNoTracking() on subscription!.PlanId equals plan.Id into plans
        from plan in plans.DefaultIfEmpty()
        join usage in context.TenantStorageUsages.AsNoTracking() on tenant.Id equals usage.TenantId into usages
        from usage in usages.DefaultIfEmpty()
        join planPolicy in context.QuotaPolicies.AsNoTracking().Where(row => row.Enabled) on plan!.QuotaPolicyReference equals planPolicy.Key into policies
        from planPolicy in policies.DefaultIfEmpty()
        let status = subscription == null ? EntitlementStatus.NoSubscription
            : subscription.EndsAt <= now ? EntitlementStatus.Expired
            : subscription.Status == SubscriptionStatus.Active ? EntitlementStatus.Active
            : subscription.Status == SubscriptionStatus.Suspended ? EntitlementStatus.Suspended
            : EntitlementStatus.Expired
        let limit = status == EntitlementStatus.Expired ? (long?)0
            : subscription == null ? null
            : subscription.StorageLimitOverrideKind == StorageLimitOverrideKind.Limited ? subscription.StorageLimitOverrideBytes
            : subscription.StorageLimitOverrideKind == StorageLimitOverrideKind.Unlimited ? null
            : plan!.StorageLimitBytes
        let committed = (decimal)usage!.UsedBytes + usage.ReservedBytes
        let critical = planPolicy == null ? defaultPolicy.CriticalThresholdPercent : planPolicy.CriticalThresholdPercent
        let warning = planPolicy == null ? defaultPolicy.WarningThresholdPercent : planPolicy.WarningThresholdPercent
        select new Standing
        {
            TenantId = tenant.Id,
            Name = tenant.Name,
            Used = usage == null ? null : committed > long.MaxValue ? long.MaxValue : (long)committed,
            Limit = limit,
            State = usage == null ? null
                : limit == null ? QuotaState.Unlimited
                : limit <= 0 || committed >= limit ? QuotaState.OverQuota
                : committed * 100 >= (decimal)limit * critical ? QuotaState.Critical
                : committed * 100 >= (decimal)limit * warning ? QuotaState.Warning
                : QuotaState.Normal,
            Status = status,
            Subscription = subscription,
            Plan = plan,
            PlanPolicy = planPolicy,
            Usage = usage
        };

    public async Task<StorageUsageListResult> ListStorageUsageAsync(
        StorageUsageFilter filter, ListQuery query, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var context = PlatformOperationsDbContext.Create(options);
        var defaultPolicy = await context.QuotaPolicies.AsNoTracking().SingleAsync(policy => policy.IsDefault, cancellationToken);
        var standings = Standings(context, context.Tenants.AsNoTracking(), defaultPolicy, now);
        var sold = await standings
            .Where(row => (row.Status == EntitlementStatus.Active || row.Status == EntitlementStatus.Suspended) && row.Limit > 0)
            .SumAsync(row => (decimal?)row.Limit, cancellationToken) ?? 0m;
        var soldBytes = sold >= long.MaxValue ? long.MaxValue : (long)sold;
        var rows = standings.ApplySearch(query, row => row.Name);
        if (filter.SubscriptionStatus is { } status) rows = rows.Where(row => row.Status == status);
        if (filter.State is { } state) rows = rows.Where(row => row.State == state);
        if (filter.NeedsAttention) rows = rows.Where(row => new QuotaState?[] { QuotaState.Warning, QuotaState.Critical, QuotaState.OverQuota }.Contains(row.State));
        var slice = await rows.ApplySort(StandingSorts, query, "tenant", row => row.TenantId).ToPagedResultAsync(query, cancellationToken);
        var items = slice.Items.Select(row => ResolveStanding(row, defaultPolicy, now)).ToList();
        return new StorageUsageListResult(items, slice.TotalCount, query.Page, query.PageSize, soldBytes);
    }

    private static TenantStorageUsageListItem ResolveStanding(Standing row, QuotaPolicy defaultPolicy, DateTimeOffset now)
    {
        var entitlement = TenantEntitlement.Resolve(row.TenantId, row.Subscription, row.Plan, now);
        var policy = (row.PlanPolicy ?? defaultPolicy).ForPackage(entitlement.StorageLimit is { IsUnlimited: false });
        var stored = row.Usage;
        var usageCurrent = stored is not null && new UsageRow(stored.UsedBytes, stored.ReservedBytes, stored.PolicyId, stored.PolicyVersion, stored.AccountingMode, stored.CalculatedAt, stored.Revision, stored.PackageEnforced).IsComputedUnder(policy);
        var quota = TenantQuotaStatus.Resolve(entitlement, policy, stored?.UsedBytes ?? 0, stored?.ReservedBytes ?? 0, stored?.CalculatedAt ?? default) with
        {
            Plan = row.Plan is { } plan ? new TenantPlanSummary(plan.Name, plan.IsSystem, plan.SystemKey, row.Subscription!.EndsAt) : null
        };
        return new TenantStorageUsageListItem(row.TenantId, row.Name, quota, stored is not null, usageCurrent, stored?.CalculatedAt);
    }

    private static async Task<TenantPlanSummary?> ReadPlanSummaryAsync(PlatformDbContext context, TenantEntitlement entitlement, CancellationToken cancellationToken)
    {
        if (entitlement.SubscriptionId is null)
        {
            return null;
        }
        return await (from subscription in context.TenantSubscriptions.AsNoTracking()
                      where subscription.Id == entitlement.SubscriptionId
                      join plan in context.Plans.AsNoTracking() on subscription.PlanId equals plan.Id
                      select new TenantPlanSummary(plan.Name, plan.IsSystem, plan.SystemKey, subscription.EndsAt)).SingleOrDefaultAsync(cancellationToken);
    }

    public Task<UsageReconciliation?> ReconcileAsync(TenantId tenantId, UserId? actor, DateTimeOffset now, CancellationToken cancellationToken) =>
        RecomputeAsync(tenantId, actor, now, rebuild: false, cancellationToken);

    public Task<UsageReconciliation?> RebuildAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return RecomputeAsync(tenantId, actor, now, rebuild: true, cancellationToken);
    }

    public async Task<StorageUsageMaintenanceReport> RunMaintenanceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var errors = new List<Exception>();
        int expired = 0, initialized = 0, reconciled = 0, corrected = 0;
        var batch = quota.MaintenanceBatchSize;
        List<TenantId> withExpired = [], withoutProjection = [], oldest = [];
        try
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            var at = now.ToUniversalTime();
            withExpired = await context.QuotaReservations.AsNoTracking()
                .Where(row => row.ReleasedAt == null && row.ExpiresAt <= at
                    && !context.BackupRunAttempts.Any(attempt => attempt.RunId == row.RunId && attempt.TenantId == row.TenantId
                        && (attempt.Status == BackupStatus.Leased || attempt.Status == BackupStatus.Running) && attempt.LeaseExpiresAt > at))
                .Select(row => row.TenantId).Distinct().Take(batch).ToListAsync(cancellationToken);
            withoutProjection = await context.Tenants.AsNoTracking().Where(tenant => !context.TenantStorageUsages.Any(usage => usage.TenantId == tenant.Id))
                .OrderBy(tenant => tenant.Id).Select(tenant => tenant.Id).Take(batch).ToListAsync(cancellationToken);
            var staleBefore = at - quota.ReconcileAfter;
            oldest = await context.TenantStorageUsages.AsNoTracking().Where(row => row.CalculatedAt <= staleBefore)
                .OrderBy(row => row.CalculatedAt).Select(row => row.TenantId).Take(batch).ToListAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            errors.Add(exception);
        }
        foreach (var tenantId in withExpired)
        {
            await GuardedAsync(async () => expired += await ExpireReservationsAsync(tenantId, now, cancellationToken));
        }
        foreach (var tenantId in withoutProjection)
        {
            await GuardedAsync(async () =>
            {
                if (await GetUsageAsync(tenantId, cancellationToken) is not null)
                {
                    initialized++;
                }
            });
        }
        foreach (var tenantId in oldest)
        {
            await GuardedAsync(async () =>
            {
                var result = await ReconcileAsync(tenantId, null, now, cancellationToken);
                if (result is not null)
                {
                    reconciled++;
                    if (result.Drifted)
                    {
                        corrected++;
                    }
                }
            });
        }
        return new StorageUsageMaintenanceReport(expired, initialized, reconciled, corrected, errors);

        async Task GuardedAsync(Func<Task> step)
        {
            try
            {
                await step();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                errors.Add(exception);
            }
        }
    }

    private static async Task<TenantStorageUsageView?> ReadCurrentAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken)
    {
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        var row = await TenantUsageEngine.ReadAsync(context, tenantId, cancellationToken);
        return row is not null && row.IsComputedUnder(policy) ? ToView(tenantId, row, policy) : null;
    }

    private async Task<TenantStorageUsageView> InitializeAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await TenantUsageEngine.LockTenantAsync(context, tenantId, cancellationToken);
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        var (row, recomputed) = await TenantUsageEngine.EnsureCurrentAsync(context, tenantId, policy, DateTimeOffset.UtcNow, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (recomputed)
        {
            logger.LogInformation("Storage usage computed for tenant {TenantId}: {UsedBytes} bytes used, {ReservedBytes} reserved, policy {PolicyKey} v{PolicyVersion}.",
                tenantId, row.UsedBytes, row.ReservedBytes, policy.Key, policy.Version);
        }
        return ToView(tenantId, row, policy);
    }

    private async Task<int> ExpireReservationsAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await TenantUsageEngine.LockTenantAsync(context, tenantId, cancellationToken))
        {
            return 0;
        }
        var released = await TenantUsageEngine.ReleaseStaleReservationsAsync(context, tenantId, now, cancellationToken);
        if (released > 0)
        {
            await TenantUsageEngine.RefreshReservedAsync(context, tenantId, cancellationToken);
            logger.LogInformation("Quota reservations released for tenant {TenantId}: {Count} expired or orphaned.", tenantId, released);
        }
        await transaction.CommitAsync(cancellationToken);
        return released;
    }

    private async Task<UsageReconciliation?> RecomputeAsync(TenantId tenantId, UserId? actor, DateTimeOffset now, bool rebuild, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await TenantUsageEngine.LockTenantAsync(context, tenantId, cancellationToken))
        {
            return null;
        }
        var released = await TenantUsageEngine.ReleaseStaleReservationsAsync(context, tenantId, now, cancellationToken);
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        var previous = await TenantUsageEngine.ReadAsync(context, tenantId, cancellationToken);
        var used = await TenantUsageEngine.ComputeUsedAsync(context, tenantId, policy, cancellationToken);
        var reserved = await TenantUsageEngine.ComputeReservedAsync(context, tenantId, cancellationToken);
        var policyChanged = previous is not null && !previous.IsComputedUnder(policy);
        var drifted = previous is null || policyChanged || previous.UsedBytes != used || previous.ReservedBytes != reserved;
        if (drifted || rebuild)
        {
            await TenantUsageEngine.WriteAsync(context, tenantId, policy, used, reserved, now, cancellationToken);
        }
        else
        {
            await TenantUsageEngine.TouchAsync(context, tenantId, now, cancellationToken);
        }
        if (actor is not null && (rebuild || (drifted && previous is not null)))
        {
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin,
                rebuild ? ManagedServiceAuditActions.StorageUsageRebuilt : ManagedServiceAuditActions.StorageUsageCorrected, tenantId,
                ManagedServiceAuditActions.StorageUsageTargetType, tenantId.Value.ToString("D"), new Dictionary<string, object?>
                {
                    ["previousUsedBytes"] = previous?.UsedBytes,
                    ["previousReservedBytes"] = previous?.ReservedBytes,
                    ["previousPolicyVersion"] = previous?.PolicyVersion,
                    ["usedBytes"] = used,
                    ["reservedBytes"] = reserved,
                    ["policyKey"] = policy.Key,
                    ["policyVersion"] = policy.Version,
                    ["accountingMode"] = policy.AccountingMode.ToString()
                }));
            await context.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);

        if (policyChanged)
        {
            logger.LogInformation("Storage usage recalculated for tenant {TenantId} under policy {PolicyKey} v{PolicyVersion}: {UsedBytes} bytes (was {PreviousUsedBytes}).",
                tenantId, policy.Key, policy.Version, used, previous!.UsedBytes);
        }
        else if (drifted && previous is not null)
        {
            logger.LogWarning("Storage usage drift detected for tenant {TenantId} and corrected: used {PreviousUsedBytes} -> {UsedBytes}, reserved {PreviousReservedBytes} -> {ReservedBytes}.",
                tenantId, previous.UsedBytes, used, previous.ReservedBytes, reserved);
        }
        else if (previous is null)
        {
            logger.LogInformation("Storage usage computed for tenant {TenantId}: {UsedBytes} bytes used, {ReservedBytes} reserved.", tenantId, used, reserved);
        }
        else
        {
            logger.Log(actor is null ? LogLevel.Debug : LogLevel.Information,
                "Storage usage reconciled for tenant {TenantId}: {UsedBytes} bytes used, {ReservedBytes} reserved, no drift.", tenantId, used, reserved);
        }
        if (rebuild)
        {
            logger.LogInformation("Storage usage rebuilt for tenant {TenantId}: {UsedBytes} bytes used, {ReservedBytes} reserved, policy {PolicyKey} v{PolicyVersion}.",
                tenantId, used, reserved, policy.Key, policy.Version);
        }
        return new UsageReconciliation(
            tenantId, drifted, previous?.UsedBytes, previous?.ReservedBytes, previous?.PolicyVersion, used, reserved, policy.Id, policy.Version, released);
    }

    private static TenantStorageUsageView ToView(TenantId tenantId, UsageRow row, QuotaPolicy policy) =>
        new(tenantId, row.UsedBytes, row.ReservedBytes, row.CalculatedAt, row.AccountingMode, row.PolicyId, policy.Key, row.PolicyVersion, row.Revision);
}

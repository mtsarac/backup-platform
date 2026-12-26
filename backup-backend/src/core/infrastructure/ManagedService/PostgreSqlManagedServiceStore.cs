using System.Linq.Expressions;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService;
using BackupPlatform.ManagedService.Administration;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.ManagedService.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Infrastructure.ManagedService;

public sealed class PostgreSqlManagedServiceStore(DbContextOptions<PlatformDbContext> options, IStorageUsageService usage, TimeProvider time, BackupDeletionOptions deletionOptions) : IManagedServiceStore, IBackupDeletionStateStore
{
    private sealed class PlanRow
    {
        public required Plan Plan { get; init; }
        public required int TenantCount { get; init; }
    }

    private static readonly SortMap<PlanRow> PlanSorts = SortMap<PlanRow>.Create()
        .Natural("name", row => row.Plan.Name)
        .Value("enabled", row => row.Plan.Enabled)
        .Value("storageLimitBytes", row => row.Plan.StorageLimitBytes)
        .Value("tenantCount", row => row.TenantCount)
        .Date("createdAt", row => row.Plan.CreatedAt);

    public async Task<PagedResult<PlanView>> ListPlansAsync(bool? enabled, ListQuery query, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var plans = context.Plans.AsNoTracking().AsQueryable();
        if (enabled is { } only)
        {
            plans = plans.Where(plan => plan.Enabled == only);
        }
        var page = await plans.Select(plan => new PlanRow
            {
                Plan = plan,
                TenantCount = context.TenantSubscriptions.Count(subscription =>
                    subscription.PlanId == plan.Id && (subscription.Status == SubscriptionStatus.Active || subscription.Status == SubscriptionStatus.Suspended))
            })
            .ApplySearch(query, row => row.Plan.Name)
            .ApplySort(PlanSorts, query, "createdAt", row => row.Plan.Id)
            .ToPagedResultAsync(query, cancellationToken);
        return new PagedResult<PlanView>(page.Items.Select(row => ToView(row.Plan, row.TenantCount)).ToList(), page.TotalCount, page.Page, page.PageSize);
    }

    public async Task<ManagedServiceChange<PlanView>> CreatePlanAsync(Plan plan, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        if (await context.Plans.AnyAsync(row => row.NormalizedName == plan.NormalizedName, cancellationToken))
        {
            return new(ManagedServiceOutcome.PlanNameTaken);
        }
        if (await CheckPolicyReferenceAsync(context, plan.QuotaPolicyReference, cancellationToken) is { } referenceProblem)
        {
            return new(referenceProblem);
        }
        context.Plans.Add(plan);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, ManagedServiceAuditActions.PlanCreated, null,
            ManagedServiceAuditActions.PlanTargetType, Id(plan.Id), new Dictionary<string, object?>
            {
                ["name"] = plan.Name,
                ["enabled"] = plan.Enabled,
                ["storageLimitBytes"] = plan.StorageLimitBytes,
                ["quotaPolicyReference"] = plan.QuotaPolicyReference
            }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return new(ManagedServiceOutcome.PlanNameTaken);
        }
        return new(ManagedServiceOutcome.Changed, ToView(plan, 0));
    }

    public async Task<ManagedServiceChange<PlanView>> UpdatePlanAsync(
        PlanId planId, string name, long? storageLimitBytes, string? quotaPolicyReference, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var plan = await context.Plans.SingleOrDefaultAsync(row => row.Id == planId, cancellationToken);
        if (plan is null)
        {
            return new(ManagedServiceOutcome.PlanNotFound);
        }
        if (plan.IsSystem)
        {
            return new(ManagedServiceOutcome.SystemPlanImmutable);
        }
        var normalized = ManagedServiceValidation.PlanName(name).Normalized;
        if (await context.Plans.AnyAsync(row => row.NormalizedName == normalized && row.Id != planId, cancellationToken))
        {
            return new(ManagedServiceOutcome.PlanNameTaken);
        }
        var requestedReference = ManagedServiceValidation.QuotaPolicyReference(quotaPolicyReference);
        if (!string.Equals(plan.QuotaPolicyReference, requestedReference, StringComparison.Ordinal)
            && await CheckPolicyReferenceAsync(context, requestedReference, cancellationToken) is { } referenceProblem)
        {
            return new(referenceProblem);
        }
        var (previousName, previousLimit, previousReference) = (plan.Name, plan.StorageLimitBytes, plan.QuotaPolicyReference);
        var outcome = ManagedServiceOutcome.Unchanged;
        if (plan.Update(name, storageLimitBytes, quotaPolicyReference, now))
        {
            var details = new Dictionary<string, object?>();
            if (!string.Equals(previousName, plan.Name, StringComparison.Ordinal))
            {
                details["previousName"] = previousName;
                details["name"] = plan.Name;
            }
            if (previousLimit != plan.StorageLimitBytes)
            {
                details["previousStorageLimitBytes"] = previousLimit;
                details["storageLimitBytes"] = plan.StorageLimitBytes;
            }
            if (!string.Equals(previousReference, plan.QuotaPolicyReference, StringComparison.Ordinal))
            {
                details["previousQuotaPolicyReference"] = previousReference;
                details["quotaPolicyReference"] = plan.QuotaPolicyReference;
            }
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, ManagedServiceAuditActions.PlanChanged, null,
                ManagedServiceAuditActions.PlanTargetType, Id(plan.Id), details));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return new(ManagedServiceOutcome.ConcurrentUpdate);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                return new(ManagedServiceOutcome.PlanNameTaken);
            }
            outcome = ManagedServiceOutcome.Changed;
            if (!string.Equals(previousReference, plan.QuotaPolicyReference, StringComparison.Ordinal))
            {
                await RecalculateTenantsOfPlanAsync(context, plan.Id, now, cancellationToken);
            }
        }
        return new(outcome, ToView(plan, await CountOpenAsync(context, plan.Id, cancellationToken)));
    }

    public async Task<ManagedServiceChange<PlanView>> SetPlanEnabledAsync(
        PlanId planId, bool enabled, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var plan = await context.Plans.SingleOrDefaultAsync(row => row.Id == planId, cancellationToken);
        if (plan is null)
        {
            return new(ManagedServiceOutcome.PlanNotFound);
        }
        if (plan.IsSystem)
        {
            return new(ManagedServiceOutcome.SystemPlanImmutable);
        }
        var outcome = ManagedServiceOutcome.Unchanged;
        if (plan.SetEnabled(enabled, now))
        {
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin,
                enabled ? ManagedServiceAuditActions.PlanEnabled : ManagedServiceAuditActions.PlanDisabled, null,
                ManagedServiceAuditActions.PlanTargetType, Id(plan.Id), new Dictionary<string, object?> { ["name"] = plan.Name }));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return new(ManagedServiceOutcome.ConcurrentUpdate);
            }
            outcome = ManagedServiceOutcome.Changed;
        }
        return new(outcome, ToView(plan, await CountOpenAsync(context, plan.Id, cancellationToken)));
    }

    public async Task<(bool TenantExists, SubscriptionRecord? Current)> GetCurrentSubscriptionAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        if (!await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken))
        {
            return (false, null);
        }
        var row = await Rows(context, tenantId)
            .OrderBy(item => item.Subscription.Status == SubscriptionStatus.Active || item.Subscription.Status == SubscriptionStatus.Suspended ? 0 : 1)
            .ThenByDescending(item => item.Subscription.CreatedAt).ThenByDescending(item => item.Subscription.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return (true, row is null ? null : (await ToRecordsAsync(context, [row], cancellationToken))[0]);
    }

    private static Expression<Func<Row, SubscriptionStatus>> EffectiveStatus(DateTimeOffset now) => row =>
        (row.Subscription.Status == SubscriptionStatus.Active || row.Subscription.Status == SubscriptionStatus.Suspended) && row.Subscription.EndsAt != null && row.Subscription.EndsAt <= now
            ? SubscriptionStatus.Expired : row.Subscription.Status;

    public async Task<PagedResult<SubscriptionRecord>?> ListSubscriptionsAsync(TenantId tenantId, ListQuery query, DateTimeOffset now, SubscriptionStatus? status, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        if (!await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken))
        {
            return null;
        }
        var sorts = SortMap<Row>.Create()
            .Date("startsAt", row => row.Subscription.StartsAt)
            .Text("plan", row => row.Plan.Name)
            .Ordinal("status", EffectiveStatus(now), SubscriptionStatus.Suspended, SubscriptionStatus.Superseded, SubscriptionStatus.Active, SubscriptionStatus.Expired);
        IQueryable<Row> queryable = Rows(context, tenantId)
            .ApplySearch(query, row => row.Plan.Name)
            .ApplySort(sorts, query, "startsAt", row => row.Subscription.Id);
        if (status is not null)
        {
            var effective = EffectiveStatus(now);
            var predicate = Expression.Lambda<Func<Row, bool>>(Expression.Equal(effective.Body, Expression.Constant(status.Value)), effective.Parameters);
            queryable = queryable.Where(predicate);
        }
        var page = await queryable.ToPagedResultAsync(query, cancellationToken);
        return new PagedResult<SubscriptionRecord>(await ToRecordsAsync(context, [.. page.Items], cancellationToken), page.TotalCount, page.Page, page.PageSize);
    }

    public async Task<ManagedServiceChange<SubscriptionAssignment>> AssignPlanAsync(
        TenantId tenantId, PlanId planId, StorageLimitOverride limitOverride, DateTimeOffset? endsAt, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockTenantAsync(context, tenantId, cancellationToken))
        {
            return new(ManagedServiceOutcome.TenantNotFound);
        }
        var planLocked = await context.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM plans WHERE \"Id\" = {planId.Value} FOR SHARE").ToListAsync(cancellationToken);
        var plan = planLocked.Count == 0 ? null : await context.Plans.AsNoTracking().SingleAsync(row => row.Id == planId, cancellationToken);
        if (plan is null)
        {
            return new(ManagedServiceOutcome.PlanNotFound);
        }
        if (!plan.Enabled)
        {
            return new(ManagedServiceOutcome.PlanDisabled);
        }
        var previous = await LoadOpenAsync(context, tenantId, cancellationToken);
        Dictionary<string, object?>? previousDetails = null;
        SubscriptionId? superseded = null;
        if (previous is not null)
        {
            var previousPlan = await context.Plans.AsNoTracking().SingleAsync(row => row.Id == previous.PlanId, cancellationToken);
            var live = !previous.IsPastEnd(now);
            if (live && previous.PlanId == planId)
            {
                return new(ManagedServiceOutcome.PlanAlreadyAssigned);
            }
            previousDetails = new Dictionary<string, object?>
            {
                [live ? "previousSubscriptionId" : "expiredSubscriptionId"] = Id(previous.Id),
                ["previousPlanId"] = Id(previous.PlanId),
                ["previousPlanName"] = previousPlan.Name,
                ["previousStatus"] = previous.Status.ToString()
            };
            if (live)
            {
                previous.Supersede(now);
                superseded = previous.Id;
            }
            else
            {
                previous.Expire(now);
            }
            await context.SaveChangesAsync(cancellationToken);
        }
        var subscription = TenantSubscription.Start(tenantId, planId, limitOverride, now, endsAt, actor);
        var tenant = await context.Tenants.SingleAsync(row => row.Id == tenantId, cancellationToken);
        tenant.ScheduleBackupDeletion(subscription.EndsAt, deletionOptions.GracePeriod);
        await CancelPendingExpiryDeletionsAsync(context, tenantId, now, cancellationToken, EffectiveStorageLimit.Resolve(plan.StorageLimitBytes, subscription.Override));
        context.TenantSubscriptions.Add(subscription);
        var details = new Dictionary<string, object?>
        {
            ["planId"] = Id(plan.Id),
            ["planName"] = plan.Name,
            ["planStorageLimitBytes"] = plan.StorageLimitBytes,
            ["storageLimitOverrideKind"] = limitOverride.Kind.ToString(),
            ["storageLimitOverrideBytes"] = limitOverride.Bytes,
            ["startsAt"] = subscription.StartsAt,
            ["endsAt"] = subscription.EndsAt
        };
        foreach (var (key, value) in previousDetails ?? [])
        {
            details[key] = value;
        }
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin,
            superseded is null ? ManagedServiceAuditActions.SubscriptionAssigned : ManagedServiceAuditActions.SubscriptionChanged, tenantId,
            ManagedServiceAuditActions.SubscriptionTargetType, Id(subscription.Id), details));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            var effectivePolicy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
            await TenantUsageEngine.EnsureCurrentAsync(context, tenantId, effectivePolicy, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception) || exception is DbUpdateConcurrencyException)
        {
            return new(ManagedServiceOutcome.ConcurrentUpdate);
        }
        var record = (await ToRecordsAsync(context, [new Row { Subscription = subscription, Plan = plan }], cancellationToken))[0];
        return new(ManagedServiceOutcome.Changed, new SubscriptionAssignment(record, superseded));
    }

    public async Task<BackupDeletionState?> GetBackupDeletionStateAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        var tenant = await context.Tenants.AsNoTracking().SingleOrDefaultAsync(row => row.Id == tenantId, cancellationToken);
        return tenant is null ? null : DeletionState(tenant, now);
    }

    public async Task<BackupDeletionState?> SetBackupDeletionPausedAsync(TenantId tenantId, bool paused, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            if (!await LockTenantAsync(context, tenantId, cancellationToken)) return null;
            var tenant = await context.Tenants.SingleAsync(row => row.Id == tenantId, cancellationToken);
            if (tenant.BackupDeletionPaused == paused) return DeletionState(tenant, now);
            tenant.SetBackupDeletionPaused(paused);
            var cancelled = paused ? await CancelPendingExpiryDeletionsAsync(context, tenantId, now, cancellationToken, await PackageLimitAsync(context, tenantId, cancellationToken)) : 0;
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin,
                paused ? "backup_deletion.paused" : "backup_deletion.resumed", tenantId,
                "tenant", tenantId.Value.ToString("D"), new Dictionary<string, object?> { ["paused"] = paused, ["artifactsRestored"] = cancelled }));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 3)
            {
                continue;
            }
            await transaction.CommitAsync(cancellationToken);
            return DeletionState(tenant, now);
        }
    }

    public async Task<IReadOnlyList<BackupDeletionRecordView>> ListBackupDeletionRecordsAsync(TenantId tenantId, int limit, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        return await context.BackupDeletionRecords.AsNoTracking().Where(record => record.TenantId == tenantId.Value)
            .OrderByDescending(record => record.DeletedAt).ThenBy(record => record.ArtifactId).Take(Math.Clamp(limit, 1, 200))
            .Select(record => new BackupDeletionRecordView(record.ArtifactId, record.JobId, record.SizeBytes, record.CreatedAt, record.DeletedAt, record.Reason))
            .ToListAsync(cancellationToken);
    }

    private static async Task<EffectiveStorageLimit> PackageLimitAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken)
    {
        var subscription = await LoadOpenAsync(context, tenantId, cancellationToken);
        if (subscription is null) return new(false, 0, EffectiveStorageLimitSource.Plan);
        var plan = await context.Plans.AsNoTracking().SingleAsync(row => row.Id == subscription.PlanId, cancellationToken);
        return EffectiveStorageLimit.Resolve(plan.StorageLimitBytes, subscription.Override);
    }

    private static async Task<int> CancelPendingExpiryDeletionsAsync(
        PlatformDbContext context, TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken, EffectiveStorageLimit limit)
    {
        var artifacts = await context.BackupArtifacts.Include(a => a.Replicas)
            .Where(a => a.TenantId == tenantId && a.Replicas.Any(r => r.Status == BackupReplicaStatus.DeletePending && r.DeleteReason == BackupDeleteReason.PlanExpired))
            .AsSplitQuery().OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).ToListAsync(cancellationToken);
        if (artifacts.Count == 0) return 0;
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        if (limit is not { IsUnlimited: false, Bytes: { } cap } || policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups)
            return artifacts.Count(a => a.CancelDelete(now, null, BackupDeleteReason.PlanExpired) > 0);
        var connections = await TenantUsageEngine.LoadConnectionFactsAsync(context, tenantId, cancellationToken);
        var used = QuotaStateResolver.Committed(
            await TenantUsageEngine.ComputeUsedAsync(context, tenantId, policy, cancellationToken),
            await TenantUsageEngine.ComputeReservedAsync(context, tenantId, cancellationToken));
        var restored = 0;
        foreach (var artifact in artifacts)
        {
            ReplicaFact Fact(BackupReplica replica, bool restore) => new(artifact.Id, artifact.SizeBytes, replica.SizeBytes, connections[replica.StorageConnectionId],
                restore && replica.Status == BackupReplicaStatus.DeletePending && replica.DeleteReason == BackupDeleteReason.PlanExpired ? BackupReplicaStatus.Available : replica.Status,
                replica.VerificationState == "Verified");
            var added = QuotaAccounting.Contribution(policy, artifact.Replicas.Select(replica => Fact(replica, true)))
                - QuotaAccounting.Contribution(policy, artifact.Replicas.Select(replica => Fact(replica, false)));
            if (added > 0 && (used > cap || added > cap - used)) break;
            used += added;
            if (artifact.CancelDelete(now, null, BackupDeleteReason.PlanExpired) > 0) restored++;
        }
        return restored;
    }

    private static BackupDeletionState DeletionState(BackupPlatform.Domain.Tenancy.Tenant tenant, DateTimeOffset now) =>
        new(tenant.BackupDeletionStartsAt <= now ? tenant.BackupDeletionDeadline : null, tenant.BackupDeletionPaused);

    public Task<ManagedServiceChange<SubscriptionRecord>> SuspendAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) =>
        TransitionAsync(tenantId, actor, now, ManagedServiceAuditActions.SubscriptionSuspended,
            subscription => { subscription.Suspend(now); return null; }, cancellationToken);

    public Task<ManagedServiceChange<SubscriptionRecord>> ResumeAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) =>
        TransitionAsync(tenantId, actor, now, ManagedServiceAuditActions.SubscriptionResumed,
            subscription => { subscription.Resume(now); return null; }, cancellationToken);

    public async Task<ManagedServiceChange<SubscriptionRecord>> RemoveAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockTenantAsync(context, tenantId, cancellationToken))
        {
            return new(ManagedServiceOutcome.TenantNotFound);
        }
        var subscription = await LoadOpenAsync(context, tenantId, cancellationToken);
        if (subscription is null)
        {
            return new(ManagedServiceOutcome.SubscriptionNotFound);
        }
        var plan = await context.Plans.AsNoTracking().SingleAsync(row => row.Id == subscription.PlanId, cancellationToken);
        var previousStatus = subscription.Status;
        try
        {
            subscription.End(now);
        }
        catch (SubscriptionTransitionException exception)
        {
            return new(ManagedServiceOutcome.InvalidTransition, null, exception.Code);
        }
        var tenant = await context.Tenants.SingleAsync(row => row.Id == tenantId, cancellationToken);
        tenant.ScheduleBackupDeletion(subscription.EndsAt, deletionOptions.GracePeriod);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, ManagedServiceAuditActions.SubscriptionRemoved, tenantId,
            ManagedServiceAuditActions.SubscriptionTargetType, Id(subscription.Id), new Dictionary<string, object?>
            {
                ["planId"] = Id(plan.Id),
                ["planName"] = plan.Name,
                ["planStorageLimitBytes"] = plan.StorageLimitBytes,
                ["previousStatus"] = previousStatus.ToString(),
                ["status"] = subscription.Status.ToString(),
                ["endsAt"] = subscription.EndsAt
            }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception) || exception is DbUpdateConcurrencyException)
        {
            return new(ManagedServiceOutcome.ConcurrentUpdate);
        }
        var record = (await ToRecordsAsync(context, [new Row { Subscription = subscription, Plan = plan }], cancellationToken))[0];
        return new(ManagedServiceOutcome.Changed, record);
    }

    public Task<ManagedServiceChange<SubscriptionRecord>> SetStorageLimitOverrideAsync(
        TenantId tenantId, StorageLimitOverride limitOverride, UserId actor, DateTimeOffset now, CancellationToken cancellationToken) =>
        TransitionAsync(tenantId, actor, now, ManagedServiceAuditActions.StorageLimitOverrideChanged, subscription =>
        {
            var previous = subscription.Override;
            return subscription.ChangeOverride(limitOverride, now)
                ? new Dictionary<string, object?>
                {
                    ["previousKind"] = previous.Kind.ToString(),
                    ["previousBytes"] = previous.Bytes,
                    ["kind"] = limitOverride.Kind.ToString(),
                    ["bytes"] = limitOverride.Bytes
                }
                : null;
        }, cancellationToken);

    private async Task<ManagedServiceChange<SubscriptionRecord>> TransitionAsync(
        TenantId tenantId, UserId actor, DateTimeOffset now, string action, Func<TenantSubscription, Dictionary<string, object?>?> change, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockTenantAsync(context, tenantId, cancellationToken))
        {
            return new(ManagedServiceOutcome.TenantNotFound);
        }
        var subscription = await context.TenantSubscriptions
            .OrderBy(row => row.Status == SubscriptionStatus.Active || row.Status == SubscriptionStatus.Suspended ? 0 : 1)
            .ThenByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .FirstOrDefaultAsync(row => row.TenantId == tenantId, cancellationToken);
        if (subscription is null)
        {
            return new(ManagedServiceOutcome.SubscriptionNotFound);
        }
        var plan = await context.Plans.AsNoTracking().SingleAsync(row => row.Id == subscription.PlanId, cancellationToken);
        var previousStatus = subscription.Status;
        Dictionary<string, object?>? extra;
        try
        {
            extra = change(subscription);
        }
        catch (SubscriptionTransitionException exception)
        {
            return new(ManagedServiceOutcome.InvalidTransition, null, exception.Code);
        }
        var outcome = ManagedServiceOutcome.Unchanged;
        if (extra is not null || subscription.Status != previousStatus)
        {
            var details = new Dictionary<string, object?>
            {
                ["planId"] = Id(plan.Id),
                ["planName"] = plan.Name,
                ["previousStatus"] = previousStatus.ToString(),
                ["status"] = subscription.Status.ToString()
            };
            foreach (var (key, value) in extra ?? [])
            {
                details[key] = value;
            }
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, action, tenantId,
                ManagedServiceAuditActions.SubscriptionTargetType, Id(subscription.Id), details));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception) || exception is DbUpdateConcurrencyException)
            {
                return new(ManagedServiceOutcome.ConcurrentUpdate);
            }
            outcome = ManagedServiceOutcome.Changed;
        }
        var record = (await ToRecordsAsync(context, [new Row { Subscription = subscription, Plan = plan }], cancellationToken))[0];
        return new(outcome, record);
    }

    private static Task<bool> LockTenantAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken) =>
        TenantUsageEngine.LockTenantAsync(context, tenantId, cancellationToken);

    private static async Task<ManagedServiceOutcome?> CheckPolicyReferenceAsync(PlatformDbContext context, string? reference, CancellationToken cancellationToken)
    {
        if (reference is null)
        {
            return null;
        }
        var enabled = await context.QuotaPolicies.AsNoTracking().Where(policy => policy.Key == reference).Select(policy => (bool?)policy.Enabled).SingleOrDefaultAsync(cancellationToken);
        return enabled switch
        {
            null => ManagedServiceOutcome.QuotaPolicyNotFound,
            false => ManagedServiceOutcome.QuotaPolicyDisabled,
            _ => null
        };
    }

    private async Task RecalculateTenantsOfPlanAsync(PlatformDbContext context, PlanId planId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenants = await context.TenantSubscriptions.AsNoTracking()
            .Where(row => row.PlanId == planId && (row.Status == SubscriptionStatus.Active || row.Status == SubscriptionStatus.Suspended))
            .Select(row => row.TenantId).ToListAsync(cancellationToken);
        foreach (var tenantId in tenants)
        {
            await usage.ReconcileAsync(tenantId, null, time.GetUtcNow(), cancellationToken);
        }
    }

    private static Task<TenantSubscription?> LoadOpenAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken) =>
        context.TenantSubscriptions.SingleOrDefaultAsync(
            row => row.TenantId == tenantId && (row.Status == SubscriptionStatus.Active || row.Status == SubscriptionStatus.Suspended), cancellationToken);

    private static Task<int> CountOpenAsync(PlatformDbContext context, PlanId planId, CancellationToken cancellationToken) =>
        context.TenantSubscriptions.CountAsync(
            row => row.PlanId == planId && (row.Status == SubscriptionStatus.Active || row.Status == SubscriptionStatus.Suspended), cancellationToken);

    private sealed class Row
    {
        public required TenantSubscription Subscription { get; init; }
        public required Plan Plan { get; init; }
    }

    private static IQueryable<Row> Rows(PlatformDbContext context, TenantId tenantId) =>
        from subscription in context.TenantSubscriptions.AsNoTracking()
        where subscription.TenantId == tenantId
        join plan in context.Plans.AsNoTracking() on subscription.PlanId equals plan.Id
        select new Row { Subscription = subscription, Plan = plan };

    private static async Task<List<SubscriptionRecord>> ToRecordsAsync(PlatformDbContext context, IReadOnlyList<Row> rows, CancellationToken cancellationToken)
    {
        var userIds = rows.Where(row => row.Subscription.AssignedByUserId is not null).Select(row => row.Subscription.AssignedByUserId!).Distinct().ToArray();
        var names = userIds.Length == 0 ? [] : await context.Users.AsNoTracking().Where(user => userIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
        return rows.Select(row => new SubscriptionRecord(
            row.Subscription, row.Plan, row.Subscription.AssignedByUserId is null ? null : names.GetValueOrDefault(row.Subscription.AssignedByUserId))).ToList();
    }

    private static PlanView ToView(Plan plan, int tenantCount) => new(
        plan.Id, plan.Name, plan.Enabled, plan.StorageLimitBytes, plan.QuotaPolicyReference, plan.PolicyConfigurationVersion,
        plan.IsSystem, plan.SystemKey, tenantCount, plan.CreatedAt, plan.UpdatedAt);

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static string Id(PlanId id) => id.Value.ToString("D");

    private static string Id(SubscriptionId id) => id.Value.ToString("D");
}

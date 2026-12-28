using System.Text.RegularExpressions;
using BackupPlatform.Agents.Enrollment;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;
using BackupPlatform.ManagedService.Subscriptions;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Infrastructure.Platform;

public sealed class PostgreSqlPlatformAdministrationStore(DbContextOptions<PlatformDbContext> options) : IPlatformAdministrationStore
{
    public async Task<PlatformCounts> GetCountsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return new PlatformCounts(
            await context.Tenants.LongCountAsync(cancellationToken),
            await context.Users.LongCountAsync(cancellationToken),
            await context.BackupJobs.LongCountAsync(job => job.Enabled && !context.Agents.Any(agent => agent.TenantId == job.TenantId && agent.Id == job.AgentId && agent.Status == AgentStatus.Revoked), cancellationToken),
            await FailedRunsSince(context, now.AddHours(-24)).LongCountAsync(cancellationToken));
    }

    public async Task<long> CountFailedRunsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await FailedRunsSince(context, now.AddHours(-24)).LongCountAsync(cancellationToken);
    }

    private static IQueryable<BackupRun> FailedRunsSince(PlatformDbContext context, DateTimeOffset since) =>
        context.BackupRuns.Where(run => run.CompletedAt >= since && (run.Status == BackupStatus.Failed || run.Status == BackupStatus.AgentLost));

    public async Task<StoppedDeletionCounts> CountStoppedDeletionsAsync(CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var rows = await context.Database.SqlQuery<StoppedRow>($"""
            WITH stopped AS (
                SELECT r."TenantId", t."Name", COUNT(*)::int AS "Copies",
                       SUM(CASE WHEN r."ExecutionLocation" = 'Backend' AND r."StorageProvider" NOT IN ({StorageProviderTypes.Sftp}, {StorageProviderTypes.GoogleDrive})
                           AND r."DeleteOperationId" IS NULL THEN 1 ELSE 0 END)::int AS "Retryable"
                FROM backup_replicas r
                JOIN tenants t ON t."Id" = r."TenantId"
                WHERE r."Status" = 'DeleteFailed' AND r."DeleteNextAttemptAt" IS NULL AND r."DeleteAbandonedAt" IS NULL
                GROUP BY r."TenantId", t."Name"
            ), ranked AS (
                SELECT "TenantId", "Name", "Copies",
                       SUM("Copies") OVER () AS "TotalCopies",
                       SUM("Retryable") OVER () AS "TotalRetryable",
                       COUNT(*) OVER () AS "TotalTenants",
                       ROW_NUMBER() OVER (ORDER BY "Copies" DESC, "Name") AS "Rank"
                FROM stopped
            )
            SELECT "TotalCopies"::int AS "Copies", "TotalTenants"::int AS "Tenants", "TotalRetryable"::int AS "Retryable",
                   "TenantId", "Name", "Copies" AS "TenantCopies"
            FROM ranked
            WHERE "Rank" <= 3
            ORDER BY "Rank"
            """).ToListAsync(cancellationToken);
        return rows.Count == 0
            ? new StoppedDeletionCounts(0, 0, 0, [])
            : new StoppedDeletionCounts(rows[0].Copies, rows[0].Tenants, rows[0].Retryable,
                rows.Select(row => new StoppedDeletionCustomer(row.TenantId, row.Name, row.TenantCopies)).ToList());
    }

    private sealed class StoppedRow
    {
        public int Copies { get; set; }
        public int Tenants { get; set; }
        public int Retryable { get; set; }
        public Guid TenantId { get; set; }
        public required string Name { get; set; }
        public int TenantCopies { get; set; }
    }

    private sealed class TenantRow
    {
        public required TenantId Id { get; init; }
        public required string Name { get; init; }
        public required int MemberCount { get; init; }
        public required int AgentCount { get; init; }
        public required bool EnrollmentEnabled { get; init; }
        public Guid? PlanId { get; init; }
        public string? PlanName { get; init; }
    }

    private static readonly SortMap<TenantRow> TenantSorts = SortMap<TenantRow>.Create()
        .Text("name", row => row.Name)
        .Value("memberCount", row => row.MemberCount)
        .Value("agentCount", row => row.AgentCount)
        .Ordinal("enrollmentEnabled", row => row.EnrollmentEnabled, true, false);

    public async Task<PagedResult<PlatformTenantItem>> ListTenantsAsync(ListQuery query, PlatformTenantFilter filter, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var tenants = context.Tenants.AsNoTracking();
        var openSubscriptions = OpenSubscriptions(context);
        if (filter.StoppedDeletions == true)
        {
            tenants = tenants.Where(tenant => context.BackupReplicas.Any(replica => replica.TenantId == tenant.Id
                && replica.Status == BackupReplicaStatus.DeleteFailed && replica.DeleteNextAttemptAt == null && replica.DeleteAbandonedAt == null));
        }
        if (filter.PlanId is { } planId)
        {
            var wanted = new PlanId(planId);
            tenants = tenants.Where(tenant => openSubscriptions.Any(subscription => subscription.TenantId == tenant.Id && subscription.PlanId == wanted));
        }
        else if (filter.Unassigned == true)
        {
            tenants = tenants.Where(tenant => !openSubscriptions.Any(subscription => subscription.TenantId == tenant.Id));
        }
        if (filter.EnrollmentEnabled is { } enrollmentEnabled)
        {
            tenants = enrollmentEnabled
                ? tenants.Where(tenant => !context.TenantAgentEnrollmentPolicies.Any(policy => policy.TenantId == tenant.Id && !policy.IsEnabled))
                : tenants.Where(tenant => context.TenantAgentEnrollmentPolicies.Any(policy => policy.TenantId == tenant.Id && !policy.IsEnabled));
        }
        var page = await TenantRows(context, tenants)
            .ApplySearch(query, row => row.Name)
            .ApplySort(TenantSorts, query, "name", row => row.Id)
            .ToPagedResultAsync(query, cancellationToken);
        return new PagedResult<PlatformTenantItem>(page.Items.Select(ToItem).ToList(), page.TotalCount, page.Page, page.PageSize);
    }

    public async Task<PlatformTenantDetail?> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var tenant = await context.Tenants.AsNoTracking().SingleOrDefaultAsync(row => row.Id == tenantId, cancellationToken);
        if (tenant is null)
        {
            return null;
        }
        var policy = await context.TenantAgentEnrollmentPolicies.AsNoTracking().SingleOrDefaultAsync(row => row.TenantId == tenantId, cancellationToken);
        return new PlatformTenantDetail(
            tenant.Id, tenant.Name,
            await context.TenantMemberships.CountAsync(membership => membership.TenantId == tenantId, cancellationToken),
            await context.BackupJobs.CountAsync(job => job.TenantId == tenantId && job.Enabled && !context.Agents.Any(agent => agent.TenantId == job.TenantId && agent.Id == job.AgentId && agent.Status == AgentStatus.Revoked), cancellationToken),
            policy?.IsEnabled ?? TenantAgentEnrollmentPolicy.EnabledByDefault, policy?.ChangedAt);
    }

    public async Task<bool> IsTenantDeletingAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId && tenant.DeletionRequestedAt != null, cancellationToken);
    }

    public async Task<bool> IsVerifiedTenantDeletingAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        return await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId && tenant.DeletionRequestedAt != null, cancellationToken);
    }

    public async Task<PlatformChangeOutcome> RequestTenantDeletionAsync(TenantId tenantId, string? confirmation, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM tenants WHERE \"Id\" = {tenantId.Value} FOR UPDATE", cancellationToken);
        var tenant = await context.Tenants.SingleOrDefaultAsync(row => row.Id == tenantId, cancellationToken);
        if (tenant is null) return PlatformChangeOutcome.TenantNotFound;
        if (!string.Equals(tenant.Name, confirmation, StringComparison.Ordinal)) return PlatformChangeOutcome.ConfirmationMismatch;
        if (tenant.DeletionRequestedAt is not null) return PlatformChangeOutcome.Unchanged;
        tenant.RequestDeletion(now);
        var tokens = await context.EnrollmentTokens.Where(token => token.TenantId == tenantId && token.ConsumedAt == null && token.RevokedAt == null).ToListAsync(cancellationToken);
        foreach (var token in tokens) token.Revoke(actor, now);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, "tenant.deletion_requested", tenantId,
            "tenant", Id(tenantId), new Dictionary<string, object?> { ["name"] = tenant.Name }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return PlatformChangeOutcome.Changed;
    }

    public async Task<TenantDeletionStatus?> GetTenantDeletionAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        var tenant = await context.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
        if (tenant is null) return null;
        var counts = await context.BackupReplicas.Where(r => r.TenantId == tenantId).GroupBy(_ => 1).Select(group => new
        {
            Total = group.Count(),
            Deleted = group.Count(r => r.Status == BackupReplicaStatus.Deleted),
            Unverified = group.Count(r => r.Status != BackupReplicaStatus.Deleted && r.DeleteAbandonedAt != null),
            Stopped = group.Count(r => r.Status == BackupReplicaStatus.DeleteFailed && r.DeleteNextAttemptAt == null && r.DeleteAbandonedAt == null),
            Retryable = group.Count(r => r.Status == BackupReplicaStatus.DeleteFailed && r.DeleteNextAttemptAt == null && r.DeleteAbandonedAt == null
                && r.ExecutionLocation == BackupStorageExecutionLocation.Backend && r.StorageProvider != StorageProviderTypes.Sftp
                && r.StorageProvider != StorageProviderTypes.GoogleDrive && r.DeleteOperationId == null)
        }).SingleOrDefaultAsync(cancellationToken);
        return counts is null
            ? new TenantDeletionStatus(tenant.DeletionRequestedAt, 0, 0, 0, 0, 0)
            : new TenantDeletionStatus(tenant.DeletionRequestedAt, counts.Deleted, counts.Total - counts.Deleted - counts.Unverified - counts.Stopped,
                counts.Stopped, counts.Retryable, counts.Unverified);
    }

    private sealed class DeletionReplicaRow
    {
        public required Guid Id { get; init; }
        public required string FileName { get; init; }
        public required string Provider { get; init; }
        public string? StorageName { get; init; }
        public required int StateRank { get; init; }
        public required BackupReplica Replica { get; init; }
    }

    private static readonly string[] DeletionStates = [TenantDeletionReplicaStates.Stopped, TenantDeletionReplicaStates.Waiting, TenantDeletionReplicaStates.Unverified];

    private static readonly SortMap<DeletionReplicaRow> DeletionReplicaSorts = SortMap<DeletionReplicaRow>.Create()
        .Value("state", row => row.StateRank)
        .Text("fileName", row => row.FileName)
        .Text("storageName", row => row.StorageName);

    public async Task<PlatformChange<PagedResult<TenantDeletionReplica>>> ListTenantDeletionReplicasAsync(TenantId tenantId, ListQuery query, string? state, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        var tenant = await context.Tenants.Where(t => t.Id == tenantId).Select(t => new { t.DeletionRequestedAt }).SingleOrDefaultAsync(cancellationToken);
        if (tenant is null) return new(PlatformChangeOutcome.TenantNotFound);
        if (tenant.DeletionRequestedAt is null) return new(PlatformChangeOutcome.DeletionNotReady);
        var rows = from replica in context.BackupReplicas.AsNoTracking()
                   where replica.TenantId == tenantId && replica.Status != BackupReplicaStatus.Deleted
                   join connection in context.StorageConnections.AsNoTracking()
                       on new { replica.TenantId, Id = replica.StorageConnectionId } equals new { connection.TenantId, connection.Id } into connections
                   from connection in connections.DefaultIfEmpty()
                   select new DeletionReplicaRow
                   {
                       Id = replica.Id, Replica = replica, FileName = Regex.Replace(replica.Key, "^.*/", ""), Provider = replica.StorageProvider,
                       StorageName = connection == null ? null : connection.Name,
                       StateRank = replica.DeleteAbandonedAt != null ? 2 : replica.Status == BackupReplicaStatus.DeleteFailed && replica.DeleteNextAttemptAt == null ? 0 : 1
                   };
        if (state is not null)
        {
            var rank = Array.IndexOf(DeletionStates, state);
            rows = rows.Where(row => row.StateRank == rank);
        }
        var page = await rows
            .ApplySearch(query, row => row.FileName, row => row.StorageName)
            .ApplySort(DeletionReplicaSorts, query, "state", row => row.Id)
            .ToPagedResultAsync(query, cancellationToken);
        return new(PlatformChangeOutcome.Changed, new([.. page.Items.Select(row => new TenantDeletionReplica(row.Id, row.FileName, row.Provider,
            row.StorageName, DeletionStates[row.StateRank], row.Replica.CanRetryDelete, row.Replica.DeleteFailureCode))], page.TotalCount, page.Page, page.PageSize));
    }

    public async Task<PlatformChange<TenantDeletionRetry>> RetryStoppedTenantDeletionAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM tenants WHERE \"Id\" = {tenantId.Value} FOR UPDATE", cancellationToken);
        var tenant = await context.Tenants.SingleOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
        if (tenant is null) return new(PlatformChangeOutcome.TenantNotFound);
        var retried = await context.BackupReplicas
            .Where(r => r.TenantId == tenantId && r.Status == BackupReplicaStatus.DeleteFailed && r.DeleteNextAttemptAt == null && r.DeleteAbandonedAt == null
                && r.ExecutionLocation == BackupStorageExecutionLocation.Backend && r.StorageProvider != StorageProviderTypes.Sftp
                && r.StorageProvider != StorageProviderTypes.GoogleDrive && r.DeleteOperationId == null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.DeleteNextAttemptAt, now), cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.TenantDeletionRetryRequested, tenantId,
            "tenant", Id(tenantId), new Dictionary<string, object?> { ["replicas"] = retried }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(PlatformChangeOutcome.Changed, new TenantDeletionRetry(retried));
    }

    private static bool Retry(PlatformDbContext context, BackupReplica replica, UserId actor, DateTimeOffset now)
    {
        if (!replica.RetryDelete(now)) return false;
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.BackupReplicaDeleteRetryRequested, replica.TenantId,
            "backup_replica", replica.Id.ToString("D"), new Dictionary<string, object?>
            {
                ["artifactId"] = replica.ArtifactId.ToString("D"), ["failureCode"] = replica.DeleteFailureCode, ["attempt"] = replica.DeleteAttempts
            }));
        return true;
    }

    public async Task<PlatformChangeOutcome> RetryTenantDeletionReplicaAsync(TenantId tenantId, Guid replicaId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateScoped(options, tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM tenants WHERE \"Id\" = {tenantId.Value} FOR UPDATE", cancellationToken);
        var tenant = await context.Tenants.SingleOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
        if (tenant is null) return PlatformChangeOutcome.TenantNotFound;
        if (tenant.DeletionRequestedAt is null) return PlatformChangeOutcome.DeletionNotReady;
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM backup_replicas WHERE \"Id\" = {replicaId} AND \"TenantId\" = {tenantId.Value} FOR UPDATE", cancellationToken);
        var replica = await context.BackupReplicas.SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == replicaId && r.Status != BackupReplicaStatus.Deleted, cancellationToken);
        if (replica is null) return PlatformChangeOutcome.ReplicaNotFound;
        if (!Retry(context, replica, actor, now)) return PlatformChangeOutcome.ReplicaNotRetryable;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return PlatformChangeOutcome.Changed;
    }

    public async Task<PlatformChangeOutcome> ForceFinishTenantDeletionAsync(TenantId tenantId, string? confirmation, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM tenants WHERE \"Id\" = {tenantId.Value} FOR UPDATE", cancellationToken);
        var tenant = await context.Tenants.SingleOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
        if (tenant is null) return PlatformChangeOutcome.TenantNotFound;
        if (!string.Equals(tenant.Name, confirmation, StringComparison.Ordinal)) return PlatformChangeOutcome.ConfirmationMismatch;
        if (tenant.DeletionRequestedAt is null) return PlatformChangeOutcome.DeletionNotReady;
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM backup_replicas WHERE \"TenantId\" = {tenantId.Value} FOR UPDATE", cancellationToken);
        var replicas = await context.BackupReplicas.Where(r => r.TenantId == tenantId && r.Status != BackupReplicaStatus.Deleted).ToListAsync(cancellationToken);
        if (replicas.Any(r => r.DeleteAfter is null || r.DeleteAfter > now || (r.DeleteAbandonedAt is null && !(r.AgentExecuted
                ? r.Status == BackupReplicaStatus.DeleteFailed || r.WaitingForAgent
                : r.Status == BackupReplicaStatus.DeleteFailed && r.DeleteNextAttemptAt is null))))
            return PlatformChangeOutcome.DeletionNotReady;
        foreach (var replica in replicas.Where(r => r.DeleteAbandonedAt is null))
        {
            if (!replica.AbandonDelete(now)) return PlatformChangeOutcome.DeletionNotReady;
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, "tenant.deletion_replica_abandoned", tenantId,
                "backup_replica", replica.Id.ToString("D"), new Dictionary<string, object?>
                {
                    ["artifactId"] = replica.ArtifactId, ["provider"] = replica.StorageProvider,
                    ["target"] = replica.StorageTarget, ["key"] = replica.Key, ["absenceVerified"] = false
                }));
        }
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, "tenant.deletion_force_finished", tenantId,
            "tenant", Id(tenantId), new Dictionary<string, object?> { ["unverifiedReplicas"] = replicas.Count }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return PlatformChangeOutcome.Changed;
    }

    private static Task<bool> NameTakenAsync(PlatformDbContext context, string name, TenantId? except, CancellationToken cancellationToken)
    {
        var normalized = name.Trim().ToLower();
        return context.Tenants.AnyAsync(row => row.Name.ToLower() == normalized && row.Id != except, cancellationToken);
    }

    private static bool IsNameConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_tenants_name" };

    public async Task<PlatformChange<PlatformTenantItem>> CreateTenantAsync(
        string name, Guid storageAreaId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({StorageLocks.WorkspaceBinding})", cancellationToken);
        if (await NameTakenAsync(context, name, null, cancellationToken)) return new(PlatformChangeOutcome.TenantNameTaken);
        var area = storageAreaId == Guid.Empty
            ? null
            : await context.StorageAreas.SingleOrDefaultAsync(item => item.Id == storageAreaId, cancellationToken);
        if (area is null) return new(PlatformChangeOutcome.StorageAreaUnavailable);
        if (!area.Enabled) return new(PlatformChangeOutcome.AreaDisabled);
        var tenant = new Tenant(TenantId.New(), name);
        context.Tenants.Add(tenant);
        context.WorkspaceStorageBindings.Add(new WorkspaceStorageBinding(tenant.Id, area.Id, now));
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.TenantCreated, tenant.Id,
            "tenant", Id(tenant.Id), new Dictionary<string, object?> { ["name"] = tenant.Name }));
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.StorageAreaWorkspaceAssigned, null,
            "storage_area", area.Id.ToString("D"), new Dictionary<string, object?> { ["workspaceId"] = tenant.Id.ToString() }));
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (IsNameConflict(exception)) { return new(PlatformChangeOutcome.TenantNameTaken); }
        await transaction.CommitAsync(cancellationToken);
        return new(PlatformChangeOutcome.Changed, new PlatformTenantItem(tenant.Id, tenant.Name, 0, 0, TenantAgentEnrollmentPolicy.EnabledByDefault, null, null));
    }

    public async Task<PlatformChange<PlatformTenantItem>> RenameTenantAsync(
        TenantId tenantId, string name, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var tenant = await context.Tenants.SingleOrDefaultAsync(row => row.Id == tenantId, cancellationToken);
        if (tenant is null)
        {
            return new(PlatformChangeOutcome.TenantNotFound);
        }
        if (await NameTakenAsync(context, name, tenantId, cancellationToken)) return new(PlatformChangeOutcome.TenantNameTaken);
        var previous = tenant.Name;
        tenant.Rename(name);
        var outcome = PlatformChangeOutcome.Unchanged;
        if (!string.Equals(previous, tenant.Name, StringComparison.Ordinal))
        {
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.TenantRenamed, tenantId,
                "tenant", Id(tenantId), new Dictionary<string, object?> { ["previousName"] = previous, ["name"] = tenant.Name }));
            try { await context.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException exception) when (IsNameConflict(exception)) { return new(PlatformChangeOutcome.TenantNameTaken); }
            outcome = PlatformChangeOutcome.Changed;
        }
        await transaction.CommitAsync(cancellationToken);
        var row = await TenantRows(context, context.Tenants.AsNoTracking().Where(row => row.Id == tenantId)).SingleAsync(cancellationToken);
        return new(outcome, ToItem(row));
    }

    private sealed class UserRow
    {
        public required UserId Id { get; init; }
        public required string DisplayName { get; init; }
        public string? Login { get; init; }
        public string? Email { get; init; }
        public required UserRole Role { get; init; }
        public required int MembershipCount { get; init; }
        public required bool IsManuallyDisabled { get; init; }
        public required bool IsNoMembershipDisabled { get; init; }
        public string? ManualDisableReason { get; init; }
        public DateTimeOffset? DeletionRequestedAt { get; init; }
    }

    private static readonly SortMap<UserRow> UserSorts = SortMap<UserRow>.Create()
        .Text("displayName", row => row.DisplayName)
        .Text("username", row => row.Login)
        .Text("email", row => row.Email)
        .Ordinal("role", row => row.Role, UserRole.UserAdmin, UserRole.PlatformAdmin)
        .Value("membershipCount", row => row.MembershipCount)
        .Ordinal("isDisabled", row => row.IsManuallyDisabled || row.IsNoMembershipDisabled || row.DeletionRequestedAt != null, true, false);

    private static IQueryable<UserRow> UsersQuery(PlatformOperationsDbContext context) =>
        from user in context.Users.AsNoTracking()
        join credential in context.PasswordCredentials.AsNoTracking() on user.Id equals credential.UserId into joined
        from credential in joined.DefaultIfEmpty()
        select new UserRow
        {
            Id = user.Id, DisplayName = user.DisplayName, Role = user.Role,
            IsManuallyDisabled = user.IsManuallyDisabled, IsNoMembershipDisabled = user.IsNoMembershipDisabled,
            ManualDisableReason = user.ManualDisableReason, DeletionRequestedAt = user.DeletionRequestedAt,
            Login = credential == null ? null : credential.LoginIdentifier, Email = credential == null ? null : credential.Email,
            MembershipCount = context.TenantMemberships.Count(membership => membership.UserId == user.Id)
        };

    private static PagedResult<PlatformUserItem> ToUserPage(PagedResult<UserRow> page) => new(
        page.Items.Select(row => new PlatformUserItem(row.Id, row.DisplayName, row.Login, row.Email, row.Role, row.MembershipCount, row.IsManuallyDisabled || row.IsNoMembershipDisabled || row.DeletionRequestedAt != null, row.IsManuallyDisabled, row.IsNoMembershipDisabled, row.ManualDisableReason, row.DeletionRequestedAt)).ToList(),
        page.TotalCount, page.Page, page.PageSize);

    public async Task<PagedResult<PlatformUserItem>> ListUsersAsync(ListQuery query, UserRole? role, bool? disabled, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var page = await UsersQuery(context)
            .Where(row => role == null || row.Role == role)
            .Where(row => disabled == null || (row.IsManuallyDisabled || row.IsNoMembershipDisabled || row.DeletionRequestedAt != null) == disabled.Value)
            .ApplySearch(query, row => row.DisplayName, row => row.Login, row => row.Email)
            .ApplySort(UserSorts, query, "displayName", row => row.Id)
            .ToPagedResultAsync(query, cancellationToken);
        return ToUserPage(page);
    }

    public async Task<PagedResult<PlatformUserItem>> ListMembershipCandidatesAsync(ListQuery query, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var page = await UsersQuery(context)
            .Where(row => row.Role == UserRole.UserAdmin && row.MembershipCount == 0)
            .ApplySearch(query, row => row.DisplayName, row => row.Login, row => row.Email)
            .ApplySort(UserSorts, query, "displayName", row => row.Id)
            .ToPagedResultAsync(query, cancellationToken);
        return ToUserPage(page);
    }

    public async Task<PlatformChange<PlatformUserItem>> CreateUserAsync(
        UserId userId, string displayName, string username, string? email, string passwordHash, UserRole role, IReadOnlyList<TenantId> tenantIds, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        if (await context.Tenants.CountAsync(tenant => tenantIds.Contains(tenant.Id), cancellationToken) != tenantIds.Count)
            return new(PlatformChangeOutcome.TenantNotFound);
        var user = new User(userId, displayName, role);
        var credential = new PasswordCredential(userId, username, passwordHash, email, mustChangePassword: true);
        context.Users.Add(user);
        context.PasswordCredentials.Add(credential);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.UserCreated, null,
            "user", Id(userId), new Dictionary<string, object?> { ["displayName"] = displayName, ["username"] = username, ["email"] = email, ["role"] = role.ToString() }));
        foreach (var tenantId in tenantIds)
        {
            context.TenantMemberships.Add(new TenantMembership(tenantId, userId));
            context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.MembershipAdded, tenantId,
                "membership", Id(userId), new Dictionary<string, object?> { ["userId"] = Id(userId) }));
        }
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return new(PlatformChangeOutcome.LoginTaken); }
        return new(PlatformChangeOutcome.Changed, new PlatformUserItem(userId, displayName, username, email, role, tenantIds.Count, false, false, false, null));
    }

    public async Task<PlatformChange<PlatformUserItem>> UpdateUserAsync(
        UserId userId, string displayName, string username, string? email, UserRole role, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {userId.Value} FOR UPDATE", cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == userId, cancellationToken);
        if (user is null) return new(PlatformChangeOutcome.UserNotFound);
        var count = await context.TenantMemberships.CountAsync(row => row.UserId == userId, cancellationToken);
        if (role == UserRole.PlatformAdmin && count != 0) return new(PlatformChangeOutcome.PlatformAdminCannotBeMember);
        if (role == UserRole.UserAdmin && count == 0) return new(PlatformChangeOutcome.UserAdminMembershipRequired);
        var credential = await context.PasswordCredentials.SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken);
        if (credential is null) return new(PlatformChangeOutcome.UserNotFound);
        if (user.DisplayName == displayName && user.Role == role && credential.LoginIdentifier == username && credential.Email == email)
            return new(PlatformChangeOutcome.Unchanged, new PlatformUserItem(userId, displayName, username, email, role, count, user.IsDisabled, user.IsManuallyDisabled, user.IsNoMembershipDisabled, user.ManualDisableReason));
        var emailChanged = credential.NormalizedEmail != (email is null ? null : LoginIdentifierNormalizer.NormalizeEmail(email));
        user.Rename(displayName);
        user.ChangeRole(role);
        credential.UpdateIdentity(username, email);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.UserUpdated, null,
            "user", Id(userId), new Dictionary<string, object?> { ["displayName"] = displayName, ["username"] = username, ["email"] = email, ["role"] = role.ToString() }));
        if (emailChanged) await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityEmailChanged, now, cancellationToken);
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return new(PlatformChangeOutcome.LoginTaken); }
        await transaction.CommitAsync(cancellationToken);
        return new(PlatformChangeOutcome.Changed, new PlatformUserItem(userId, displayName, username, email, role, count, user.IsDisabled, user.IsManuallyDisabled, user.IsNoMembershipDisabled, user.ManualDisableReason));
    }

    public async Task<PlatformChange<PlatformUserItem>> DisableUserAsync(
        UserId userId, string? reason, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext('platform_admin_disable_guard'))", cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {userId.Value} FOR UPDATE", cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == userId, cancellationToken);
        if (user is null) return new(PlatformChangeOutcome.UserNotFound);
        var credential = await context.PasswordCredentials.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken);
        var count = await context.TenantMemberships.CountAsync(row => row.UserId == userId, cancellationToken);

        if (user.Role == UserRole.PlatformAdmin && !user.IsDisabled)
        {
            var activeAdmins = await context.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value" FROM users
                WHERE "Role" = {(int)UserRole.PlatformAdmin}
                  AND "IsManuallyDisabled" = false
                  AND "IsNoMembershipDisabled" = false
                FOR UPDATE
                """).ToListAsync(cancellationToken);
            if (activeAdmins.Count <= 1)
            {
                return new(PlatformChangeOutcome.LastPlatformAdmin);
            }
        }
        if (user.IsManuallyDisabled && user.ManualDisableReason == reason)
        {
            return new(PlatformChangeOutcome.Unchanged, new PlatformUserItem(userId, user.DisplayName, credential?.LoginIdentifier, credential?.Email, user.Role, count, user.IsDisabled, user.IsManuallyDisabled, user.IsNoMembershipDisabled, user.ManualDisableReason));
        }

        user.DisableManual(reason);
        await context.UserSessions.Where(s => s.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, "user.disabled", null,
            "user", Id(userId), new Dictionary<string, object?> { ["userId"] = Id(userId), ["reason"] = reason }));
        await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityAccountDisabled, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(PlatformChangeOutcome.Changed, new PlatformUserItem(userId, user.DisplayName, credential?.LoginIdentifier, credential?.Email, user.Role, count, user.IsDisabled, user.IsManuallyDisabled, user.IsNoMembershipDisabled, user.ManualDisableReason));
    }

    public async Task<PlatformChange<PlatformUserItem>> EnableUserAsync(
        UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM users WHERE \"Id\" = {userId.Value} FOR UPDATE", cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == userId, cancellationToken);
        if (user is null) return new(PlatformChangeOutcome.UserNotFound);
        var credential = await context.PasswordCredentials.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken);
        var count = await context.TenantMemberships.CountAsync(row => row.UserId == userId, cancellationToken);

        if (!user.IsManuallyDisabled)
        {
            return new(PlatformChangeOutcome.Unchanged, new PlatformUserItem(userId, user.DisplayName, credential?.LoginIdentifier, credential?.Email, user.Role, count, user.IsDisabled, user.IsManuallyDisabled, user.IsNoMembershipDisabled, user.ManualDisableReason));
        }

        user.EnableManual();
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, "user.enabled", null,
            "user", Id(userId), new Dictionary<string, object?> { ["userId"] = Id(userId) }));
        await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityAccountEnabled, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(PlatformChangeOutcome.Changed, new PlatformUserItem(userId, user.DisplayName, credential?.LoginIdentifier, credential?.Email, user.Role, count, user.IsDisabled, user.IsManuallyDisabled, user.IsNoMembershipDisabled, user.ManualDisableReason));
    }

    public async Task<PlatformChange<PlatformUserItem>> AssignTemporaryPasswordAsync(
        UserId targetUserId, string passwordHash, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {targetUserId.Value} FOR UPDATE", cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == targetUserId, cancellationToken);
        if (user is null) return new(PlatformChangeOutcome.UserNotFound);
        var credential = await context.PasswordCredentials.SingleOrDefaultAsync(row => row.UserId == targetUserId, cancellationToken);
        if (credential is null) return new(PlatformChangeOutcome.UserNotFound);
        credential.ReplacePasswordHash(passwordHash, mustChangePassword: true);
        await context.UserSessions.Where(row => row.UserId == targetUserId).ExecuteDeleteAsync(cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, "user.temporary_password_assigned", null,
            "user", Id(targetUserId), new Dictionary<string, object?> { ["targetUserId"] = Id(targetUserId) }));
        await SecurityNotifications.RecordAsync(context, targetUserId, NotificationEventTypes.SecurityTemporaryPassword, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var count = await context.TenantMemberships.CountAsync(row => row.UserId == targetUserId, cancellationToken);
        return new(PlatformChangeOutcome.Changed, new PlatformUserItem(targetUserId, user.DisplayName, credential.LoginIdentifier, credential.Email, user.Role, count, user.IsDisabled, user.IsManuallyDisabled, user.IsNoMembershipDisabled, user.ManualDisableReason));
    }

    private static readonly SortMap<MembershipRow> MembershipSorts = SortMap<MembershipRow>.Create()
        .Text("displayName", row => row.DisplayName)
        .Text("username", row => row.Login);

    public async Task<PagedResult<PlatformMembershipItem>?> ListMembershipsAsync(TenantId tenantId, ListQuery query, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        if (!await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken))
        {
            return null;
        }
        var page = await MembershipItems(context, tenantId)
            .ApplySearch(query, row => row.DisplayName, row => row.Login)
            .ApplySort(MembershipSorts, query, "displayName", row => row.UserId)
            .ToPagedResultAsync(query, cancellationToken);
        return new PagedResult<PlatformMembershipItem>(page.Items.Select(ToItem).ToList(), page.TotalCount, page.Page, page.PageSize);
    }

    public async Task<PlatformChange<PlatformMembershipItem>> AddMembershipAsync(
        TenantId tenantId, UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {userId.Value} FOR UPDATE", cancellationToken);
        if (!await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken))
        {
            return new(PlatformChangeOutcome.TenantNotFound);
        }
        var targetUser = await context.Users.SingleOrDefaultAsync(user => user.Id == userId, cancellationToken);
        if (targetUser is null)
        {
            return new(PlatformChangeOutcome.UserNotFound);
        }
        if (targetUser.Role == UserRole.PlatformAdmin)
        {
            return new(PlatformChangeOutcome.PlatformAdminCannotBeMember);
        }
        if (await context.TenantMemberships.AnyAsync(membership => membership.TenantId == tenantId && membership.UserId == userId, cancellationToken))
        {
            return new(PlatformChangeOutcome.AlreadyMember);
        }
        if (await context.TenantMemberships.AnyAsync(membership => membership.UserId == userId, cancellationToken))
        {
            return new(PlatformChangeOutcome.MemberOfAnotherTenant);
        }
        context.TenantMemberships.Add(new TenantMembership(tenantId, userId));
        if (targetUser.IsNoMembershipDisabled)
        {
            targetUser.SetNoMembershipDisabled(false);
            await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityAccountEnabled, now, cancellationToken);
        }
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.MembershipAdded, tenantId,
            "membership", Id(userId), new Dictionary<string, object?> { ["userId"] = Id(userId) }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return new(PlatformChangeOutcome.AlreadyMember);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(PlatformChangeOutcome.Changed, await ReadMembershipAsync(context, tenantId, userId, cancellationToken));
    }

    public async Task<PlatformChange<PlatformMembershipItem>> RemoveMembershipAsync(
        TenantId tenantId, UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {userId.Value} FOR UPDATE", cancellationToken);
        var membership = await context.TenantMemberships.SingleOrDefaultAsync(row => row.TenantId == tenantId && row.UserId == userId, cancellationToken);
        if (membership is null)
        {
            return new(PlatformChangeOutcome.MembershipNotFound);
        }
        var item = await ReadMembershipAsync(context, tenantId, userId, cancellationToken);
        context.TenantMemberships.Remove(membership);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.MembershipRemoved, tenantId,
            "membership", Id(userId), new Dictionary<string, object?> { ["userId"] = Id(userId) }));

        var targetUser = await context.Users.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (targetUser is { Role: UserRole.UserAdmin })
        {
            var remainingCount = await context.TenantMemberships.CountAsync(m => m.UserId == userId && m.TenantId != tenantId, cancellationToken);
            if (remainingCount == 0)
            {
                targetUser.SetNoMembershipDisabled(true);
                await SecurityNotifications.RecordAsync(context, userId, NotificationEventTypes.SecurityAccountDisabled, now, cancellationToken);
                await context.UserSessions.Where(s => s.UserId == userId).ExecuteDeleteAsync(cancellationToken);
                context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, "user.disabled", null,
                    "user", Id(userId), new Dictionary<string, object?> { ["userId"] = Id(userId), ["reason"] = "no_membership" }));
            }
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(PlatformChangeOutcome.Changed, item);
    }
    private sealed class AuditRow
    {
        public required AuditEvent Event { get; init; }
        public string? ActorName { get; init; }
        public string? TenantName { get; init; }
    }

    private static readonly SortMap<AuditRow> AuditSorts = SortMap<AuditRow>.Create()
        .Date("at", row => row.Event.At)
        .Text("action", row => row.Event.Action)
        .Text("actor", row => row.ActorName)
        .Text("tenant", row => row.TenantName);

    public async Task<PagedResult<PlatformAuditItem>> ListAuditAsync(TenantId? tenantId, ListQuery query, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var events = context.AuditEvents.AsNoTracking().AsQueryable();
        if (tenantId is not null)
        {
            events = events.Where(auditEvent => auditEvent.TenantId == tenantId);
        }
        var rows = from auditEvent in events
                   select new AuditRow
                   {
                       Event = auditEvent,
                       ActorName = auditEvent.ActorKind == AuditActorKind.System ? "System"
                           : auditEvent.ActorKind == AuditActorKind.Anonymous ? "Anonymous"
                           : context.Users.Where(user => user.Id == auditEvent.ActorUserId).Select(user => user.DisplayName).FirstOrDefault(),
                       TenantName = context.Tenants.Where(tenant => tenant.Id == auditEvent.TenantId).Select(tenant => tenant.Name).FirstOrDefault()
                   };
        var page = await rows
            .ApplySearch(query, row => row.Event.Action, row => row.ActorName, row => row.Event.TargetType, row => row.Event.TargetId, row => row.TenantName)
            .ApplySort(AuditSorts, query, "at", row => row.Event.Id)
            .ToPagedResultAsync(query, cancellationToken);
        return new PagedResult<PlatformAuditItem>(
            page.Items.Select(row => new PlatformAuditItem(
                row.Event.Id, row.Event.At, row.Event.ActorUserId, row.ActorName, row.Event.ActorKind, row.Event.Action,
                row.Event.TenantId, row.TenantName, row.Event.TargetType, row.Event.TargetId, RedactSelectedPaths(row.Event.DetailsJson))).ToList(),
            page.TotalCount, page.Page, page.PageSize);
    }

    private static string RedactSelectedPaths(string details)
    {
        if (!details.Contains("selectedPaths", StringComparison.Ordinal)) return details;
        using var document = System.Text.Json.JsonDocument.Parse(details);
        var root = document.RootElement.EnumerateObject()
            .Where(property => property.Name != "selectedPaths")
            .ToDictionary(property => property.Name, property => property.Value.Clone());
        return System.Text.Json.JsonSerializer.Serialize(root);
    }

    private static string Id(TenantId id) => id.Value.ToString("D");

    private static string Id(UserId id) => id.Value.ToString("D");
    private static IQueryable<TenantSubscription> OpenSubscriptions(PlatformDbContext context) =>
        context.TenantSubscriptions.Where(subscription => subscription.Status == SubscriptionStatus.Active || subscription.Status == SubscriptionStatus.Suspended);

    private static IQueryable<TenantRow> TenantRows(PlatformDbContext context, IQueryable<Tenant> tenants) =>
        tenants.Select(tenant => new TenantRow
        {
            Id = tenant.Id, Name = tenant.Name,
            MemberCount = context.TenantMemberships.Count(membership => membership.TenantId == tenant.Id),
            AgentCount = context.Agents.Count(agent => agent.TenantId == tenant.Id),
            EnrollmentEnabled = !context.TenantAgentEnrollmentPolicies.Any(policy => policy.TenantId == tenant.Id && !policy.IsEnabled),
            PlanId = OpenSubscriptions(context)
                .Where(subscription => subscription.TenantId == tenant.Id)
                .Select(subscription => (Guid?)subscription.PlanId.Value)
                .FirstOrDefault(),
            PlanName = OpenSubscriptions(context)
                .Where(subscription => subscription.TenantId == tenant.Id)
                .Join(context.Plans, subscription => subscription.PlanId, plan => plan.Id, (_, plan) => plan.Name)
                .FirstOrDefault()
        });

    private static PlatformTenantItem ToItem(TenantRow row) => new(row.Id, row.Name, row.MemberCount, row.AgentCount, row.EnrollmentEnabled, row.PlanId, row.PlanName);

    private sealed class MembershipRow
    {
        public required UserId UserId { get; init; }
        public required string DisplayName { get; init; }
        public string? Login { get; init; }
    }

    private static IQueryable<MembershipRow> MembershipItems(PlatformDbContext context, TenantId tenantId, UserId? userId = null) =>
        from membership in context.TenantMemberships.AsNoTracking()
        where membership.TenantId == tenantId && (userId == null || membership.UserId == userId)
        join user in context.Users.AsNoTracking() on membership.UserId equals user.Id
        join credential in context.PasswordCredentials.AsNoTracking() on user.Id equals credential.UserId into joined
        from credential in joined.DefaultIfEmpty()
        select new MembershipRow { UserId = user.Id, DisplayName = user.DisplayName, Login = credential == null ? null : credential.LoginIdentifier };

    private static PlatformMembershipItem ToItem(MembershipRow row) => new(row.UserId, row.DisplayName, row.Login);
    private static async Task<PlatformMembershipItem> ReadMembershipAsync(
        PlatformDbContext context, TenantId tenantId, UserId userId, CancellationToken cancellationToken) =>
        ToItem(await MembershipItems(context, tenantId, userId).SingleAsync(cancellationToken));
}

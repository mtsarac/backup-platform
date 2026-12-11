using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Storage;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.ManagedService.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.ManagedService;

internal sealed record UsageRow(
    long UsedBytes, long ReservedBytes, QuotaPolicyId PolicyId, int PolicyVersion, QuotaAccountingMode AccountingMode, DateTimeOffset CalculatedAt, long Revision, bool PackageEnforced)
{
    public bool IsComputedUnder(QuotaPolicy policy) =>
        PolicyId == policy.Id && PolicyVersion == policy.Version && AccountingMode == policy.AccountingMode && PackageEnforced == policy.PackageEnforced;
}

internal static class TenantUsageEngine
{
    public static readonly TimeSpan OrphanGrace = TimeSpan.FromMinutes(10);

    public static async Task<bool> LockTenantAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken)
    {
        var locked = await context.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM tenants WHERE \"Id\" = {tenantId.Value} FOR NO KEY UPDATE").ToListAsync(cancellationToken);
        return locked.Count == 1;
    }

    public static async Task<QuotaPolicy> ResolvePolicyAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken)
    {
        var reference = await (from subscription in context.TenantSubscriptions.AsNoTracking()
                               where subscription.TenantId == tenantId
                               join plan in context.Plans.AsNoTracking() on subscription.PlanId equals plan.Id
                               orderby subscription.Status == SubscriptionStatus.Active || subscription.Status == SubscriptionStatus.Suspended ? 0 : 1,
                                   subscription.CreatedAt descending, subscription.Id descending
                               select plan.QuotaPolicyReference).FirstOrDefaultAsync(cancellationToken);
        var candidates = await context.QuotaPolicies.AsNoTracking()
            .Where(policy => policy.Enabled && (policy.IsDefault || (reference != null && policy.Key == reference)))
            .ToListAsync(cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, tenantId, DateTimeOffset.UtcNow, cancellationToken);
        return ChoosePolicy(candidates, reference).ForPackage(entitlement.StorageLimit is { IsUnlimited: false });
    }

    public static QuotaPolicy ChoosePolicy(IReadOnlyCollection<QuotaPolicy> enabledPolicies, string? reference) =>
        enabledPolicies.FirstOrDefault(policy => reference is not null && policy.Key == reference)
            ?? enabledPolicies.SingleOrDefault(policy => policy.IsDefault)
            ?? throw new InvalidOperationException("The default quota policy is missing.");

    public static async Task<UsageRow?> ReadAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken)
    {
        var usage = await context.TenantStorageUsages.AsNoTracking().SingleOrDefaultAsync(row => row.TenantId == tenantId, cancellationToken);
        return usage is null
            ? null
            : new UsageRow(usage.UsedBytes, usage.ReservedBytes, usage.PolicyId, usage.PolicyVersion, usage.AccountingMode, usage.CalculatedAt, usage.Revision, usage.PackageEnforced);
    }

    public static async Task<long> ComputeUsedAsync(PlatformDbContext context, TenantId tenantId, QuotaPolicy policy, CancellationToken cancellationToken, Guid? runId = null, Guid? excludeAttemptId = null)
    {
        var accumulator = QuotaAccounting.NewAccumulator(policy);
        var occupying = BackupReplicaStorage.OccupyingStatuses.ToArray();
        var rows = from replica in context.BackupReplicas.AsNoTracking()
                   where replica.TenantId == tenantId && occupying.Contains(replica.Status)
                   join artifact in context.BackupArtifacts.AsNoTracking() on new { replica.ArtifactId, replica.TenantId } equals new { ArtifactId = artifact.Id, artifact.TenantId }
                   where runId == null || context.BackupRunAttempts.Any(attempt => attempt.TenantId == tenantId && attempt.Id == artifact.AttemptId && attempt.RunId == runId)
                   where excludeAttemptId == null || artifact.AttemptId != excludeAttemptId
                   join connection in context.StorageConnections.AsNoTracking() on new { replica.StorageConnectionId, replica.TenantId } equals new { StorageConnectionId = connection.Id, connection.TenantId }
                   select new
                   {
                       replica.ArtifactId, ArtifactSize = artifact.SizeBytes, ReplicaSize = replica.SizeBytes, replica.Status, replica.VerificationState,
                       connection.ProviderType, connection.Ownership, connection.QuotaScope, ConnectionId = connection.Id
                   };
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            accumulator.Add(new ReplicaFact(row.ArtifactId, row.ArtifactSize, row.ReplicaSize, new ReplicaStorageFacts(row.ProviderType, row.Ownership, row.QuotaScope, row.ConnectionId), row.Status, row.VerificationState == "Verified"));
        }
        return accumulator.TotalBytes;
    }

    public static async Task<long> ComputeReservedAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken, Guid? excludeRunId = null)
    {
        var policy = await ResolvePolicyAsync(context, tenantId, cancellationToken);
        var reservations = await context.QuotaReservations.AsNoTracking().Where(row => row.TenantId == tenantId && row.ReleasedAt == null && row.RunId != excludeRunId && !EF.Property<bool>(row, "TrackingOnly"))
            .Select(row => new { row.RunId, row.Bytes }).ToListAsync(cancellationToken);
        var total = 0L;
        foreach (var reservation in reservations)
        {
            var consumed = await ComputeUsedAsync(context, tenantId, policy, cancellationToken, reservation.RunId);
            var remaining = Math.Max(0, reservation.Bytes - consumed);
            total = total > long.MaxValue - remaining ? long.MaxValue : total + remaining;
        }
        var repairs = await context.ReplicaRepairOperations.AsNoTracking()
            .Where(row => row.TenantId == tenantId && row.ReservedQuotaBytes > 0
                && (row.Status == ReplicaRepairStatus.Pending || row.Status == ReplicaRepairStatus.InProgress))
            .Select(row => row.ReservedQuotaBytes).ToListAsync(cancellationToken);
        foreach (var held in repairs)
        {
            total = total > long.MaxValue - held ? long.MaxValue : total + held;
        }
        return total;
    }

    public static Task WriteAsync(
        PlatformDbContext context, TenantId tenantId, QuotaPolicy policy, long usedBytes, long reservedBytes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var accounting = (int)policy.AccountingMode;
        var policyId = policy.Id.Value;
        var calculatedAt = now.ToUniversalTime();
        return context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenant_storage_usage ("TenantId", "UsedBytes", "ReservedBytes", "CalculatedAt", "AccountingMode", "PolicyId", "PolicyVersion", "Revision", "PackageEnforced")
            VALUES ({tenantId.Value}, {usedBytes}, {reservedBytes}, {calculatedAt}, {accounting}, {policyId}, {policy.Version}, 0, {policy.PackageEnforced})
            ON CONFLICT ("TenantId") DO UPDATE SET
                "UsedBytes" = EXCLUDED."UsedBytes", "ReservedBytes" = EXCLUDED."ReservedBytes", "CalculatedAt" = EXCLUDED."CalculatedAt",
                "AccountingMode" = EXCLUDED."AccountingMode", "PolicyId" = EXCLUDED."PolicyId", "PolicyVersion" = EXCLUDED."PolicyVersion",
                "PackageEnforced" = EXCLUDED."PackageEnforced", "Revision" = tenant_storage_usage."Revision" + 1
            """, cancellationToken);
    }

    public static Task TouchAsync(PlatformDbContext context, TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var calculatedAt = now.ToUniversalTime();
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE tenant_storage_usage SET \"CalculatedAt\" = {calculatedAt} WHERE \"TenantId\" = {tenantId.Value}", cancellationToken);
    }

    public static async Task<(UsageRow Row, bool Recomputed)> EnsureCurrentAsync(
        PlatformDbContext context, TenantId tenantId, QuotaPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await ReadAsync(context, tenantId, cancellationToken);
        if (row is not null && row.IsComputedUnder(policy))
        {
            return (row, false);
        }
        var used = await ComputeUsedAsync(context, tenantId, policy, cancellationToken);
        var reserved = await ComputeReservedAsync(context, tenantId, cancellationToken);
        await WriteAsync(context, tenantId, policy, used, reserved, now, cancellationToken);
        return ((await ReadAsync(context, tenantId, cancellationToken))!, true);
    }

    public static Task AdjustUsedAsync(PlatformDbContext context, TenantId tenantId, long delta, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE tenant_storage_usage
            SET "UsedBytes" = GREATEST(0, LEAST("UsedBytes"::numeric + {delta}::numeric, 9223372036854775807))::bigint, "Revision" = "Revision" + 1
            WHERE "TenantId" = {tenantId.Value}
            """, cancellationToken);

    public static async Task RefreshReservedAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken)
    {
        var reserved = await ComputeReservedAsync(context, tenantId, cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE tenant_storage_usage SET "ReservedBytes" = {reserved}, "Revision" = "Revision" + 1
            WHERE "TenantId" = {tenantId.Value}
            """, cancellationToken);
    }

    public static Task<int> InsertReservationAsync(
        PlatformDbContext context, TenantId tenantId, Guid runId, long bytes, DateTimeOffset now, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        var createdAt = now.ToUniversalTime();
        var expiresAt = createdAt + timeToLive;
        return context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO quota_reservations ("RunId", "TenantId", "Bytes", "CreatedAt", "ExpiresAt")
            VALUES ({runId}, {tenantId.Value}, {bytes}, {createdAt}, {expiresAt})
            ON CONFLICT ("RunId") DO NOTHING
            """, cancellationToken);
    }

    public static Task<int> ReleaseReservationAsync(
        PlatformDbContext context, TenantId tenantId, Guid runId, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var releasedAt = now.ToUniversalTime();
        return context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE quota_reservations q SET "ReleasedAt" = {releasedAt}, "ReleaseReason" = {reason}
            WHERE q."RunId" = {runId} AND q."TenantId" = {tenantId.Value} AND q."ReleasedAt" IS NULL
              AND NOT EXISTS (SELECT 1 FROM central_upload_sessions s
                              WHERE s."ReservationId" = q."RunId" AND s."TenantId" = q."TenantId"
                                AND s."State" IN ('Open', 'Publishing'))
            """, cancellationToken);
    }

    public static async Task<int> ReleaseStaleReservationsAsync(PlatformDbContext context, TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var at = now.ToUniversalTime();
        var orphanedBefore = at - OrphanGrace;
        var released = await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE quota_reservations q SET "ReleasedAt" = {at}, "ReleaseReason" = 'expired'
            WHERE q."TenantId" = {tenantId.Value} AND q."ReleasedAt" IS NULL AND q."ExpiresAt" <= {at}
              AND NOT EXISTS (SELECT 1 FROM central_upload_sessions s
                              WHERE s."ReservationId" = q."RunId" AND s."TenantId" = q."TenantId"
                                AND s."State" IN ('Open', 'Publishing'))
              AND NOT EXISTS (SELECT 1 FROM backup_runs r
                              WHERE r."Id" = q."RunId" AND r."TenantId" = q."TenantId" AND r."Status" NOT IN (4, 5, 6, 7))
            """, cancellationToken);
        released += await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE quota_reservations q SET "ReleasedAt" = {at}, "ReleaseReason" = 'run_finished'
            FROM backup_runs r
            WHERE q."TenantId" = {tenantId.Value} AND q."ReleasedAt" IS NULL AND r."Id" = q."RunId" AND r."TenantId" = q."TenantId" AND r."Status" IN (4, 5, 6, 7)
              AND NOT EXISTS (SELECT 1 FROM central_upload_sessions s
                              WHERE s."ReservationId" = q."RunId" AND s."TenantId" = q."TenantId"
                                AND s."State" IN ('Open', 'Publishing'))
            """, cancellationToken);
        released += await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE quota_reservations q SET "ReleasedAt" = {at}, "ReleaseReason" = 'orphaned'
            WHERE q."TenantId" = {tenantId.Value} AND q."ReleasedAt" IS NULL AND q."CreatedAt" <= {orphanedBefore}
              AND NOT EXISTS (SELECT 1 FROM central_upload_sessions s
                              WHERE s."ReservationId" = q."RunId" AND s."TenantId" = q."TenantId"
                                AND s."State" IN ('Open', 'Publishing'))
              AND NOT EXISTS (SELECT 1 FROM backup_runs r WHERE r."Id" = q."RunId" AND r."TenantId" = q."TenantId")
            """, cancellationToken);
        return released;
    }

    internal static async Task<int?> CountCopiesAsync(
        PlatformDbContext context, TenantId tenantId, BackupConfiguration configuration, QuotaPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var copies = 0;
        foreach (var destination in configuration.Destinations)
        {
            var connection = destination.StorageConnectionId is { } id
                ? await context.StorageConnections.AsNoTracking().SingleOrDefaultAsync(row => row.TenantId == tenantId && row.Id == id, cancellationToken)
                : await StorageConnectionProvisioner.ResolveDefaultAsync(context, tenantId, destination.StorageProvider, now, cancellationToken);
            if (connection is null) return null;
            if (!policy.IncludedStorageScopes.Matches(
                new ReplicaStorageFacts(connection.ProviderType, connection.Ownership, connection.QuotaScope, connection.Id))) continue;
            if (policy.AccountingMode == QuotaAccountingMode.LogicalArtifactBytes) copies = 1;
            else copies++;
        }
        return copies;
    }

    internal static async Task<long?> ReadRunMaxArtifactBytesAsync(
        PlatformDbContext context, BackupRun run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var policy = await ResolvePolicyAsync(context, run.TenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, run.TenantId, now, cancellationToken);
        if (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups || entitlement.StorageLimit is not { IsUnlimited: false }) return null;
        var copies = await CountCopiesAsync(context, run.TenantId, run.Configuration, policy, now, cancellationToken);
        if (copies == 0) return null;
        if (copies is null) return 0;
        var reserved = await context.QuotaReservations.AsNoTracking()
            .Where(row => row.TenantId == run.TenantId && row.RunId == run.Id && row.ReleasedAt == null)
            .Select(row => (long?)row.Bytes).SingleOrDefaultAsync(cancellationToken) ?? 0;
        var consumed = await ComputeUsedAsync(context, run.TenantId, policy, cancellationToken, run.Id, run.CurrentAttempt.Id);
        return Math.Max(0, reserved - consumed) / copies.Value;
    }

    internal static async Task<bool> IsSizeDecisionPendingAsync(
        PlatformDbContext context, BackupRun run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var policy = await ResolvePolicyAsync(context, run.TenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, run.TenantId, now, cancellationToken);
        if (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups || entitlement.StorageLimit is not { IsUnlimited: false }) return false;
        if (await CountCopiesAsync(context, run.TenantId, run.Configuration, policy, now, cancellationToken) is not > 0) return false;
        return !await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.TenantId == run.TenantId && row.RunId == run.Id, cancellationToken);
    }

    internal static Task<bool> SupportsQuotaBoundedUploadAsync(
        PlatformDbContext context, TenantId tenantId, AgentId agentId, CancellationToken cancellationToken,
        string capability = BackupPlatform.Contracts.Backups.BackupTaskProtocol.QuotaBoundedUploadCapability) =>
        context.AgentCapabilities.AsNoTracking().AnyAsync(record => record.TenantId == tenantId && record.AgentId == agentId
            && record.Identifier == capability
            && record.Support == BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, cancellationToken);

    public static async Task<Dictionary<Guid, ReplicaStorageFacts>> LoadConnectionFactsAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken) =>
        await context.StorageConnections.AsNoTracking().Where(connection => connection.TenantId == tenantId)
            .Select(connection => new { connection.Id, connection.ProviderType, connection.Ownership, connection.QuotaScope })
            .ToDictionaryAsync(connection => connection.Id, connection => new ReplicaStorageFacts(connection.ProviderType, connection.Ownership, connection.QuotaScope, connection.Id), cancellationToken);

    public static async Task<StoredArtifact?> ReadArtifactAsync(
        PlatformDbContext context, TenantId tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        var size = await context.BackupArtifacts.AsNoTracking().Where(artifact => artifact.TenantId == tenantId && artifact.Id == artifactId)
            .Select(artifact => (long?)artifact.SizeBytes).SingleOrDefaultAsync(cancellationToken);
        if (size is null)
        {
            return null;
        }
        var replicas = await context.BackupReplicas.AsNoTracking().Where(replica => replica.TenantId == tenantId && replica.ArtifactId == artifactId)
            .Select(replica => new StoredReplica(replica.Id, replica.SizeBytes, replica.StorageConnectionId, replica.Status, replica.VerificationState == "Verified"))
            .ToListAsync(cancellationToken);
        return new StoredArtifact(artifactId, size.Value, replicas, await LoadConnectionFactsAsync(context, tenantId, cancellationToken));
    }
}

internal sealed record StoredReplica(Guid Id, long SizeBytes, Guid StorageConnectionId, BackupReplicaStatus Status, bool Verified);

internal sealed record StoredArtifact(Guid ArtifactId, long ArtifactSize, List<StoredReplica> Replicas, IReadOnlyDictionary<Guid, ReplicaStorageFacts> ConnectionFacts)
{
    public ReplicaFact ToFact(StoredReplica replica) => new(
        ArtifactId, ArtifactSize, replica.SizeBytes,
        ConnectionFacts.TryGetValue(replica.StorageConnectionId, out var facts)
            ? facts
            : new ReplicaStorageFacts(string.Empty, StorageOwnership.TenantManaged, string.Empty, replica.StorageConnectionId),
        replica.Status, replica.Verified);
}

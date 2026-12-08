using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService.Entitlement;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.ManagedService.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Infrastructure.ManagedService;

/// <summary>
/// The admission gate for a NEW BackupRun: tenant standing (M1 entitlement) and quota, decided and reserved in one transaction under the
/// tenant lock, so two admissions for one tenant can never both read the same free capacity. Backup orchestration sees only
/// <see cref="IBackupAdmissionPolicy"/>; every plan, policy and usage detail stays here.
/// </summary>
/// <remarks>
/// The run and schedule stores call it inside their own (agent-locked) transaction, so the reservation and the run are created or discarded together;
/// <see cref="AdmitNewRunAsync"/> is the same decision in a transaction of its own.
/// </remarks>
public sealed class PostgreSqlBackupAdmissionPolicy(
    DbContextOptions<PlatformDbContext> options, QuotaOptions quota, ILogger<PostgreSqlBackupAdmissionPolicy> logger) : IBackupAdmissionPolicy, ITransactionBoundBackupAdmission
{
    public async Task<BackupAdmissionDecision> AdmitNewRunAsync(BackupAdmissionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var decision = await DecideAsync(context, request, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return decision;
    }

    /// <summary>The stores' path: the decision and its reservation join the transaction that creates the run.</summary>
    Task<BackupAdmissionDecision> ITransactionBoundBackupAdmission.AdmitAsync(PlatformDbContext context, BackupAdmissionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        return context.Database.CurrentTransaction is null
            ? throw new InvalidOperationException("Transaction-bound admission requires the caller's open transaction.")
            : DecideAsync(context, request, cancellationToken);
    }

    private async Task<BackupAdmissionDecision> DecideAsync(PlatformDbContext context, BackupAdmissionRequest request, CancellationToken cancellationToken)
    {
        if (!await TenantUsageEngine.LockTenantAsync(context, request.TenantId, cancellationToken))
        {
            return BackupAdmissionDecision.Denied(BackupAdmissionDenialCodes.SubscriptionRequired);
        }
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, request.TenantId, request.Now, cancellationToken);
        if (entitlement.DenialCode(EntitlementOperation.StartNewBackupRun) is { } subscriptionCode)
        {
            logger.LogInformation("Backup admission denied for tenant {TenantId}: {Code} ({Status}), trigger {Trigger}, run {RunId}.",
                request.TenantId, subscriptionCode, entitlement.Status, request.TriggerType, request.RunId);
            return BackupAdmissionDecision.Denied(subscriptionCode);
        }
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, request.TenantId, cancellationToken);
        if (policy.EnforcementMode == QuotaEnforcementMode.None || entitlement.StorageLimit is not { IsUnlimited: false })
        {
            return BackupAdmissionDecision.Admitted;
        }

        if (await TenantUsageEngine.ReleaseStaleReservationsAsync(context, request.TenantId, request.Now, cancellationToken) > 0)
        {
            // The projection may not exist yet; EnsureCurrent below computes the reserved figure from the (already corrected) reservations.
            await TenantUsageEngine.RefreshReservedAsync(context, request.TenantId, cancellationToken);
        }
        var (usage, _) = await TenantUsageEngine.EnsureCurrentAsync(context, request.TenantId, policy, request.Now, cancellationToken);
        if (await context.QuotaReservations.AsNoTracking().AnyAsync(reservation => reservation.TenantId == request.TenantId
            && reservation.RunId == request.RunId && reservation.ReleasedAt == null, cancellationToken))
        {
            return BackupAdmissionDecision.Admitted;
        }
        var standing = QuotaAdmissionDecision.Decide(entitlement, policy, usage.UsedBytes, usage.ReservedBytes, 0);
        if (!standing.Allowed) return BackupAdmissionDecision.Denied(standing.DenialCode!);
        var estimate = await EstimateAsync(context, request, policy, cancellationToken);
        if (estimate is null && policy.EnforcementMode == QuotaEnforcementMode.BlockNewBackups)
        {
            var configuration = request.Configuration ?? await context.BackupJobs.AsNoTracking()
                .Where(job => job.TenantId == request.TenantId && job.Id == request.JobId)
                .Select(job => job.Configuration).SingleAsync(cancellationToken);
            if (await TenantUsageEngine.CountCopiesAsync(context, request.TenantId, configuration, policy, request.Now, cancellationToken) is null)
                return BackupAdmissionDecision.Denied(BackupAdmissionDenialCodes.QuotaSizeUnknown);
            var agentId = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == request.TenantId && job.Id == request.JobId)
                .Select(job => job.AgentId).SingleAsync(cancellationToken);
            if (!await TenantUsageEngine.SupportsQuotaBoundedUploadAsync(context, request.TenantId, agentId, cancellationToken,
                BackupPlatform.Contracts.Backups.BackupTaskProtocol.QuotaDecisionCapability))
                return BackupAdmissionDecision.Denied(BackupAdmissionDenialCodes.QuotaBoundedUploadUnsupported);
            return BackupAdmissionDecision.Admitted;
        }
        var decision = QuotaAdmissionDecision.Decide(entitlement, policy, usage.UsedBytes, usage.ReservedBytes, estimate ?? 0);
        if (!decision.Allowed)
        {
            logger.LogWarning(
                "Backup admission denied for tenant {TenantId}: {Code}, state {State}, used {UsedBytes} + reserved {ReservedBytes} + estimated {EstimatedBytes} of limit {LimitBytes}, policy {PolicyKey} v{PolicyVersion}, trigger {Trigger}, run {RunId}.",
                request.TenantId, decision.DenialCode, decision.State, usage.UsedBytes, usage.ReservedBytes, estimate, entitlement.StorageLimit!.Value.Bytes,
                policy.Key, policy.Version, request.TriggerType, request.RunId);
            return BackupAdmissionDecision.Denied(decision.DenialCode!);
        }
        if (estimate is > 0 && policy.EnforcementMode == QuotaEnforcementMode.BlockNewBackups)
        {
            var agentId = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == request.TenantId && job.Id == request.JobId)
                .Select(job => job.AgentId).SingleAsync(cancellationToken);
            if (!await TenantUsageEngine.SupportsQuotaBoundedUploadAsync(context, request.TenantId, agentId, cancellationToken))
                return BackupAdmissionDecision.Denied(BackupAdmissionDenialCodes.QuotaBoundedUploadUnsupported);
        }
        if (estimate is > 0 && await TenantUsageEngine.InsertReservationAsync(context, request.TenantId, request.RunId, estimate.Value, request.Now, quota.ReservationTimeToLive, cancellationToken) > 0)
        {
            await TenantUsageEngine.RefreshReservedAsync(context, request.TenantId, cancellationToken);
            logger.LogInformation("Quota reservation created for tenant {TenantId}, run {RunId}: {ReservedBytes} bytes (state {State}).",
                request.TenantId, request.RunId, estimate, decision.State);
        }
        return BackupAdmissionDecision.Admitted;
    }

    /// <summary>
    /// Decides the additional counted bytes of a repair. Without <paramref name="reserveOn"/> it only reads (an early answer); with it, the caller
    /// holds the tenant lock in its transaction, and an allowed decision sets the hold on the operation so the check and the reservation are one
    /// step. The operation's own current hold is excluded, so a repair that is re-admitted never competes with itself.
    /// </summary>
    internal static async Task<BackupAdmissionDecision> AdmitReplicaRepairAsync(
        PlatformDbContext context,
        TenantId tenantId,
        BackupArtifact artifact,
        string storageProvider,
        Guid storageConnectionId,
        StorageConnection? connection,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        ReplicaRepairOperation? reserveOn = null)
    {
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, tenantId, now, cancellationToken);
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        long additionalBytes = 0;

        if (policy.EnforcementMode != QuotaEnforcementMode.None && entitlement.StorageLimit is { IsUnlimited: false })
        {
            var ownership = connection?.Ownership ?? StorageOwnership.PlatformManaged;
            var quotaScope = connection?.QuotaScope ?? StorageQuotaScopes.DefaultFor(ownership);
            var targetFacts = new ReplicaStorageFacts(storageProvider, ownership, quotaScope, storageConnectionId);

            if (policy.AccountingMode == QuotaAccountingMode.PhysicalReplicaBytes)
            {
                if (policy.IncludedStorageScopes.Matches(targetFacts))
                    additionalBytes = artifact.SizeBytes;
            }
            else if (policy.AccountingMode == QuotaAccountingMode.LogicalArtifactBytes)
            {
                var connectionFacts = await TenantUsageEngine.LoadConnectionFactsAsync(context, tenantId, cancellationToken);
                var hasReplicaInScope = artifact.Replicas.Any(r =>
                    r.Status != BackupReplicaStatus.Deleted &&
                    connectionFacts.TryGetValue(r.StorageConnectionId, out var facts) &&
                    policy.IncludedStorageScopes.Matches(facts));

                if (!hasReplicaInScope && policy.IncludedStorageScopes.Matches(targetFacts))
                    additionalBytes = artifact.SizeBytes;
            }

            if (additionalBytes > 0)
            {
                var (usage, _) = await TenantUsageEngine.EnsureCurrentAsync(context, tenantId, policy, now, cancellationToken);
                var ownHold = reserveOn is not null && context.Entry(reserveOn).State != EntityState.Detached ? reserveOn.ReservedQuotaBytes : 0;
                var decision = QuotaAdmissionDecision.Decide(entitlement, policy, usage.UsedBytes, Math.Max(0, usage.ReservedBytes - ownHold), additionalBytes);
                if (!decision.Allowed)
                    return BackupAdmissionDecision.Denied(decision.DenialCode!);
            }
        }

        reserveOn?.ReserveQuota(additionalBytes);
        return BackupAdmissionDecision.Admitted;
    }

    /// <summary>
    /// The first-backup decision on the measured artifact size, inside the caller's transaction (agent and tenant already locked). Reserves exactly
    /// the counted bytes or refuses; a reservation made by this decision is final and a repeated call with the same size is a no-op.
    /// </summary>
    internal static async Task<MeasuredOutcome> DecideMeasuredSizeAsync(
        PlatformDbContext context, TenantId tenantId, BackupRun run, long sizeBytes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, tenantId, now, cancellationToken);
        var copies = await TenantUsageEngine.CountCopiesAsync(context, tenantId, run.Configuration, policy, now, cancellationToken);
        if (copies is null || (copies > 0 && sizeBytes > long.MaxValue / copies.Value)) return MeasuredOutcome.Conflict;
        if (copies == 0) return MeasuredOutcome.Reserved;
        var bytes = sizeBytes * copies.Value;
        var existing = await context.QuotaReservations.AsNoTracking().SingleOrDefaultAsync(row =>
            row.TenantId == tenantId && row.RunId == run.Id && row.ReleasedAt == null, cancellationToken);
        if (existing is not null) return existing.Measured && existing.Bytes == bytes ? MeasuredOutcome.Reserved : MeasuredOutcome.Conflict;
        if (await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.RunId == run.Id, cancellationToken)) return MeasuredOutcome.Conflict;
        var (usage, _) = await TenantUsageEngine.EnsureCurrentAsync(context, tenantId, policy, now, cancellationToken);
        var decision = QuotaAdmissionDecision.Decide(entitlement, policy, usage.UsedBytes, usage.ReservedBytes, bytes);
        if (!decision.Allowed) return decision.DenialCode == QuotaAdmissionDecision.QuotaExceededCode ? MeasuredOutcome.Denied : MeasuredOutcome.Conflict;
        // A live run's reservation never expires by time, so the default lifetime only bounds an abandoned row
        if (await TenantUsageEngine.InsertReservationAsync(context, tenantId, run.Id, bytes, now, new QuotaOptions().ReservationTimeToLive, cancellationToken) != 1)
            return MeasuredOutcome.Conflict;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE quota_reservations SET "Measured" = TRUE
            WHERE "TenantId" = {tenantId.Value} AND "RunId" = {run.Id} AND "ReleasedAt" IS NULL
            """, cancellationToken);
        await TenantUsageEngine.RefreshReservedAsync(context, tenantId, cancellationToken);
        return MeasuredOutcome.Reserved;
    }

    /// <summary>
    /// Grows the run's hold to the staged artifact size inside the caller's transaction (tenant already locked). <c>Adjusted</c> is false when nothing
    /// needed changing (the answer is <c>Granted</c>); otherwise the hold fits the limit (<c>Granted</c>) or does not.
    /// </summary>
    internal static async Task<(bool Granted, bool Adjusted)> AdjustQuotaReservationAsync(
        PlatformDbContext context, TenantId tenantId, BackupRun run, Guid attemptId, long sizeBytes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, tenantId, now, cancellationToken);
        if (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups || entitlement.StorageLimit is not { IsUnlimited: false })
            return (true, false);
        var copies = await TenantUsageEngine.CountCopiesAsync(context, tenantId, run.Configuration, policy, now, cancellationToken);
        if (copies == 0) return (true, false);
        if (copies is null) return (false, false);
        var reservation = await context.QuotaReservations.AsNoTracking().SingleOrDefaultAsync(row =>
            row.TenantId == tenantId && row.RunId == run.Id && row.ReleasedAt == null, cancellationToken);
        if (reservation is null || sizeBytes > long.MaxValue / copies.Value) return (false, false);
        var prior = await TenantUsageEngine.ComputeUsedAsync(context, tenantId, policy, cancellationToken, run.Id, attemptId);
        var size = sizeBytes * copies.Value;
        if (prior > long.MaxValue - size) return (false, false);
        // Partial destination bytes may not yet be recorded, so a repeated adjustment must not release the existing hold.
        var desired = Math.Max(reservation.Bytes, prior + size);
        var consumed = await TenantUsageEngine.ComputeUsedAsync(context, tenantId, policy, cancellationToken, run.Id);
        var ownRemaining = Math.Max(0, reservation.Bytes - consumed);
        var desiredRemaining = Math.Max(0, desired - consumed);
        if (reservation.Measured && desired > reservation.Bytes) return (false, false);
        var (usage, _) = await TenantUsageEngine.EnsureCurrentAsync(context, tenantId, policy, now, cancellationToken);
        var otherReserved = usage.ReservedBytes == long.MaxValue
            ? await TenantUsageEngine.ComputeReservedAsync(context, tenantId, cancellationToken, run.Id)
            : Math.Max(0, usage.ReservedBytes - ownRemaining);
        var limit = entitlement.StorageLimit.Value.Bytes!.Value;
        if (usage.UsedBytes > limit || otherReserved > limit - usage.UsedBytes ||
            desiredRemaining > limit - usage.UsedBytes - otherReserved)
            return (false, false);
        if (reservation.Bytes != desired)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE quota_reservations SET "Bytes" = {desired}
                WHERE "TenantId" = {tenantId.Value} AND "RunId" = {run.Id} AND "ReleasedAt" IS NULL
                """, cancellationToken);
            await TenantUsageEngine.RefreshReservedAsync(context, tenantId, cancellationToken);
        }
        return (true, true);
    }

    internal static async Task<bool> FitsHardLimitAsync(PlatformDbContext context, TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, tenantId, now, cancellationToken);
        if (entitlement.StorageLimit is not { IsUnlimited: false, Bytes: { } limit }) return true;
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, tenantId, cancellationToken);
        if (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups) return true;
        var (usage, _) = await TenantUsageEngine.EnsureCurrentAsync(context, tenantId, policy, now, cancellationToken);
        return QuotaStateResolver.Committed(usage.UsedBytes, usage.ReservedBytes) <= limit;
    }

    public async Task ReleaseAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await TenantUsageEngine.LockTenantAsync(context, tenantId, cancellationToken))
        {
            return;
        }
        if (await TenantUsageEngine.ReleaseReservationAsync(context, tenantId, runId, QuotaReservation.ReasonNotCreated, DateTimeOffset.UtcNow, cancellationToken) > 0)
        {
            await TenantUsageEngine.RefreshReservedAsync(context, tenantId, cancellationToken);
            logger.LogInformation("Quota reservation released for tenant {TenantId}, run {RunId}: the run was not created.", tenantId, runId);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>History supplies only the artifact size; the current resolved destination snapshot supplies its counted copies.</summary>
    private static async Task<long?> EstimateAsync(PlatformDbContext context, BackupAdmissionRequest request, QuotaPolicy policy, CancellationToken cancellationToken)
    {
        var configuration = request.Configuration ?? await context.BackupJobs.AsNoTracking()
            .Where(job => job.TenantId == request.TenantId && job.Id == request.JobId)
            .Select(job => job.Configuration).SingleAsync(cancellationToken);
        var copies = await TenantUsageEngine.CountCopiesAsync(context, request.TenantId, configuration, policy, request.Now, cancellationToken);
        if (copies == 0) return 0;
        if (copies is null) return null;
        var size = await (from artifact in context.BackupArtifacts.AsNoTracking()
                          join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                          join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                          where run.TenantId == request.TenantId && run.JobId == request.JobId
                          orderby artifact.CreatedAt descending, artifact.Id descending
                          select (long?)artifact.SizeBytes).FirstOrDefaultAsync(cancellationToken);
        return size is not > 0 ? null : size > long.MaxValue / copies.Value ? long.MaxValue : size.Value * copies.Value;
    }
}

/// <summary>Result of the first-backup size decision.</summary>
internal enum MeasuredOutcome { Conflict, Reserved, Denied }

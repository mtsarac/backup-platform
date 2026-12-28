using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Backups;
using System.Linq.Expressions;
using System.Text.Json.Nodes;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Restores;

internal sealed class RestoreStoreCore(Func<TenantId?, PlatformDbContext> open, DbContextOptions<PlatformDbContext> options, IBackupStorageResolver? storage)
{
    private const int MaxScanBatch = 500;

    private const int SelectionRounds = 4;

    private const int CreateRounds = 3;

    internal async Task<RestoreCreateResult> CreateAsync(RestoreCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        for (var round = 0; round < CreateRounds; round++)
        {
            var result = await CreateOnceAsync(command, cancellationToken);
            if (result is not null) return result;
        }
        throw new InvalidOperationException("The restore could not be created because of repeated conflicting writes.");
    }

    internal async Task<RestoreChainCreateResult> CreateChainAsync(RestoreChainCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        for (var round = 0; round < CreateRounds; round++)
        {
            var result = await CreateChainOnceAsync(command, cancellationToken);
            if (result is not null) return result;
        }
        throw new InvalidOperationException("The chain restore could not be created because of repeated conflicting writes.");
    }

    private async Task<RestoreChainCreateResult?> CreateChainOnceAsync(RestoreChainCommand command, CancellationToken cancellationToken)
    {
        var (tenantId, jobId, agentId, now) = (command.TenantId, command.JobId, command.AgentId, command.Now);
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await context.BackupJobs.AnyAsync(job => job.TenantId == tenantId && job.Id == jobId, cancellationToken))
            return new RestoreChainCreateResult(RestoreChainCreateOutcome.JobNotFound);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, agentId, cancellationToken))
            return new RestoreChainCreateResult(RestoreChainCreateOutcome.AgentNotFound);
        var existing = await (from candidate in Operations(context).AsNoTracking()
                              join chain in context.BackupChains.AsNoTracking() on new { candidate.TenantId, ChainId = candidate.ChainId!.Value } equals new { chain.TenantId, ChainId = chain.Id }
                              where candidate.TenantId == tenantId && candidate.IdempotencyKey == command.IdempotencyKey &&
                                  candidate.Purpose == RestorePurpose.Execution && chain.JobId == jobId
                              select candidate).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
            return string.Equals(existing.RequestFingerprint, command.RequestFingerprint, StringComparison.Ordinal)
                ? new RestoreChainCreateResult(RestoreChainCreateOutcome.Replayed, existing)
                : new RestoreChainCreateResult(RestoreChainCreateOutcome.IdempotencyConflict);
        var status = await context.Agents.AsNoTracking().Where(agent => agent.TenantId == tenantId && agent.Id == agentId)
            .Select(agent => agent.Status).SingleAsync(cancellationToken);
        if (status != AgentStatus.Active) return new RestoreChainCreateResult(RestoreChainCreateOutcome.AgentNotActive);
        var precheck = await context.RestorePlanPrechecks.SingleOrDefaultAsync(record => record.TenantId == tenantId && record.Id == command.PrecheckId &&
            record.JobId == jobId, cancellationToken);
        if (precheck is null || precheck.IsSuperseded) return new RestoreChainCreateResult(RestoreChainCreateOutcome.PrecheckRejected);
        var members = await RestorePointMemberQuery.LoadAsync(context, tenantId, jobId, now, cancellationToken);
        var resolution = RestorePointResolver.Resolve(members, precheck.Plan.RequestedAt, now, latest: precheck.Plan.RequestedAt is null);
        var check = RestorePlanValidator.Revalidate(precheck.Plan, resolution, members);
        if (check.RequiresConfirmation)
        {
            var changed = await ChangedAsync(context, precheck, check, resolution, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return changed;
        }
        if (!check.IsValid) return new RestoreChainCreateResult(RestoreChainCreateOutcome.PrecheckRejected);
        var plan = check.Plan!;
        var anchor = await context.BackupArtifacts.AsNoTracking().Include(artifact => artifact.Replicas)
            .SingleAsync(artifact => artifact.TenantId == tenantId && artifact.Id == plan.AnchorArtifactId, cancellationToken);
        var engine = BackupArtifactEngine.Read(anchor.SourceMetadataJson);
        if (engine is null) return new RestoreChainCreateResult(RestoreChainCreateOutcome.SourceRejected, Rejection: RestoreSourceRejection.BackupTypeUnsupported);
        try { RestoreOperation.ValidateDatabaseName(command.DatabaseName, engine); }
        catch (ArgumentException) { throw new InvalidRestoreRequestException("databaseName"); }
        var capability = RestoreAgentCapability.ForPurpose(RestorePurpose.Execution, engine);
        var supported = await context.AgentCapabilities.AsNoTracking().AnyAsync(capabilityEntry => capabilityEntry.TenantId == tenantId &&
            capabilityEntry.AgentId == agentId && capabilityEntry.Identifier == capability && capabilityEntry.Support == CapabilitySupport.Supported, cancellationToken);
        if (!supported) return new RestoreChainCreateResult(RestoreChainCreateOutcome.AgentCannotRestore);
        var direct = await context.AgentCapabilities.AsNoTracking().AnyAsync(capabilityEntry => capabilityEntry.TenantId == tenantId &&
            capabilityEntry.AgentId == agentId && capabilityEntry.Identifier == TaskStorageProtocol.DirectCapability && capabilityEntry.Support == CapabilitySupport.Supported, cancellationToken);
        var parts = new List<(RestorePlanPart Plan, BackupReplica Replica, RestoreSourceAccess Access, string Format, string SourceChecksum)>();
        foreach (var planPart in plan.Parts.OrderBy(part => part.Ordinal))
        {
            var artifact = await context.BackupArtifacts.AsNoTracking().Include(entity => entity.Replicas)
                .SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.Id == planPart.ArtifactId, cancellationToken);
            if (artifact is null) return new RestoreChainCreateResult(RestoreChainCreateOutcome.SourceRejected, Rejection: RestoreSourceRejection.ReplicaNotFound);
            var replica = RestoreSourceEvaluator.SelectReplica(artifact, agentId, now, direct, allowChainTypes: true);
            if (replica is null) return new RestoreChainCreateResult(RestoreChainCreateOutcome.SourceRejected, Rejection: RestoreSourceEvaluator.Explain(artifact, agentId, now, direct, allowChainTypes: true));
            if (!await LockArtifactAsync(context, tenantId, artifact.Id, cancellationToken) || !await LockReplicaAsync(context, tenantId, artifact.Id, replica.Id, cancellationToken))
                return new RestoreChainCreateResult(RestoreChainCreateOutcome.SourceRejected, Rejection: RestoreSourceRejection.ReplicaNotFound);
            var locked = await context.BackupReplicas.AsNoTracking().SingleAsync(entity => entity.TenantId == tenantId && entity.ArtifactId == artifact.Id &&
                entity.Id == replica.Id, cancellationToken);
            var decision = RestoreSourceEvaluator.Evaluate(artifact, locked, agentId, now, direct, allowChainTypes: true);
            if (!decision.Eligible) return new RestoreChainCreateResult(RestoreChainCreateOutcome.SourceRejected, Rejection: decision.Rejection!.Value);
            parts.Add((planPart, locked, decision.Access!.Value, artifact.Format, artifact.SourceChecksum));
        }
        var needingOffset = plan.PartsNeedingSourceOffset();
        if (needingOffset.Count > 0 && await context.BackupArtifacts.AnyAsync(artifact => artifact.TenantId == tenantId &&
                needingOffset.Contains(artifact.Id) && artifact.SourceUtcOffsetMinutes == null, cancellationToken))
            return new RestoreChainCreateResult(RestoreChainCreateOutcome.SourceRejected, Rejection: RestoreSourceRejection.SourceTimeZoneUnknown);
        var first = parts[0];
        var operation = new RestoreOperation(Guid.NewGuid(), tenantId, first.Plan.ArtifactId, first.Replica.Id, first.Access, agentId, command.Target,
            command.DatabaseName, command.Mode, command.OverwriteConfirmed, command.Options, command.IdempotencyKey, command.RequestFingerprint,
            command.RequestedByUserId, now, RestorePurpose.Execution, precheck.Id, engine, plan.RequestedAt, plan.EffectiveAt, plan.ChainId);
        operation.QueueFirstAttempt(Guid.NewGuid(), now);
        foreach (var part in parts)
            operation.QueuePart(Guid.NewGuid(), part.Plan.BackupType, now, part.Plan.FirstLsn, part.Plan.LastLsn, part.Plan.ArtifactId, part.Replica.Id);
        foreach (var part in parts.Skip(1)) operation.PinReplica(part.Replica.Id, now);
        await using var login = await StoredLogins.TryHoldAsync(context, operation.Target.DatabaseCredentialReference, cancellationToken)
            ?? throw new InvalidRestoreRequestException("target.databaseCredentialReference", "login_expired");
        context.RestoreOperations.Add(operation);
        AddAudit(context, operation, now, command.RequestedByUserId, "restore.chain.requested");
        if (command.OverwriteConfirmed) AddAudit(context, operation, now, command.RequestedByUserId, "restore.overwrite_confirmed");
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (BackupRunQueries.IsUniqueViolation(exception)) { return null; }
        await transaction.CommitAsync(cancellationToken);
        return new RestoreChainCreateResult(RestoreChainCreateOutcome.Created, operation);
    }

    private static async Task<RestoreChainCreateResult> ChangedAsync(PlatformDbContext context, RestorePlanPrecheck precheck, RestorePlanCheck check,
        RestorePointResolution resolution, DateTimeOffset now, CancellationToken cancellationToken)
    {
        RestorePlanPrecheck? fresh = null;
        if (check.Plan is not null)
        {
            fresh = new RestorePlanPrecheck(Guid.NewGuid(), precheck.TenantId, precheck.JobId, check.Plan, now);
            context.RestorePlanPrechecks.Add(fresh);
            precheck.Supersede(fresh.Id);
        }
        await context.SaveChangesAsync(cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, "restore.chain_refused", precheck.TenantId, "backup_job", precheck.JobId.ToString("D"),
            new Dictionary<string, object?> { ["precheckId"] = precheck.Id, ["reason"] = check.Reason }));
        await context.SaveChangesAsync(cancellationToken);
        var plan = check.Plan;
        var view = new RestorePlanPrecheckView(fresh?.Id, RestorePlanCheckOutcome.Changed, check.Reason, plan?.ChainId, plan?.AnchorArtifactId, plan?.DatabaseName,
            plan?.RequestedAt ?? resolution.Target?.RequestedAt, plan?.EffectiveAt ?? resolution.Target?.EffectiveAt,
            plan is null ? [] : [.. plan.Parts.Select(part => new RestorePlanPartView(part.Ordinal, part.ArtifactId, part.BackupType, part.FirstLsn, part.LastLsn, part.At))],
            check.NearestBefore ?? resolution.Target?.NearestBefore, check.NearestAfter ?? resolution.Target?.NearestAfter, RequiresConfirmation: true);
        return new RestoreChainCreateResult(RestoreChainCreateOutcome.PlanChanged, FreshPrecheck: view);
    }

    private async Task<RestoreCreateResult?> CreateOnceAsync(RestoreCommand command, CancellationToken cancellationToken)
    {
        var (tenantId, artifactId, agentId) = (command.TenantId, command.ArtifactId, command.AgentId);
        await using var context = open(command.TenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await context.BackupArtifacts.AnyAsync(artifact => artifact.TenantId == tenantId && artifact.Id == artifactId, cancellationToken))
            return new RestoreCreateResult(RestoreCreateOutcome.ArtifactNotFound);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, agentId, cancellationToken))
            return new RestoreCreateResult(RestoreCreateOutcome.AgentNotFound);
        var existing = await Operations(context).AsNoTracking()
            .SingleOrDefaultAsync(operation => operation.TenantId == tenantId && operation.ArtifactId == artifactId && operation.Purpose == command.Purpose &&
                operation.IdempotencyKey == command.IdempotencyKey, cancellationToken);
        if (existing is not null)
        {
            return string.Equals(existing.RequestFingerprint, command.RequestFingerprint, StringComparison.Ordinal)
                ? new RestoreCreateResult(RestoreCreateOutcome.Replayed, existing)
                : new RestoreCreateResult(RestoreCreateOutcome.IdempotencyConflict);
        }
        var status = await context.Agents.AsNoTracking().Where(agent => agent.TenantId == tenantId && agent.Id == agentId)
            .Select(agent => agent.Status).SingleAsync(cancellationToken);
        if (status != AgentStatus.Active) return new RestoreCreateResult(RestoreCreateOutcome.AgentNotActive);
        var source = await context.BackupArtifacts.AsNoTracking().SingleAsync(artifact => artifact.TenantId == tenantId && artifact.Id == artifactId, cancellationToken);
        var engine = BackupArtifactEngine.Read(source.SourceMetadataJson);
        if (engine is null) return new RestoreCreateResult(RestoreCreateOutcome.SourceRejected, Rejection: RestoreSourceRejection.BackupTypeUnsupported);
        if (engine == "postgres" && command.Target.IntegratedSecurity) throw new InvalidRestoreRequestException("target.databaseCredentialReference");
        if (engine == DatabaseEngines.FileSystem
            && (command.Target.Host != "localhost" || command.Target.Port is not null || !command.Target.IntegratedSecurity || command.Target.DatabaseCredentialReference is not null))
            throw new InvalidRestoreRequestException("target");
        if (engine == DatabaseEngines.FileSystem && command.Options.TerminateActiveConnections) throw new InvalidRestoreRequestException("options.terminateActiveConnections");
        if (engine != DatabaseEngines.FileSystem && command.Options.Files is not null) throw new InvalidRestoreRequestException("options.files");
        if (command.Purpose != RestorePurpose.Discovery)
        {
            try { RestoreOperation.ValidateDatabaseName(command.DatabaseName, engine, verification: command.Purpose == RestorePurpose.Verification); }
            catch (ArgumentException) { throw new InvalidRestoreRequestException("databaseName"); }
        }
        var capabilityIdentifier = RestoreAgentCapability.ForPurpose(command.Purpose, engine);
        var capable = await context.AgentCapabilities.AsNoTracking().AnyAsync(capability => capability.TenantId == tenantId && capability.AgentId == agentId &&
            capability.Identifier == capabilityIdentifier && capability.Support == CapabilitySupport.Supported, cancellationToken);
        if (!capable) return new RestoreCreateResult(RestoreCreateOutcome.AgentCannotRestore);
        var direct = await context.AgentCapabilities.AsNoTracking().AnyAsync(capability => capability.TenantId == tenantId && capability.AgentId == agentId &&
            capability.Identifier == TaskStorageProtocol.DirectCapability && capability.Support == CapabilitySupport.Supported, cancellationToken);
        if (command.PrecheckId is { } precheckId)
        {
            var precheck = await context.RestoreOperations.AsNoTracking()
                .SingleOrDefaultAsync(operation => operation.TenantId == tenantId && operation.Id == precheckId, cancellationToken);
            if (!MatchesPrecheck(precheck, command, engine)) return new RestoreCreateResult(RestoreCreateOutcome.PrecheckRejected);
        }

        if (!await LockArtifactAsync(context, tenantId, artifactId, cancellationToken)) return new RestoreCreateResult(RestoreCreateOutcome.ArtifactNotFound);
        var selection = await SelectReplicaAsync(context, command, direct, cancellationToken);
        if (selection.Rejection is { } rejection) return new RestoreCreateResult(RestoreCreateOutcome.SourceRejected, Rejection: rejection);

        var effectiveTargetTime = await context.BackupRunAttempts.AsNoTracking()
            .Where(attempt => attempt.TenantId == tenantId && attempt.Id == source.AttemptId)
            .Select(attempt => attempt.CompletedAt).SingleOrDefaultAsync(cancellationToken);

        var operation = new RestoreOperation(Guid.NewGuid(), tenantId, artifactId, selection.Replica!.Id, selection.Access, agentId, command.Target, command.DatabaseName, command.Mode,
            command.OverwriteConfirmed, command.Options, command.IdempotencyKey, command.RequestFingerprint, command.RequestedByUserId, command.Now, command.Purpose, command.PrecheckId,
            engine, command.RequestedTargetTime, effectiveTargetTime);
        operation.QueueFirstAttempt(Guid.NewGuid(), command.Now);
        if (command.Purpose == RestorePurpose.Execution) operation.QueuePart(Guid.NewGuid(), source.BackupType, command.Now);
        foreach (var part in operation.Parts)
            if (operation.Pins.All(pin => pin.Ordinal != part.Ordinal)) operation.PinReplica(part.ReplicaId, command.Now);
        await using var login = await StoredLogins.TryHoldAsync(context, operation.Target.DatabaseCredentialReference, cancellationToken)
            ?? throw new InvalidRestoreRequestException("target.databaseCredentialReference", "login_expired");
        context.RestoreOperations.Add(operation);
        AddAudit(context, operation, command.Now, command.RequestedByUserId, command.Purpose switch
        {
            RestorePurpose.Precheck => "restore.precheck.requested",
            RestorePurpose.Discovery => "restore.discovery.requested",
            RestorePurpose.Verification => "restore.verification.requested",
            _ => "restore.requested"
        });
        if (command.OverwriteConfirmed) AddAudit(context, operation, command.Now, command.RequestedByUserId, "restore.overwrite_confirmed");
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (BackupRunQueries.IsUniqueViolation(exception)) { return null; }
        await transaction.CommitAsync(cancellationToken);
        return new RestoreCreateResult(RestoreCreateOutcome.Created, operation);
    }

    private sealed record Selection(BackupReplica? Replica, RestoreSourceAccess Access, RestoreSourceRejection? Rejection);

    private static async Task<Selection> SelectReplicaAsync(PlatformDbContext context, RestoreCommand command, bool direct, CancellationToken cancellationToken)
    {
        var artifact = await LoadArtifactAsync(context, command, cancellationToken);
        for (var round = 0; round < SelectionRounds; round++)
        {
            BackupReplica? candidate = null;
            if (command.ReplicaId is { } requested)
            {
                candidate = artifact.Replicas.SingleOrDefault(replica => replica.Id == requested);
                if (candidate is null) return Rejected(RestoreSourceRejection.ReplicaNotFound);
            }
            else
            {
                candidate = RestoreSourceEvaluator.SelectReplica(artifact, command.AgentId, command.Now, direct);
                if (candidate is null) return Rejected(RestoreSourceEvaluator.Explain(artifact, command.AgentId, command.Now, direct));
            }
            var early = RestoreSourceEvaluator.Evaluate(artifact, candidate, command.AgentId, command.Now, direct);
            if (!early.Eligible) return Rejected(early.Rejection!.Value);
            if (!await LockReplicaAsync(context, command.TenantId, command.ArtifactId, candidate.Id, cancellationToken)) return Rejected(RestoreSourceRejection.ReplicaNotFound);
            artifact = await LoadArtifactAsync(context, command, cancellationToken);
            var locked = artifact.Replicas.SingleOrDefault(replica => replica.Id == candidate.Id);
            var decision = locked is null ? RestoreSourceDecision.Reject(RestoreSourceRejection.ReplicaNotFound) : RestoreSourceEvaluator.Evaluate(artifact, locked, command.AgentId, command.Now, direct);
            if (decision.Eligible) return new Selection(locked, decision.Access!.Value, null);
            if (command.ReplicaId is not null) return Rejected(decision.Rejection!.Value);
        }
        return Rejected(RestoreSourceEvaluator.Explain(artifact, command.AgentId, command.Now, direct));
    }

    private static Selection Rejected(RestoreSourceRejection rejection) => new(null, default, rejection);

    private static Task<BackupArtifact> LoadArtifactAsync(PlatformDbContext context, RestoreCommand command, CancellationToken cancellationToken) =>
        context.BackupArtifacts.AsNoTracking().Include(artifact => artifact.Replicas).AsSplitQuery()
            .SingleAsync(artifact => artifact.TenantId == command.TenantId && artifact.Id == command.ArtifactId, cancellationToken);

    internal async Task<RestoreOperation?> GetAsync(TenantId tenantId, Guid restoreId, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        return await Operations(context).AsNoTracking().SingleOrDefaultAsync(operation => operation.TenantId == tenantId && operation.Id == restoreId, cancellationToken);
    }

    private sealed class RestoreRow
    {
        public required Guid Id { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
        public required RestoreStatus Status { get; init; }
        public required string DatabaseName { get; init; }
        public required RestorePurpose Purpose { get; init; }
        public string? Computer { get; init; }
        public string? SourceDatabase { get; init; }
        public string? SourceJob { get; init; }
    }

    private static readonly Expression<Func<RestoreRow, string?>> Target = row => row.Purpose == RestorePurpose.Verification ? row.SourceDatabase : row.DatabaseName;

    private static readonly Expression<Func<RestoreRow, string?>> Source = row => row.SourceDatabase != null && row.SourceDatabase != "" ? row.SourceDatabase : row.SourceJob;

    private static readonly SortMap<RestoreRow> RestoreSorts = SortMap<RestoreRow>.Create()
        .Date("createdAt", row => row.CreatedAt)
        .Ordinal("status", row => row.Status,
            RestoreStatus.AgentLost, RestoreStatus.Leased, RestoreStatus.Succeeded, RestoreStatus.Failed, RestoreStatus.Running, RestoreStatus.Cancelled, RestoreStatus.Pending)
        .Text("target", Target)
        .Text("source", Source)
        .Text("computer", row => row.Computer);

    private static readonly string[] VerificationWords = ["dogrulama", "deneme"];

    private static Expression<Func<RestoreRow, bool>>? VerificationWordsMatch(string? search) =>
        search is not null && VerificationWords.Any(word => word.Contains(TextFold.Fold(search), StringComparison.Ordinal))
            ? row => row.Purpose == RestorePurpose.Verification
            : null;

    internal async Task<RestorePage> ListAsync(TenantId tenantId, RestoreQuery query, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var operations = context.RestoreOperations.AsNoTracking().Where(operation => operation.TenantId == tenantId);
        operations = query.Purpose is { } purpose
            ? operations.Where(operation => operation.Purpose == purpose)
            : operations.Where(operation => operation.Purpose == RestorePurpose.Execution || operation.Purpose == RestorePurpose.Verification);
        if (query.Status is { } status) operations = operations.Where(operation => operation.Status == status);
        if (query.ArtifactId is { } artifactId) operations = operations.Where(operation => operation.ArtifactId == artifactId);
        if (query.AgentId is { } agentGuid)
        {
            var agentId = new AgentId(agentGuid);
            operations = operations.Where(operation => operation.AgentId == agentId);
        }
        var rows = operations.Select(operation => new RestoreRow
        {
            Id = operation.Id, CreatedAt = operation.CreatedAt, Status = operation.Status, DatabaseName = operation.DatabaseName, Purpose = operation.Purpose,
            Computer = context.Agents.Where(agent => agent.TenantId == tenantId && agent.Id == operation.AgentId).Select(agent => agent.HostName).FirstOrDefault(),
            SourceDatabase = (from artifact in context.BackupArtifacts
                              join attempt in context.BackupRunAttempts on artifact.AttemptId equals attempt.Id
                              join run in context.BackupRuns on attempt.RunId equals run.Id
                              where artifact.TenantId == tenantId && artifact.Id == operation.ArtifactId
                              select run.Configuration.Database).FirstOrDefault(),
            SourceJob = (from artifact in context.BackupArtifacts
                         join attempt in context.BackupRunAttempts on artifact.AttemptId equals attempt.Id
                         join run in context.BackupRuns on attempt.RunId equals run.Id
                         join job in context.BackupJobs on run.JobId equals job.Id
                         where artifact.TenantId == tenantId && artifact.Id == operation.ArtifactId
                         select job.Name).FirstOrDefault()
        });
        var page = await rows
            .ApplySearchOr(query.List, VerificationWordsMatch(query.List.Search), Target, row => row.Computer, row => row.SourceDatabase, row => row.SourceJob)
            .ApplySort(RestoreSorts, query.List, "createdAt", row => row.Id)
            .ToPagedResultAsync(query.List, cancellationToken);
        var ids = page.Items.Select(row => row.Id).ToArray();
        var loaded = (await Operations(context).AsNoTracking().Where(operation => ids.Contains(operation.Id)).ToListAsync(cancellationToken)).ToDictionary(operation => operation.Id);
        return new RestorePage([.. ids.Select(id => loaded[id])], page.TotalCount, page.Page, page.PageSize);
    }

    internal async Task<RestoreOperation?> RequestCancellationAsync(TenantId tenantId, Guid restoreId, DateTimeOffset now, CancellationToken cancellationToken, Guid? requestedByUserId = null)
    {
        await using var context = open(tenantId);
        var owner = await context.RestoreOperations.AsNoTracking().Where(operation => operation.TenantId == tenantId && operation.Id == restoreId)
            .Select(operation => operation.AgentId).SingleOrDefaultAsync(cancellationToken);
        if (owner is null) return null;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, owner, cancellationToken)) return null;
        var operation = await Operations(context).SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.Id == restoreId && entity.AgentId == owner, cancellationToken);
        if (operation is null) return null;
        var changed = !operation.IsTerminal && operation.CancellationRequestedAt is null;
        operation.RequestCancellation(now);
        if (changed) AddAudit(context, operation, now, requestedByUserId, "restore.cancel_requested");
        AddTerminalAudits(context);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return operation;
    }

    internal async Task<RestoreClaim?> ClaimNextAsync(TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, TimeSpan unclaimedExpiry, CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        var unreadableReplicas = new HashSet<Guid>();
        while (true)
        {
            var probeCandidate = await PrepareNextClaimAsync(tenantId, agentId, now, leaseDuration, unclaimedExpiry, unreadableReplicas, cancellationToken);
            if (probeCandidate.Outcome != ClaimPreparationOutcome.ProbeNeeded)
                return probeCandidate.Claim;

            if (!await CanReadAsync(probeCandidate.CandidateReplica!, cancellationToken))
            {
                unreadableReplicas.Add(probeCandidate.CandidateReplica!.Id);
                continue;
            }

            var finalized = await FinalizeClaimAsync(tenantId, agentId, probeCandidate.OperationId, probeCandidate.CandidateReplica!.Id,
                now, leaseDuration, cancellationToken);
            if (finalized.Outcome == ClaimFinalizeOutcome.Claimed)
                return finalized.Claim;
        }
    }

    private enum ClaimPreparationOutcome { Empty, Busy, Claimed, ProbeNeeded }

    private sealed record ClaimPreparationResult(ClaimPreparationOutcome Outcome, RestoreClaim? Claim = null, Guid OperationId = default, BackupReplica? CandidateReplica = null);

    private enum ClaimFinalizeOutcome { Claimed, Retry }

    private sealed record ClaimFinalizeResult(ClaimFinalizeOutcome Outcome, RestoreClaim? Claim = null);

    private async Task<ClaimPreparationResult> PrepareNextClaimAsync(
        TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, TimeSpan unclaimedExpiry,
        HashSet<Guid> unreadableReplicas, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, agentId, cancellationToken))
            return new(ClaimPreparationOutcome.Empty);
        if (!await context.Agents.AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Active, cancellationToken))
            return new(ClaimPreparationOutcome.Empty);

        var held = await Operations(context).Where(operation => operation.TenantId == tenantId && operation.AgentId == agentId &&
            (operation.Status == RestoreStatus.Leased || operation.Status == RestoreStatus.Running)).ToListAsync(cancellationToken);
        foreach (var operation in held) operation.Expire(now);
        var pending = await Operations(context).Where(operation => operation.TenantId == tenantId && operation.AgentId == agentId && operation.Status == RestoreStatus.Pending)
            .OrderBy(operation => operation.CreatedAt).ThenBy(operation => operation.Id).ToListAsync(cancellationToken);
        foreach (var operation in pending) operation.ExpireUnclaimed(now, unclaimedExpiry);
        AddTerminalAudits(context);
        await context.SaveChangesAsync(cancellationToken);

        var busy = held.Any(operation => !operation.IsTerminal) || await context.BackupRunAttempts.AsNoTracking().AnyAsync(attempt => attempt.TenantId == tenantId &&
            attempt.AgentId == agentId && (attempt.Status == BackupStatus.Leased || attempt.Status == BackupStatus.Running) && attempt.LeaseExpiresAt > now, cancellationToken);
        if (busy)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(ClaimPreparationOutcome.Busy);
        }

        var supported = await context.AgentCapabilities.AsNoTracking()
            .Where(capability => capability.TenantId == tenantId && capability.AgentId == agentId && capability.Support == CapabilitySupport.Supported)
            .Select(capability => capability.Identifier).ToListAsync(cancellationToken);
        var direct = supported.Contains(TaskStorageProtocol.DirectCapability, StringComparer.Ordinal);

        foreach (var next in pending.Where(operation => operation.Status == RestoreStatus.Pending))
        {
            if (!next.PinsAreActive || !await LockArtifactAsync(context, tenantId, next.ArtifactId, cancellationToken)) continue;

            var artifact = await context.BackupArtifacts.AsNoTracking().Include(entity => entity.Replicas)
                .SingleAsync(entity => entity.TenantId == tenantId && entity.Id == next.ArtifactId, cancellationToken);
            var engine = BackupArtifactEngine.Read(artifact.SourceMetadataJson);
            if (engine is null || !supported.Contains(RestoreAgentCapability.ForPurpose(next.Purpose, engine), StringComparer.Ordinal)) continue;
            var candidates = artifact.Replicas
                .Where(candidate => !unreadableReplicas.Contains(candidate.Id) &&
                    (candidate.Id == next.ReplicaId && candidate.Status is BackupReplicaStatus.Available or BackupReplicaStatus.DeletePending ||
                     RestoreSourceEvaluator.Evaluate(artifact, candidate, agentId, now, direct).Eligible))
                .OrderBy(candidate => candidate.Id == next.ReplicaId ? 0 : 1)
                .ThenBy(candidate => candidate.ExecutionLocation == BackupStorageExecutionLocation.Agent ? 0 : 1)
                .ThenBy(candidate => ReplicaRepairSourceEvaluator.GetProviderPriority(candidate.StorageProvider))
                .ThenByDescending(candidate => candidate.CreatedAt);

            BackupReplica? chosenCandidate = null;
            foreach (var candidate in candidates)
            {
                if (!await LockReplicaAsync(context, tenantId, next.ArtifactId, candidate.Id, cancellationToken)) continue;
                var locked = await context.BackupReplicas.AsNoTracking()
                    .SingleAsync(entity => entity.TenantId == tenantId && entity.ArtifactId == next.ArtifactId && entity.Id == candidate.Id, cancellationToken);
                var decision = RestoreSourceEvaluator.Evaluate(artifact, locked, agentId, now, direct);
                var alreadyPinned = locked.Id == next.ReplicaId &&
                    locked.Status is BackupReplicaStatus.Available or BackupReplicaStatus.DeletePending &&
                    locked.VerificationState == "Verified" && locked.VerifiedAt is not null;
                if (!alreadyPinned && !decision.Eligible) continue;

                chosenCandidate = locked;
                break;
            }

            if (chosenCandidate is not null)
            {
                var decision = chosenCandidate.Id == next.ReplicaId ? null : RestoreSourceEvaluator.Evaluate(artifact, chosenCandidate, agentId, now, direct);
                var access = decision?.Access ?? next.SourceAccess;
                if (chosenCandidate.ExecutionLocation == BackupStorageExecutionLocation.Agent || storage is null || access == RestoreSourceAccess.AgentDirect)
                {
                    var token = Guid.NewGuid();
                    if (chosenCandidate.Id != next.ReplicaId && next.SwitchReplica(chosenCandidate, decision!.Access!.Value))
                        AddAudit(context, next, now, null, "restore.replica_fallback");
                    var (partReplicas, unusable) = await ResolvePartReplicasAsync(context, next, agentId, now, direct, cancellationToken);
                    if (unusable is not null)
                    {
                        var partFailToken = Guid.NewGuid();
                        next.Claim(partFailToken, now, leaseDuration);
                        next.Complete(partFailToken, now, UnusablePart(next, unusable));
                        AddTerminalAudits(context);
                        await context.SaveChangesAsync(cancellationToken);
                        continue;
                    }
                    next.Claim(token, now, leaseDuration);
                    var claim = new RestoreClaim(next, next.CurrentAttempt, chosenCandidate, engine, artifact.Format, artifact.SourceChecksum, partReplicas,
                        await SourcePathsAsync(context, artifact.Id, next.TenantId, engine, cancellationToken));
                    AddTerminalAudits(context);
                    await context.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return new(ClaimPreparationOutcome.Claimed, claim);
                }

                await transaction.CommitAsync(cancellationToken);
                return new(ClaimPreparationOutcome.ProbeNeeded, OperationId: next.Id, CandidateReplica: chosenCandidate);
            }

            var failToken = Guid.NewGuid();
            next.Claim(failToken, now, leaseDuration);
            next.Complete(failToken, now, new RestoreCompletion(RestoreStatus.Failed, RestoreAgentFailureCodes.ReplicaUnavailable, RestoreTargetState.NotModified, null, TemporaryDatabaseRemoved: true));
            AddTerminalAudits(context);
            await context.SaveChangesAsync(cancellationToken);
            continue;
        }

        await transaction.CommitAsync(cancellationToken);
        return new(ClaimPreparationOutcome.Empty);
    }

    private async Task<ClaimFinalizeResult> FinalizeClaimAsync(
        TenantId tenantId, AgentId agentId, Guid operationId, Guid candidateReplicaId,
        DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, agentId, cancellationToken))
            return new(ClaimFinalizeOutcome.Retry);
        if (!await context.Agents.AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Active, cancellationToken))
            return new(ClaimFinalizeOutcome.Retry);

        var held = await Operations(context).Where(operation => operation.TenantId == tenantId && operation.AgentId == agentId &&
            (operation.Status == RestoreStatus.Leased || operation.Status == RestoreStatus.Running)).ToListAsync(cancellationToken);
        foreach (var operation in held) operation.Expire(now);
        var busy = held.Any(operation => !operation.IsTerminal) || await context.BackupRunAttempts.AsNoTracking().AnyAsync(attempt => attempt.TenantId == tenantId &&
            attempt.AgentId == agentId && (attempt.Status == BackupStatus.Leased || attempt.Status == BackupStatus.Running) && attempt.LeaseExpiresAt > now, cancellationToken);
        if (busy)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(ClaimFinalizeOutcome.Retry);
        }

        var op = await Operations(context).SingleOrDefaultAsync(o => o.TenantId == tenantId && o.Id == operationId && o.AgentId == agentId, cancellationToken);
        if (op is null || op.Status != RestoreStatus.Pending || !op.PinsAreActive || op.CancellationRequestedAt is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(ClaimFinalizeOutcome.Retry);
        }

        var supported = await context.AgentCapabilities.AsNoTracking()
            .Where(capability => capability.TenantId == tenantId && capability.AgentId == agentId && capability.Support == CapabilitySupport.Supported)
            .Select(capability => capability.Identifier).ToListAsync(cancellationToken);
        var direct = supported.Contains(TaskStorageProtocol.DirectCapability, StringComparer.Ordinal);

        if (!await LockArtifactAsync(context, tenantId, op.ArtifactId, cancellationToken) ||
            !await LockReplicaAsync(context, tenantId, op.ArtifactId, candidateReplicaId, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return new(ClaimFinalizeOutcome.Retry);
        }

        var artifact = await context.BackupArtifacts.AsNoTracking().Include(entity => entity.Replicas)
            .SingleAsync(entity => entity.TenantId == tenantId && entity.Id == op.ArtifactId, cancellationToken);
        var engine = BackupArtifactEngine.Read(artifact.SourceMetadataJson);
        if (engine is null || !supported.Contains(RestoreAgentCapability.ForPurpose(op.Purpose, engine), StringComparer.Ordinal))
        {
            await transaction.CommitAsync(cancellationToken);
            return new(ClaimFinalizeOutcome.Retry);
        }
        var lockedReplica = await context.BackupReplicas.AsNoTracking()
            .SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.ArtifactId == op.ArtifactId && entity.Id == candidateReplicaId, cancellationToken);
        if (lockedReplica is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(ClaimFinalizeOutcome.Retry);
        }

        var decision = RestoreSourceEvaluator.Evaluate(artifact, lockedReplica, agentId, now, direct);
        var alreadyPinned = lockedReplica.Id == op.ReplicaId &&
            lockedReplica.Status is BackupReplicaStatus.Available or BackupReplicaStatus.DeletePending &&
            lockedReplica.VerificationState == "Verified" && lockedReplica.VerifiedAt is not null;
        if (!alreadyPinned && !decision.Eligible)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(ClaimFinalizeOutcome.Retry);
        }

        if (!alreadyPinned)
        {
            if (!op.SwitchReplica(lockedReplica, decision.Access!.Value))
            {
                await transaction.CommitAsync(cancellationToken);
                return new(ClaimFinalizeOutcome.Retry);
            }
            AddAudit(context, op, now, null, "restore.replica_fallback");
        }

        var token = Guid.NewGuid();
        op.Claim(token, now, leaseDuration);
        var (partReplicas, unusable) = await ResolvePartReplicasAsync(context, op, agentId, now, direct, cancellationToken);
        if (op.PinsAreActive && lockedReplica.Status is BackupReplicaStatus.Available or BackupReplicaStatus.DeletePending && unusable is null)
        {
            var claim = new RestoreClaim(op, op.CurrentAttempt, lockedReplica, engine, artifact.Format, artifact.SourceChecksum, partReplicas,
                await SourcePathsAsync(context, artifact.Id, op.TenantId, engine, cancellationToken));
            AddTerminalAudits(context);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(ClaimFinalizeOutcome.Claimed, claim);
        }

        op.Complete(token, now, unusable is null
            ? new RestoreCompletion(RestoreStatus.Failed, RestoreAgentFailureCodes.ReplicaUnavailable, RestoreTargetState.NotModified, null, TemporaryDatabaseRemoved: true)
            : UnusablePart(op, unusable));
        AddTerminalAudits(context);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(ClaimFinalizeOutcome.Retry);
    }

    private async Task<bool> CanReadAsync(BackupReplica replica, CancellationToken cancellationToken)
    {
        if (replica.ExecutionLocation == BackupStorageExecutionLocation.Agent || storage is null) return true;
        try
        {
            var provider = storage.Resolve(replica.TenantId, replica.StorageProvider, replica.StorageTarget);
            if (provider is null) return replica.StorageProvider == StorageProviderTypes.Central;
            if (!provider.Capabilities.Supports(StorageCapabilityIds.Read)) return false;
            await using var source = await provider.OpenReadAsync(new StorageObjectKey(replica.Key), cancellationToken);
            return source.CanRead;
        }
        catch (StorageException exception) when (exception.Kind == StorageFailureKind.NotFound)
        {
            await new PostgreSqlReplicaMissingReporter(options).ReportMissingAsync(replica.TenantId, replica.Id, CancellationToken.None);
            return false;
        }
        catch (Exception exception) when (exception is StorageException or IOException or UnauthorizedAccessException) { return false; }
    }

    internal async Task<RestoreLeaseOutcome> StartAsync(RestoreLeaseCommand command, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        DateTimeOffset? expiresAt = null;
        var cancellation = false;
        var result = await MutateAttemptAsync(command, operation =>
        {
            operation.Start(command.LeaseToken, command.Now, command.SoftwareVersion!, command.ProtocolVersion!, command.Platform!);
            operation.Renew(command.LeaseToken, command.Now, leaseDuration);
            expiresAt = operation.CurrentAttempt.LeaseExpiresAt;
            cancellation = operation.CancellationRequestedAt.HasValue;
        }, cancellationToken);
        return result == BackupMutationResult.Accepted ? new RestoreLeaseOutcome(result, expiresAt, cancellation) : new RestoreLeaseOutcome(result);
    }

    internal async Task<RestoreLeaseOutcome> RenewLeaseAsync(RestoreLeaseCommand command, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        DateTimeOffset? expiresAt = null;
        var cancellation = false;
        var result = await MutateAttemptAsync(command, operation =>
        {
            operation.Renew(command.LeaseToken, command.Now, leaseDuration);
            expiresAt = operation.CurrentAttempt.LeaseExpiresAt;
            cancellation = operation.CancellationRequestedAt.HasValue;
        }, cancellationToken);
        return result == BackupMutationResult.Accepted ? new RestoreLeaseOutcome(result, expiresAt, cancellation) : new RestoreLeaseOutcome(result);
    }

    internal Task<BackupMutationResult> ReportProgressAsync(RestoreLeaseCommand command, RestoreProgress progress, CancellationToken cancellationToken) =>
        MutateAttemptAsync(command, operation => operation.Progress(command.LeaseToken, command.Now, progress.Stage, progress.Percent), cancellationToken);

    internal async Task<BackupMutationResult> CompleteAsync(RestoreLeaseCommand command, RestoreCompletion completion, CancellationToken cancellationToken)
    {
        string? engine = DatabaseEngines.MsSql;
        if (completion.Status == RestoreStatus.Succeeded && completion.TargetState == RestoreTargetState.NotModified)
        {
            await using var context = open(command.TenantId);
            var metadata = await (from operation in context.RestoreOperations.AsNoTracking()
                                  join artifact in context.BackupArtifacts on new { operation.TenantId, Id = operation.ArtifactId } equals new { artifact.TenantId, artifact.Id }
                                  where operation.TenantId == command.TenantId && operation.AgentId == command.AgentId && operation.Purpose == RestorePurpose.Precheck &&
                                      operation.Attempts.Any(attempt => attempt.Id == command.AttemptId)
                                  select artifact.SourceMetadataJson).SingleOrDefaultAsync(cancellationToken);
            if (metadata is not null) engine = BackupArtifactEngine.Read(metadata);
        }
        completion = await WithSourceTimesAsync(command, completion, cancellationToken);
        Guid? missingReplicaId = null;
        Dictionary<Guid, RestorePartOutcome> before = [];
        var outcome = await MutateAttemptAsync(command, operation =>
        {
            before = operation.Parts.ToDictionary(part => part.Id, part => part.Outcome);
            missingReplicaId = MissingReplica(operation, completion);
            if (operation.Purpose != RestorePurpose.Execution && completion.Status == RestoreStatus.Succeeded)
            {
                var result = RestoreInputValidation.ReadResult(completion.ResultJson);
                if (operation.Purpose == RestorePurpose.Precheck && !SuccessfulPrecheck(result, operation.Options, engine) ||
                    operation.Purpose == RestorePurpose.Discovery && result?.Discovery is null ||
                    operation.Purpose == RestorePurpose.Verification && !SuccessfulVerification(result))
                    throw new ArgumentException("A successful read-only operation requires its actual report.");
            }
            var reports = operation.Parts.Count == 0 && operation.Purpose != RestorePurpose.Execution ? [] : completion.PartReports;
            var final = completion with { PartReports = reports };
            if (operation.IsTerminal && SameJson(operation.ResultJson, final.ResultJson)) final = final with { ResultJson = operation.ResultJson };
            operation.Complete(command.LeaseToken, command.Now, final);
        }, cancellationToken, (operation, context) => AddPartAudits(context, operation, before, command.Now),
            async (_, context, _) =>
            {
                if (completion.Status == RestoreStatus.Failed && missingReplicaId is { } missing)
                    await PostgreSqlReplicaMissingReporter.MarkMissingAsync(context, command.TenantId, missing, BackupReplica.MissingVerificationMethod, cancellationToken);
            });
        return outcome;
    }

    private async Task<RestoreCompletion> WithSourceTimesAsync(RestoreLeaseCommand command, RestoreCompletion completion, CancellationToken cancellationToken)
    {
        if (RestoreInputValidation.ReadResult(completion.ResultJson) is not { SourceBackup: { } reported } result) return completion;
        await using var context = open(command.TenantId);
        var source = await (from operation in context.RestoreOperations.AsNoTracking()
                            where operation.TenantId == command.TenantId && operation.AgentId == command.AgentId &&
                                operation.Attempts.Any(attempt => attempt.Id == command.AttemptId)
                            from artifact in context.BackupArtifacts
                            where artifact.TenantId == command.TenantId &&
                                artifact.Id == (operation.Parts.Where(part => part.Ordinal == 1).Select(part => (Guid?)part.ArtifactId).FirstOrDefault() ?? operation.ArtifactId)
                            select new { artifact.SourceMetadataJson, artifact.AppliedOptionsJson, artifact.BackupFinishedAt }).SingleOrDefaultAsync(cancellationToken);
        var metadata = source is null ? null : BackupMetadataProjection.Read(source.SourceMetadataJson, source.AppliedOptionsJson);
        var stamped = result with
        {
            SourceBackup = reported with { BackupStartedAt = metadata?.BackupStartedAt, BackupFinishedAt = source?.BackupFinishedAt ?? metadata?.BackupFinishedAt }
        };
        return completion with { ResultJson = System.Text.Json.JsonSerializer.Serialize(stamped, System.Text.Json.JsonSerializerOptions.Web) };
    }

    private static Guid? MissingReplica(RestoreOperation operation, RestoreCompletion completion)
    {
        var result = RestoreInputValidation.ReadResult(completion.ResultJson);
        if (result?.Parts.FirstOrDefault(part => part.FailureCode == AgentReplicaMissingReason) is { } failed)
            return operation.Parts.SingleOrDefault(part => part.Ordinal == failed.Ordinal)?.ReplicaId ?? (operation.Parts.Count == 0 ? operation.ReplicaId : null);
        return operation.Parts.Count < 2 && result?.PreCheck.Any(item => item.CheckId == AgentSourceReplicaCheck && item.ReasonCode == AgentReplicaMissingReason) == true
            ? operation.ReplicaId
            : null;
    }

    private const string AgentSourceReplicaCheck = "source.replica";

    private const string AgentReplicaMissingReason = "replica-missing";

    private static bool SuccessfulVerification(BackupPlatform.Contracts.Restores.RestoreTaskResult? result) =>
        result?.Verification is { Checks.Count: > 0 } verification && verification.Checks.All(check => check.Status == "Passed");

    private static bool SameJson(string? stored, string? reported)
    {
        if (stored is null || reported is null) return stored is null && reported is null;
        try { return JsonNode.DeepEquals(JsonNode.Parse(stored), JsonNode.Parse(reported)); }
        catch (System.Text.Json.JsonException) { return false; }
    }

    internal async Task<RestoreCleanupClaim?> ClaimCleanupAsync(TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, agentId, cancellationToken)) return null;
        if (!await context.Agents.AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Active, cancellationToken)) return null;
        var busy = await context.RestoreAttempts.AsNoTracking().AnyAsync(attempt => attempt.TenantId == tenantId && attempt.AgentId == agentId &&
                (attempt.Status == RestoreStatus.Leased || attempt.Status == RestoreStatus.Running) && attempt.LeaseExpiresAt > now, cancellationToken) ||
            await context.BackupRunAttempts.AsNoTracking().AnyAsync(attempt => attempt.TenantId == tenantId && attempt.AgentId == agentId &&
                (attempt.Status == BackupStatus.Leased || attempt.Status == BackupStatus.Running) && attempt.LeaseExpiresAt > now, cancellationToken);
        if (busy) return null;
        var owed = await Operations(context).Where(operation => operation.TenantId == tenantId && operation.AgentId == agentId && operation.Cleanup.State == RestoreCleanupState.Pending)
            .OrderBy(operation => operation.CompletedAt).ThenBy(operation => operation.Id).ToListAsync(cancellationToken);
        var next = owed.FirstOrDefault(operation => operation.IsTerminal && operation.Cleanup.CanLease(now));
        if (next is null) return null;
        var metadata = await context.BackupArtifacts.AsNoTracking().Where(artifact => artifact.TenantId == tenantId && artifact.Id == next.ArtifactId)
            .Select(artifact => artifact.SourceMetadataJson).SingleOrDefaultAsync(cancellationToken);
        var engine = metadata is null ? null : BackupArtifactEngine.Read(metadata);
        if (engine is null) return null;
        var token = Guid.NewGuid();
        if (!next.TryLeaseCleanup(token, now, leaseDuration)) return null;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RestoreCleanupClaim(next, token, engine);
    }

    internal async Task<BackupMutationResult> CompleteCleanupAsync(TenantId tenantId, AgentId agentId, Guid operationId, Guid leaseToken, bool removed, string? failureCode, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, agentId, cancellationToken)) return BackupMutationResult.NotFound;
        var operation = await Operations(context).SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.AgentId == agentId && entity.Id == operationId, cancellationToken);
        if (operation is null || operation.Cleanup.Kind == RestoreCleanupKind.None) return BackupMutationResult.NotFound;
        var before = operation.Cleanup.State;
        try { operation.ReportCleanup(leaseToken, removed, failureCode, now); }
        catch (InvalidOperationException) { return BackupMutationResult.Conflict; }
        if (before != RestoreCleanupState.Completed) AddCleanupAudit(context, operation, now, null, removed ? "restore.cleanup.completed" : "restore.cleanup.failed");
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return BackupMutationResult.Conflict; }
        await transaction.CommitAsync(cancellationToken);
        return BackupMutationResult.Accepted;
    }

    internal async Task<RestoreCleanupRequestResult> RequestCleanupAsync(TenantId tenantId, Guid restoreId, DateTimeOffset now, TimeSpan rollbackRetention, Guid? requestedByUserId,
        CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        await using var context = open(tenantId);
        var owner = await context.RestoreOperations.AsNoTracking().Where(operation => operation.TenantId == tenantId && operation.Id == restoreId)
            .Select(operation => operation.AgentId).SingleOrDefaultAsync(cancellationToken);
        if (owner is null) return new RestoreCleanupRequestResult(RestoreCleanupRequestOutcome.NotFound);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, owner, cancellationToken)) return new RestoreCleanupRequestResult(RestoreCleanupRequestOutcome.NotFound);
        var operation = await Operations(context).SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.Id == restoreId && entity.AgentId == owner, cancellationToken);
        if (operation is null) return new RestoreCleanupRequestResult(RestoreCleanupRequestOutcome.NotFound);
        DateTimeOffset? retainedUntil = operation.Cleanup is { Kind: RestoreCleanupKind.RollbackCopy, State: RestoreCleanupState.Retained } && operation.CompletedAt is { } completedAt
            ? completedAt + rollbackRetention : null;
        if (retainedUntil > now) return new RestoreCleanupRequestResult(RestoreCleanupRequestOutcome.RetentionNotElapsed, operation, retainedUntil);
        if (!operation.RequestCleanup(now, requestedByUserId)) return new RestoreCleanupRequestResult(RestoreCleanupRequestOutcome.NotApplicable, operation);
        AddCleanupAudit(context, operation, now, requestedByUserId, "restore.cleanup.requested");
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return new RestoreCleanupRequestResult(RestoreCleanupRequestOutcome.NotApplicable, operation); }
        await transaction.CommitAsync(cancellationToken);
        return new RestoreCleanupRequestResult(RestoreCleanupRequestOutcome.Accepted, operation, retainedUntil);
    }

    private static void AddCleanupAudit(PlatformDbContext context, RestoreOperation operation, DateTimeOffset now, Guid? actorId, string action) =>
        context.RecordAudit(AuditEvent.Record(now, actorId is { } user ? new UserId(user) : UserId.System, actorId is null ? AuditActorKind.System : AuditActorKind.User, action,
            operation.TenantId, "restore", operation.Id.ToString("D"), new Dictionary<string, object?>
            {
                ["artifactId"] = operation.ArtifactId, ["agentId"] = operation.AgentId.Value, ["kind"] = operation.Cleanup.Kind.ToString(), ["database"] = operation.Cleanup.DatabaseName,
                ["state"] = operation.Cleanup.State.ToString(), ["attempts"] = operation.Cleanup.Attempts, ["failure"] = operation.Cleanup.LastFailureCode
            }));

    internal async Task<int> ExpireStaleAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        await using var scan = open(null);
        var stale = await scan.RestoreAttempts.AsNoTracking().Where(attempt => (attempt.Status == RestoreStatus.Leased || attempt.Status == RestoreStatus.Running) && attempt.LeaseExpiresAt <= now)
            .OrderBy(attempt => attempt.LeaseExpiresAt).Take(MaxScanBatch).Select(attempt => new { attempt.TenantId, attempt.AgentId, attempt.Id }).ToListAsync(cancellationToken);
        var expired = 0;
        foreach (var attempt in stale)
        {
            var changed = false;
            var result = await MutateAttemptAsync(new RestoreLeaseCommand(attempt.TenantId, attempt.AgentId, attempt.Id, Guid.Empty, now), operation => changed = operation.Expire(now), cancellationToken);
            if (result == BackupMutationResult.Accepted && changed) expired++;
        }
        return expired;
    }

    internal async Task<int> ExpireUnclaimedAsync(DateTimeOffset now, TimeSpan maximumWait, CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        var cutoff = now - maximumWait;
        await using var scan = open(null);
        var waiting = await scan.RestoreOperations.AsNoTracking().Where(operation => operation.Status == RestoreStatus.Pending && operation.CreatedAt <= cutoff)
            .OrderBy(operation => operation.CreatedAt).ThenBy(operation => operation.Id).Take(MaxScanBatch)
            .Select(operation => new { operation.TenantId, operation.AgentId, operation.Id }).ToListAsync(cancellationToken);
        var withdrawn = 0;
        foreach (var candidate in waiting)
        {
            var changed = false;
            var result = await MutateAsync(candidate.TenantId, candidate.AgentId, operation => operation.Id == candidate.Id,
                operation => changed = operation.ExpireUnclaimed(now, maximumWait), cancellationToken);
            if (result == BackupMutationResult.Accepted && changed) withdrawn++;
        }
        return withdrawn;
    }

    private Task<BackupMutationResult> MutateAttemptAsync(RestoreLeaseCommand command, Action<RestoreOperation> mutate, CancellationToken cancellationToken,
        Action<RestoreOperation, PlatformDbContext>? after = null, Func<RestoreOperation, PlatformDbContext, CancellationToken, Task>? afterAsync = null) =>
        MutateAsync(command.TenantId, command.AgentId, operation => operation.Attempts.Any(attempt => attempt.Id == command.AttemptId && attempt.TenantId == command.TenantId && attempt.AgentId == command.AgentId),
            operation =>
            {
                if (operation.CurrentAttempt.Id != command.AttemptId) throw new InvalidOperationException("The attempt is no longer current.");
                mutate(operation);
            }, cancellationToken, after, afterAsync);

    private async Task<BackupMutationResult> MutateAsync(TenantId tenantId, AgentId agentId, Expression<Func<RestoreOperation, bool>> selector, Action<RestoreOperation> mutate,
        CancellationToken cancellationToken, Action<RestoreOperation, PlatformDbContext>? after = null, Func<RestoreOperation, PlatformDbContext, CancellationToken, Task>? afterAsync = null)
    {
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, agentId, cancellationToken)) return BackupMutationResult.NotFound;
        var operation = await Operations(context).Where(entity => entity.TenantId == tenantId && entity.AgentId == agentId).Where(selector).SingleOrDefaultAsync(cancellationToken);
        if (operation is null) return BackupMutationResult.NotFound;
        try { mutate(operation); }
        catch (InvalidOperationException) { return BackupMutationResult.Conflict; }
        catch (ArgumentException) { return BackupMutationResult.Conflict; }
        after?.Invoke(operation, context);
        if (afterAsync is not null) await afterAsync(operation, context, cancellationToken);
        AddTerminalAudits(context);
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return BackupMutationResult.Conflict; }
        await transaction.CommitAsync(cancellationToken);
        return BackupMutationResult.Accepted;
    }

    private static bool SuccessfulPrecheck(BackupPlatform.Contracts.Restores.RestoreTaskResult? result, RestoreOptions options, string? engine) =>
        DatabaseEngines.IsValid(engine) && result is { PreCheck.Count: > 0, SourceBackup: not null, FileMappings: not null } && (engine != DatabaseEngines.MsSql || result.FileMappings.Count > 0) &&
        result.PreCheck.All(item => item.Status is "Passed" or "Warning" or "Skipped") &&
        (!options.VerifyChecksum || result.ChecksumVerified) && (!options.VerifyBackup || result.BackupVerified);

    private static bool MatchesPrecheck(RestoreOperation? precheck, RestoreCommand command, string engine) =>
        command.Purpose == RestorePurpose.Execution &&
        precheck is { Purpose: RestorePurpose.Precheck, Status: RestoreStatus.Succeeded, TargetState: RestoreTargetState.NotModified } &&
        precheck.ArtifactId == command.ArtifactId && precheck.AgentId == command.AgentId && precheck.Target == command.Target &&
        precheck.DatabaseName == command.DatabaseName && precheck.Mode == command.Mode && precheck.Options == command.Options &&
        (command.ReplicaId is null || command.ReplicaId == precheck.ReplicaId) &&
        SuccessfulPrecheck(RestoreInputValidation.ReadResult(precheck.ResultJson), command.Options, engine);

    private static void AddAudit(PlatformDbContext context, RestoreOperation operation, DateTimeOffset now, Guid? actorId, string action)
    {
        AuditActorKind actorKind = AuditActorKind.System;
        string? actorRole = null;
        if (actorId is { } uid)
        {
            var actorEntity = context.Users.AsNoTracking().FirstOrDefault(u => u.Id == new UserId(uid));
            if (actorEntity?.Role == UserRole.PlatformAdmin)
            {
                actorKind = AuditActorKind.PlatformAdmin;
                actorRole = "PlatformAdmin";
            }
            else
            {
                actorKind = AuditActorKind.UserAdmin;
                actorRole = actorEntity?.Role.ToString() ?? "UserAdmin";
            }
        }
        var details = new Dictionary<string, object?>
        {
            ["artifactId"] = operation.ArtifactId, ["replicaId"] = operation.ReplicaId, ["agentId"] = operation.AgentId.Value,
            ["target"] = new { host = operation.Target.Host, port = operation.Target.Port }, ["databaseName"] = operation.DatabaseName,
            ["purpose"] = operation.Purpose.ToString(), ["mode"] = operation.Mode.ToString(), ["precheckId"] = operation.PrecheckId,
            ["chainId"] = operation.ChainId, ["requestedTargetTime"] = operation.RequestedTargetTime, ["effectiveTargetTime"] = operation.EffectiveTargetTime,
            ["result"] = action == "restore.replica_fallback" ? "changed" : "accepted",
            ["actor"] = actorId?.ToString(),
            ["role"] = actorRole
        };
        context.RecordAudit(AuditEvent.Record(now, actorId is { } user ? new UserId(user) : UserId.System,
            actorKind, action, operation.TenantId,
            "restore", operation.Id.ToString("D"), details));
    }

    private static void AddPartAudits(PlatformDbContext context, RestoreOperation operation, IReadOnlyDictionary<Guid, RestorePartOutcome> before, DateTimeOffset now)
    {
        foreach (var part in operation.Parts.Where(part => part.IsTerminal && (!before.TryGetValue(part.Id, out var outcome) || outcome != part.Outcome)))
            context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System,
                part.Outcome == RestorePartOutcome.Applied ? "restore.part.applied" : "restore.part.refused", operation.TenantId, "restore", operation.Id.ToString("D"),
                new Dictionary<string, object?>
                {
                    ["partId"] = part.Id, ["ordinal"] = part.Ordinal, ["artifactId"] = part.ArtifactId, ["replicaId"] = part.ReplicaId,
                    ["backupType"] = part.BackupType, ["outcome"] = part.Outcome.ToString()
                }));
    }

    internal static void AddTerminalAudits(PlatformDbContext context)
    {
        foreach (var entry in context.ChangeTracker.Entries<RestoreOperation>().ToList())
        {
            var operation = entry.Entity;
            if (entry.State != EntityState.Modified || !operation.IsTerminal) continue;
            if (entry.OriginalValues.GetValue<RestoreStatus>(nameof(RestoreOperation.Status)) is RestoreStatus.Succeeded or RestoreStatus.Failed or RestoreStatus.Cancelled or RestoreStatus.AgentLost) continue;
            context.RecordAudit(AuditEvent.Record(operation.CompletedAt ?? DateTimeOffset.UtcNow, UserId.System, AuditActorKind.System,
                operation.Purpose switch
                {
                    RestorePurpose.Precheck => "restore.precheck.completed",
                    RestorePurpose.Discovery => "restore.discovery.completed",
                    RestorePurpose.Verification => "restore.verification.completed",
                    _ => "restore.completed"
                }, operation.TenantId, "restore", operation.Id.ToString("D"), new Dictionary<string, object?>
                {
                    ["artifactId"] = operation.ArtifactId, ["attemptId"] = operation.CurrentAttempt.Id,
                    ["chainId"] = operation.ChainId, ["requestedTargetTime"] = operation.RequestedTargetTime, ["effectiveTargetTime"] = operation.EffectiveTargetTime,
                    ["result"] = operation.Status.ToString(), ["targetState"] = operation.TargetState?.ToString(), ["failure"] = operation.FailureCode,
                    ["outcome"] = RestoreService.VerificationOutcome(operation), ["cleanupState"] = operation.Cleanup.Kind == RestoreCleanupKind.None ? null : operation.Cleanup.State.ToString(),
                    ["durationMs"] = operation.StartedAt is { } started && operation.CompletedAt is { } completed ? (long)(completed - started).TotalMilliseconds : null
                }));
        }
    }

    private static IQueryable<RestoreOperation> Operations(PlatformDbContext context) =>
        context.RestoreOperations.Include(operation => operation.Attempts).Include(operation => operation.Parts).Include(operation => operation.Pins).AsSplitQuery();


    private static async Task<(IReadOnlyList<RestorePartReplica>? Replicas, RestorePart? Unusable)> ResolvePartReplicasAsync(PlatformDbContext context,
        RestoreOperation operation, AgentId agentId, DateTimeOffset now, bool direct, CancellationToken cancellationToken)
    {
        if (operation.Parts.Count == 0) return (null, null);
        var resolved = new List<RestorePartReplica>(operation.Parts.Count);
        foreach (var part in operation.Parts.OrderBy(part => part.Ordinal))
        {
            if (!await LockArtifactAsync(context, operation.TenantId, part.ArtifactId, cancellationToken) ||
                !await LockReplicaAsync(context, operation.TenantId, part.ArtifactId, part.ReplicaId, cancellationToken)) return (null, part);
            var artifact = await context.BackupArtifacts.AsNoTracking().Include(entity => entity.Replicas)
                .SingleOrDefaultAsync(entity => entity.TenantId == operation.TenantId && entity.Id == part.ArtifactId, cancellationToken);
            var replica = artifact?.Replicas.SingleOrDefault(entity => entity.Id == part.ReplicaId);
            if (artifact is null || replica is null) return (null, part);
            var decision = RestoreSourceEvaluator.Evaluate(artifact, replica, agentId, now, direct, allowChainTypes: true);
            if (!decision.Eligible) return (null, part);
            DateTimeOffset? logEndsAt = artifact.BackupType == BackupTypes.TransactionLog && artifact.BackupFinishedAt is { } finished
                ? RestoreChainMember.ProvenEnd(finished, artifact.LastValidRestoreTime)
                : null;
            resolved.Add(new RestorePartReplica(part.Ordinal, replica, decision.Access!.Value, artifact.Format, artifact.SourceChecksum, logEndsAt, artifact.SourceUtcOffsetMinutes));
        }
        return (resolved, null);
    }

    private static RestoreCompletion UnusablePart(RestoreOperation operation, RestorePart unusable)
    {
        var result = new BackupPlatform.Contracts.Restores.RestoreTaskResult
        {
            PreCheck = [new(AgentSourceReplicaCheck, "Failed", "replica-unavailable", $"Part {unusable.Ordinal} ({unusable.BackupType}): No usable copy of this backup is available.")]
        };
        return new RestoreCompletion(RestoreStatus.Failed, RestoreAgentFailureCodes.ReplicaUnavailable, RestoreTargetState.NotModified,
            System.Text.Json.JsonSerializer.Serialize(result, System.Text.Json.JsonSerializerOptions.Web), TemporaryDatabaseRemoved: true)
        {
            PartReports = [.. operation.Parts.Select(part => new RestorePartReport(part.Ordinal,
                part.Ordinal == unusable.Ordinal ? RestorePartOutcome.Failed : RestorePartOutcome.Cancelled))]
        };
    }

    private static async Task<bool> LockArtifactAsync(PlatformDbContext context, TenantId tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        var locked = await context.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM backup_artifacts WHERE \"Id\" = {artifactId} AND \"TenantId\" = {tenantId.Value} FOR NO KEY UPDATE").ToListAsync(cancellationToken);
        return locked.Count > 0;
    }

    private static async Task<bool> LockReplicaAsync(PlatformDbContext context, TenantId tenantId, Guid artifactId, Guid replicaId, CancellationToken cancellationToken)
    {
        var locked = await context.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM backup_replicas WHERE \"Id\" = {replicaId} AND \"ArtifactId\" = {artifactId} AND \"TenantId\" = {tenantId.Value} FOR UPDATE").ToListAsync(cancellationToken);
        return locked.Count > 0;
    }

    private static async Task<IReadOnlyList<string>?> SourcePathsAsync(PlatformDbContext context, Guid artifactId, TenantId tenantId, string engine, CancellationToken cancellationToken)
    {
        if (engine != DatabaseEngines.FileSystem) return null;
        var configuration = await (from artifact in context.BackupArtifacts.AsNoTracking()
                                   join attempt in context.BackupRunAttempts.AsNoTracking() on artifact.AttemptId equals attempt.Id
                                   join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                                   where artifact.Id == artifactId && artifact.TenantId == tenantId && run.TenantId == tenantId
                                   select run.Configuration).FirstOrDefaultAsync(cancellationToken);
        return configuration?.Files?.Paths;
    }
}

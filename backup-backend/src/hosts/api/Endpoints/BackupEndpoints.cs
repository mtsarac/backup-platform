using Microsoft.EntityFrameworkCore;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Api.Databases;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using Microsoft.AspNetCore.Authorization;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.Api.Endpoints;

public sealed record DashboardAgentCountsResponse(int Total, int Online, int Offline, int Unknown, int Disabled, int Revoked);

public sealed record DashboardResponse(
    DashboardJobCounts Jobs, DashboardAgentCountsResponse Agents, DashboardRunCounts Runs, DashboardArtifactCounts Artifacts,
    IReadOnlyList<BackupRunView> RecentRuns, IReadOnlyList<BackupJobView> UpcomingJobs);

public static class BackupEndpoints
{
    public static IEndpointRouteBuilder MapBackupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenant = endpoints.MapTenantGroup();
        tenant.MapPost("/backup-jobs", CreateJobAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupJobView>(StatusCodes.Status201Created);
        tenant.MapGet("/backup-jobs", ListJobsAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupJobView[]>();
        tenant.MapGet("/backup-jobs/health-timeline", GetHealthTimelineAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupHealthTimelineView>();
        tenant.MapPut("/backup-jobs/{jobId:guid}", UpdateJobAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>().Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status409Conflict);
        tenant.MapDelete("/backup-jobs/{jobId:guid}", ArchiveJobAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync);
        tenant.MapGet("/dashboard", GetDashboardAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<DashboardResponse>();
        tenant.MapGet("/backup-jobs/{jobId:guid}", GetJobAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupJobView>();
        tenant.MapGet("/backup-jobs/{jobId:guid}/restore-points", ListRestorePointsAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<RestorePointResolution>();
        tenant.MapPost("/backup-jobs/{jobId:guid}/restore-precheck", PrecheckRestorePlanAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<RestorePlanPrecheckView>();
        tenant.MapPut("/backup-jobs/{jobId:guid}/plan", ChangePlanAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>().Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status409Conflict);
        tenant.MapGet("/backup-jobs/{jobId:guid}/schedule/occurrences", ListOccurrencesAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupOccurrenceView[]>();
        tenant.MapGet("/backup-jobs/{jobId:guid}/history", ListJobHistoryAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).WithListQuery().Produces<BackupJobHistoryPage>();
        tenant.MapPut("/backup-jobs/{jobId:guid}/retention", ChangeRetentionAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>().Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status409Conflict);
        tenant.MapPost("/backup-jobs/{jobId:guid}/enable", EnableAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>();
        tenant.MapPost("/backup-jobs/{jobId:guid}/disable", DisableAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>();
        tenant.MapPost("/backup-jobs/{jobId:guid}/runs", StartRunAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupRunView>();
        tenant.MapGet("/backup-runs", ListRunsAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).WithListQuery().Produces<BackupRunPage>();
        tenant.MapGet("/backup-jobs/{jobId:guid}/runs", ListJobRunsAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).WithListQuery().Produces<BackupRunPage>();
        tenant.MapGet("/backup-runs/{runId:guid}", GetRunAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupRunView>();
        tenant.MapPost("/backup-runs/{runId:guid}/cancel", CancelAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupRunView>();
        tenant.MapPost("/backup-runs/{runId:guid}/retry", RetryAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupRunView>();
        tenant.MapPost("/backup-runs/{runId:guid}/pause", PauseAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        tenant.MapPost("/backup-runs/{runId:guid}/resume", ResumeAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        endpoints.MapPost("/api/backups/runs/{runId:guid}/pause", PauseBrowserAsync).RequireAuthorization();
        endpoints.MapPost("/api/backups/runs/{runId:guid}/resume", ResumeBrowserAsync).RequireAuthorization();
        return endpoints;
    }

    private static async Task<IResult> CreateJobAsync(CreateBackupJobRequest request, HttpContext context, ITenantContext tenant,
        BackupOrchestrator service, BackupScheduleService schedules, DatabaseCredentialVault vault, AgentConnectivityQueryService agents, IIdempotencyFingerprintKey fingerprintKey, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var keys = context.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !BackupInputValidation.IsValidKey(keys[0])) return Json400("Idempotency-Key", "A single valid Idempotency-Key header is required (1-128 printable ASCII characters).");
        if (request.Configuration is null) return Invalid("Invalid backup job configuration.");
        var idempotency = BackupJobFingerprint.Compute(await fingerprintKey.GetAsync(cancellationToken), tenant.TenantId!, keys[0]!, request);
        string? minted = null;
        try
        {
            if (await service.FindReplayAsync(tenant.TenantId!, idempotency, cancellationToken) is { } replay) return ReplayResult(replay);
            if (!await MayStoreLoginAsync(agents, tenant, request.AgentId, request.Configuration, cancellationToken)) return Results.NotFound();
            var exchanged = await ExchangeLoginAsync(vault, request.AgentId, request.Configuration, cancellationToken, idempotency.Fingerprint);
            if (request.Configuration.DatabaseLogin is not null) minted = exchanged.DatabaseCredentialReference;
            request = request with { Configuration = exchanged };
            var created = await service.CreateJobAsync(tenant.TenantId!, request, idempotency, cancellationToken, currentUser.UserId!);
            switch (created.Outcome)
            {
                case BackupJobCreateOutcome.NotFound:
                    await DropMintedAsync(vault, minted);
                    return Results.NotFound();
                case BackupJobCreateOutcome.Conflict:
                    await DropMintedAsync(vault, minted);
                    return ReplayResult(created);
                case BackupJobCreateOutcome.Replayed:
                    return ReplayResult(created);
                default:
                    if (created.Job!.Plan?.Entries.Any(entry => entry.Schedule.Enabled) == true) await schedules.TrySynchronizeAsync(tenant.TenantId!, created.Job.Id, cancellationToken);
                    return Results.Created($"/api/tenants/{tenant.TenantId!.Value}/backup-jobs/{created.Job.Id}", created.Job);
            }
        }
        catch (InvalidBackupScheduleException exception) { await DropMintedAsync(vault, minted); return InvalidSchedule(exception); }
        catch (InvalidBackupJobException exception) { await DropMintedAsync(vault, minted); return InvalidJob(exception); }
        catch (ArgumentException) { await DropMintedAsync(vault, minted); return Invalid("Invalid backup job configuration."); }
    }

    private static IResult Json400(string field, string message) => Results.BadRequest(new { error = "invalid_request", field, code = "invalid_value", message });

    private static IResult ReplayResult(BackupJobCreation answer) => answer.Outcome == BackupJobCreateOutcome.Replayed
        ? Results.Ok(answer.Job)
        : Results.Conflict(new { error = "idempotency_conflict", message = "This Idempotency-Key was already used for a different backup job request." });

    private static Task DropMintedAsync(DatabaseCredentialVault vault, string? reference) => reference is null ? Task.CompletedTask : vault.DeleteAsync(reference, CancellationToken.None);

    private static async Task<bool> MayStoreLoginAsync(AgentConnectivityQueryService agents, ITenantContext tenant, Guid agentId, BackupExecutionConfiguration? configuration, CancellationToken cancellationToken) =>
        configuration?.DatabaseLogin is null || await agents.GetAsync(tenant.TenantId!, new AgentId(agentId), cancellationToken) is not null;

    private static async Task<BackupExecutionConfiguration> ExchangeLoginAsync(DatabaseCredentialVault vault, Guid agentId, BackupExecutionConfiguration? configuration, CancellationToken cancellationToken, string? referenceSeed = null)
    {
        if (configuration is null) return configuration!;
        try
        {
            return configuration with
            {
                DatabaseCredentialReference = await vault.PrepareAsync(agentId, configuration.IntegratedSecurity, configuration.DatabaseLogin, configuration.DatabaseCredentialReference, cancellationToken, referenceSeed),
                DatabaseLogin = null
            };
        }
        catch (DatabaseLoginRejectedException)
        {
            throw new InvalidBackupJobException("configuration.databaseLogin");
        }
    }

    private static async Task<IResult> GetJobAsync(Guid jobId, ITenantContext tenant, IBackupUiStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        var job = await store.GetJobAsync(tenant.TenantId!, jobId, time.GetUtcNow(), cancellationToken);
        return job is null ? Results.NotFound() : Results.Ok(job);
    }

    private static async Task<IResult> ListRestorePointsAsync(Guid jobId, DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset? at, bool? latest, ITenantContext tenant,
        RestorePointService service, TimeProvider time, CancellationToken cancellationToken)
    {
        var end = to ?? time.GetUtcNow();
        var start = from ?? end.AddDays(-30);
        try
        {
            return Results.Ok(await service.ListAsync(tenant.TenantId!, new RestorePointQuery(jobId, start, end, at, latest ?? false), cancellationToken));
        }
        catch (JobNotFoundException)
        {
            return Results.NotFound();
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", field = exception.ParamName ?? "range", code = "invalid_value", message = exception.Message });
        }
    }

    private static async Task<IResult> PrecheckRestorePlanAsync(Guid jobId, RestorePlanPrecheckRequest request, ITenantContext tenant,
        RestorePlanPrecheckService service, CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.PrecheckAsync(tenant.TenantId!, jobId, request, cancellationToken));
        }
        catch (JobNotFoundException)
        {
            return Results.NotFound();
        }
        catch (InvalidRestoreRequestException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code, message = "Invalid restore precheck request field." });
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", field = exception.ParamName ?? "request", code = "invalid_value", message = exception.Message });
        }
    }

    private static async Task<IResult> ListJobsAsync(bool? includeArchived, bool? enabled, ITenantContext tenant, IBackupUiStore store, TimeProvider time, CancellationToken cancellationToken) =>
        Results.Ok(await store.ListJobsAsync(tenant.TenantId!, time.GetUtcNow(), includeArchived ?? false, cancellationToken, enabled));

    private static async Task<IResult> GetHealthTimelineAsync(string? timeZone, ITenantContext tenant, IBackupUiStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(timeZone) || !TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZone, out _))
            return Results.BadRequest(new { error = "invalid_request", field = "timeZone", code = "invalid_value" });
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone ?? ""); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            return Results.BadRequest(new { error = "invalid_request", field = "timeZone", code = "invalid_value" });
        }
        return Results.Ok(await store.GetHealthTimelineAsync(tenant.TenantId!, zone, time.GetUtcNow(), cancellationToken));
    }

    private static async ValueTask<object?> ArchivedJobConflictAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (BackupJobArchivedException) { return Results.Conflict(new { error = "job_archived", message = "The backup job is archived and cannot be changed." }); }
    }

    private static async Task<IResult> ArchiveJobAsync(Guid jobId, ITenantContext tenant, BackupScheduleService schedules, IUserAccessStore users, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        if (await users.GetUserAsync(currentUser.UserId!, cancellationToken) is not { Role: UserRole.UserAdmin or UserRole.PlatformAdmin })
            return Results.Json(new { error = "forbidden", message = "Only a tenant or platform administrator can archive a backup job." }, statusCode: StatusCodes.Status403Forbidden);
        return await schedules.ArchiveAsync(tenant.TenantId!, jobId, cancellationToken, currentUser.UserId!) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> UpdateJobAsync(Guid jobId, UpdateBackupJobRequest request, HttpContext context, ITenantContext tenant,
        BackupOrchestrator service, BackupScheduleService schedules, DatabaseCredentialVault vault, AgentConnectivityQueryService agents, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        if (BackupVersion.Parse(request.Version) is null) return VersionRequired();
        string? minted = null;
        try
        {
            if (!await MayStoreLoginAsync(agents, tenant, request.AgentId, request.Configuration, cancellationToken)) return Results.NotFound();
            var exchanged = await ExchangeLoginAsync(vault, request.AgentId, request.Configuration, cancellationToken);
            if (request.Configuration?.DatabaseLogin is not null) minted = exchanged.DatabaseCredentialReference;
            request = request with { Configuration = exchanged };
            var updated = await service.UpdateJobAsync(tenant.TenantId!, jobId, request, cancellationToken, currentUser.UserId!);
            if (updated is null) return Results.NotFound();
            minted = null;
            if (updated.ReplacedCredentialReference is { } replaced) await vault.RetireAsync(replaced, CancellationToken.None);
            await schedules.TrySynchronizeAsync(tenant.TenantId!, jobId, cancellationToken);
            return Results.Ok(updated.Job);
        }
        catch (JobVersionConflictException) { return VersionConflict(); }
        catch (DbUpdateConcurrencyException) { return VersionConflict(); }
        catch (InvalidBackupScheduleException exception) { return InvalidSchedule(exception); }
        catch (InvalidBackupJobException exception) { return InvalidJob(exception); }
        catch (ArgumentException) { return Invalid("Invalid backup job configuration."); }
        finally { await DropMintedAsync(vault, minted); }
    }

    private static async Task<IResult> GetDashboardAsync(ITenantContext tenant, IBackupUiStore store,
        AgentConnectivityQueryService connectivity, TimeProvider time, CancellationToken cancellationToken)
    {
        var summary = await store.GetDashboardAsync(tenant.TenantId!, time.GetUtcNow(), cancellationToken);
        var agents = await connectivity.SummarizeAsync(tenant.TenantId!, cancellationToken);
        return Results.Ok(new DashboardResponse(summary.Jobs, new DashboardAgentCountsResponse(agents.Total, agents.Online, agents.Offline, agents.Unknown, agents.Disabled, agents.Revoked),
            summary.Runs, summary.Artifacts, summary.RecentRuns, summary.UpcomingJobs));
    }

    private static async Task<IResult> ChangePlanAsync(Guid jobId, BackupPlanRequest request, ITenantContext tenant, BackupScheduleService schedules, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        if (BackupVersion.Parse(request.Version) is null) return VersionRequired();
        try
        {
            var job = await schedules.ChangePlanAsync(tenant.TenantId!, jobId, request, cancellationToken, currentUser.UserId!);
            return job is null ? Results.NotFound() : Results.Ok(job);
        }
        catch (JobVersionConflictException) { return VersionConflict(); }
        catch (DbUpdateConcurrencyException) { return VersionConflict(); }
        catch (InvalidBackupScheduleException exception) { return InvalidSchedule(exception); }
        catch (ArgumentException) { return Invalid("Invalid plan."); }
    }

    private static async Task<IResult> EnableAsync(Guid jobId, ITenantContext tenant, BackupScheduleService schedules, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var job = await schedules.SetEnabledAsync(tenant.TenantId!, jobId, true, cancellationToken, currentUser.UserId!);
        return job is null ? Results.NotFound() : Results.Ok(job);
    }

    private static async Task<IResult> ChangeRetentionAsync(Guid jobId, BackupRetentionPolicyRequest request, ITenantContext tenant, BackupArtifactService service, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        if (BackupVersion.Parse(request.Version) is null) return VersionRequired();
        try
        {
            var job = await service.ChangeJobRetentionAsync(tenant.TenantId!, jobId, request, cancellationToken, currentUser.UserId!);
            return job is null ? Results.NotFound() : Results.Ok(job);
        }
        catch (JobVersionConflictException) { return VersionConflict(); }
        catch (DbUpdateConcurrencyException) { return VersionConflict(); }
        catch (ArgumentException) { return Results.BadRequest(new { error = "invalid_request", field = "retention", code = "invalid_value", message = "Invalid retention policy." }); }
    }

    private static async Task<IResult> DisableAsync(Guid jobId, ITenantContext tenant, BackupScheduleService schedules, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var job = await schedules.SetEnabledAsync(tenant.TenantId!, jobId, false, cancellationToken, currentUser.UserId!);
        return job is null ? Results.NotFound() : Results.Ok(job);
    }

    private static async Task<IResult> ListOccurrencesAsync(Guid jobId, int? limit, ITenantContext tenant, BackupScheduleService schedules, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 100) return Invalid("Limit must be between 1 and 100.");
        var occurrences = await schedules.ListOccurrencesAsync(tenant.TenantId!, jobId, limit ?? 50, cancellationToken);
        return occurrences is null ? Results.NotFound() : Results.Ok(occurrences);
    }

    private static async Task<IResult> ListJobHistoryAsync(Guid jobId, string? type, string? result, [AsParameters] ListParams list,
        ITenantContext tenant, IBackupUiStore views, TimeProvider time, CancellationToken cancellationToken)
    {
        if (type is not null && !BackupTypes.IsKnown(type)) return Results.BadRequest(new { error = "invalid_request", field = "type", code = "invalid_value" });
        if (result is not null && !BackupJobHistoryResults.Run.Contains(result) && !BackupJobHistoryResults.Occurrence.Contains(result))
            return Results.BadRequest(new { error = "invalid_request", field = "result", code = "invalid_value" });
        if (await views.GetJobAsync(tenant.TenantId!, jobId, time.GetUtcNow(), cancellationToken) is null) return Results.NotFound();
        return Results.Ok(await views.ListJobHistoryAsync(tenant.TenantId!, jobId, new(list.ToQuery(), type, result), cancellationToken));
    }

    private static async Task<IResult> StartRunAsync(Guid jobId, string? backupType, HttpContext context, ITenantContext tenant, BackupOrchestrator service,
        IBackupRunStore store, IAgentPushDispatcher push, ILogger<BackupOrchestrator> logger, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var keys = context.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !BackupInputValidation.IsValidKey(keys[0])) return Invalid("A valid Idempotency-Key is required (1-128 printable ASCII characters).");
        if (backupType is not null && !BackupTypes.IsKnown(backupType)) return Invalid("Unknown backup type.");
        var result = await service.StartRunAsync(tenant.TenantId!, jobId, keys[0]!, cancellationToken, currentUser.UserId!, backupType ?? BackupTypes.Full);
        switch (result.Outcome)
        {
            case BackupStartOutcome.NotFound:
                return Results.NotFound();
            case BackupStartOutcome.SkippedOverlap:
                return Results.Conflict(new { error = "overlap_skipped", message = "The job's overlap policy is Skip and another run of this job is active; no run was started.", activeRunId = result.ActiveRunId });
            case BackupStartOutcome.AdmissionDenied:
                return Results.Conflict(new { error = "admission_denied", code = result.DenialCode, message = BackupOrchestrator.AdmissionMessage(result.DenialCode) });
            default:
                await HintAsync(push, result.Run!.AgentId, "WorkAvailable", logger);
                return Results.Ok(BackupOrchestrator.ToView(result.Run, (await store.GetJobAsync(tenant.TenantId!, jobId, cancellationToken))?.RetentionPolicy));
        }
    }

    private static async Task<IResult> ListRunsAsync(Guid? jobId, Guid? agentId, string? status, string? trigger,
        DateTimeOffset? from, DateTimeOffset? to, [AsParameters] ListParams list,
        ITenantContext tenant, IBackupUiStore views, CancellationToken cancellationToken)
    {
        var query = list.ToQuery();
        if (from > to) return Results.BadRequest(new { error = "invalid_request", field = "from", code = "invalid_date_range" });
        if (status is not null && !BackupJobHistoryResults.Run.Contains(status, StringComparer.OrdinalIgnoreCase))
            return Results.BadRequest(new { error = "invalid_request", field = "status", code = "invalid_value" });
        if (trigger is not null && trigger is not ("Manual" or "Scheduled" or "Retry"))
            return Results.BadRequest(new { error = "invalid_request", field = "trigger", code = "invalid_value" });
        return Results.Ok(await views.ListRunsAsync(tenant.TenantId!, new(query, jobId, agentId, status, from?.ToUniversalTime(), to?.ToUniversalTime(), trigger), cancellationToken));
    }

    private static async Task<IResult> ListJobRunsAsync(Guid jobId, Guid? agentId, string? status, string? trigger,
        DateTimeOffset? from, DateTimeOffset? to, [AsParameters] ListParams list,
        ITenantContext tenant, IBackupUiStore views, TimeProvider time, CancellationToken cancellationToken) =>
        await views.GetJobAsync(tenant.TenantId!, jobId, time.GetUtcNow(), cancellationToken) is null
            ? Results.NotFound()
            : await ListRunsAsync(jobId, agentId, status, trigger, from, to, list, tenant, views, cancellationToken);

    private static async Task<IResult> GetRunAsync(Guid runId, ITenantContext tenant, IBackupUiStore store, IReplicaRepairPlatformStore repairs, CancellationToken cancellationToken)
    {
        var run = await store.GetRunAsync(tenant.TenantId!, runId, cancellationToken);
        if (run is null) return Results.NotFound();
        var artifactIds = run.Attempts.SelectMany(attempt => attempt.Artifacts).Select(artifact => artifact.Id).Distinct().ToArray();
        var refusals = ReplicationRefusalMerge.ByDestination(
            await repairs.ListRefusalsAsync(tenant.TenantId!, artifactIds, cancellationToken));
        return Results.Ok(ReplicationRefusalMerge.WithRefusals(run, refusals));
    }

    private static Task<IResult> PauseAsync(Guid runId, ITenantContext tenant, IBackupRunStore store, TimeProvider time, ICurrentUser user, CancellationToken cancellationToken) =>
        SetPauseAsync(runId, tenant, store, time, user, false, cancellationToken);
    private static Task<IResult> ResumeAsync(Guid runId, ITenantContext tenant, IBackupRunStore store, TimeProvider time, ICurrentUser user, CancellationToken cancellationToken) =>
        SetPauseAsync(runId, tenant, store, time, user, true, cancellationToken);
    private static async Task<IResult> SetPauseAsync(Guid runId, ITenantContext tenant, IBackupRunStore store, TimeProvider time, ICurrentUser user, bool resume, CancellationToken cancellationToken) =>
        await store.SetPauseAsync(tenant.TenantId!, runId, resume, time.GetUtcNow(), cancellationToken, user.UserId) switch
        {
            BackupMutationResult.Accepted => Results.Ok(),
            BackupMutationResult.NotFound => Results.NotFound(),
            _ => Results.Conflict(new { error = "invalid_run_state" })
        };

    private static Task<IResult> PauseBrowserAsync(Guid runId, IBackupRunPlatformStore store, BackupPlatform.Tenancy.TenantResolutionService resolution,
        HttpContext context, IAuthorizationService authorization, TimeProvider time, ICurrentUser user, CancellationToken cancellationToken) =>
        SetBrowserPauseAsync(runId, store, resolution, context, authorization, time, user, false, cancellationToken);
    private static Task<IResult> ResumeBrowserAsync(Guid runId, IBackupRunPlatformStore store, BackupPlatform.Tenancy.TenantResolutionService resolution,
        HttpContext context, IAuthorizationService authorization, TimeProvider time, ICurrentUser user, CancellationToken cancellationToken) =>
        SetBrowserPauseAsync(runId, store, resolution, context, authorization, time, user, true, cancellationToken);
    private static async Task<IResult> SetBrowserPauseAsync(Guid runId, IBackupRunPlatformStore lookup, BackupPlatform.Tenancy.TenantResolutionService resolution,
        HttpContext context, IAuthorizationService authorization, TimeProvider time, ICurrentUser user, bool resume, CancellationToken cancellationToken)
    {
        var tenantId = await lookup.FindRunTenantAsync(runId, cancellationToken);
        if (tenantId is null || !await BackupHealthEndpoints.AuthorizeResolvedTenantAsync(tenantId, resolution, context, authorization, cancellationToken))
            return Results.NotFound();
        var store = context.RequestServices.GetRequiredService<IBackupRunStore>();
        return await store.SetPauseAsync(tenantId, runId, resume, time.GetUtcNow(), cancellationToken, user.UserId) switch
        {
            BackupMutationResult.Accepted => Results.Ok(),
            BackupMutationResult.NotFound => Results.NotFound(),
            _ => Results.Conflict(new { error = "invalid_run_state" })
        };
    }

    private static async Task<IResult> CancelAsync(Guid runId, ITenantContext tenant, BackupOrchestrator service,
        IBackupRunStore store, IAgentPushDispatcher push, ILogger<BackupOrchestrator> logger, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var run = await service.CancelAsync(tenant.TenantId!, runId, cancellationToken, currentUser.UserId!);
        if (run is null) return Results.NotFound();
        await HintAsync(push, run.AgentId, "CancellationRequested", logger);
        return Results.Ok(BackupOrchestrator.ToView(run, (await store.GetJobAsync(tenant.TenantId!, run.JobId, cancellationToken))?.RetentionPolicy));
    }

    private static async Task<IResult> RetryAsync(Guid runId, ITenantContext tenant, BackupOrchestrator service,
        IBackupRunStore store, IAgentPushDispatcher push, ILogger<BackupOrchestrator> logger, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var result = await service.RetryAsync(tenant.TenantId!, runId, cancellationToken, currentUser.UserId!);
        switch (result.Outcome)
        {
            case BackupRetryOutcome.NotFound:
                return Results.NotFound();
            case BackupRetryOutcome.JobArchived:
                return Results.Conflict(new { error = "retry_not_allowed", reason = "job_archived", message = "The backup job is archived." });
            case BackupRetryOutcome.JobDisabled:
                return Results.Conflict(new { error = "retry_not_allowed", reason = "job_disabled", message = "The backup job is disabled." });
            case BackupRetryOutcome.Started:
                await HintAsync(push, result.Run!.AgentId, "WorkAvailable", logger);
                return Results.Ok(BackupOrchestrator.ToView(result.Run, (await store.GetJobAsync(tenant.TenantId!, result.Run!.JobId, cancellationToken))?.RetentionPolicy));
            default:
                var (reason, message) = result.Outcome switch
                {
                    BackupRetryOutcome.Succeeded => ("succeeded", "A successful run is never retried."),
                    BackupRetryOutcome.Cancelled => ("cancelled", "A cancelled run is not retried."),
                    BackupRetryOutcome.InProgress => ("in_progress", "An attempt is already queued or running."),
                    BackupRetryOutcome.AttemptsExhausted => ("attempts_exhausted", "The run has used every attempt its retry policy allows."),
                    _ => ("job_overlap", "The job's overlap policy forbids reopening this run while another run of the job is active.")
                };
                return Results.Conflict(new { error = "retry_not_allowed", reason, message });
        }
    }

    private static async Task HintAsync(IAgentPushDispatcher push, BackupPlatform.Domain.Identity.AgentId agentId, string reason, ILogger logger)
    {
        try { await push.TrySendPollHintAsync(agentId, reason, CancellationToken.None); }
        catch (Exception exception) { logger.LogWarning(exception, "Backup poll hint delivery failed; durable polling remains authoritative."); }
    }

    private static IResult InvalidSchedule(InvalidBackupScheduleException exception) =>
        Results.BadRequest(new { error = "invalid_schedule", field = exception.Field, code = exception.Code, message = exception.Message });

    private static IResult InvalidJob(InvalidBackupJobException exception) =>
        Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code, message = "Invalid backup job field." });

    private static IResult Invalid(string message) => Results.BadRequest(new { error = "invalid_request", message });
    private static IResult VersionRequired() => Results.BadRequest(new { error = "invalid_request", field = "version", code = "version_required", message = "Send the current version from the job answer." });
    private static IResult VersionConflict() => Results.Conflict(new { error = "setting_changed" });
}

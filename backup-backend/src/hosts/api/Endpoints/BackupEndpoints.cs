using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Api.Databases;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using Microsoft.AspNetCore.Authorization;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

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
        tenant.MapPut("/backup-jobs/{jobId:guid}", UpdateJobAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>();
        tenant.MapDelete("/backup-jobs/{jobId:guid}", ArchiveJobAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync);
        tenant.MapGet("/dashboard", GetDashboardAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<DashboardResponse>();
        tenant.MapGet("/backup-jobs/{jobId:guid}", GetJobAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupJobView>();
        tenant.MapPut("/backup-jobs/{jobId:guid}/schedule", ChangeScheduleAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>();
        tenant.MapDelete("/backup-jobs/{jobId:guid}/schedule", RemoveScheduleAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>();
        tenant.MapGet("/backup-jobs/{jobId:guid}/schedule/occurrences", ListOccurrencesAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupOccurrenceView[]>();
        tenant.MapPut("/backup-jobs/{jobId:guid}/retention", ChangeRetentionAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).AddEndpointFilter(ArchivedJobConflictAsync).Produces<BackupJobView>();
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
        // Exactly one valid key: a missing, repeated or malformed header is refused before anything is read or written.
        var keys = context.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !BackupInputValidation.IsValidKey(keys[0])) return Json400("Idempotency-Key", "A single valid Idempotency-Key header is required (1-128 printable ASCII characters).");
        if (request.Configuration is null) return Invalid("Invalid backup job configuration.");
        var idempotency = BackupJobFingerprint.Compute(await fingerprintKey.GetAsync(cancellationToken), tenant.TenantId!, keys[0]!, request);
        string? minted = null;
        try
        {
            // The replay answer comes BEFORE any side effect: no credential is exchanged, nothing is audited, no schedule is touched for a repeat.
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
                    // Lost a race against an identical request: the seeded reference is the winner's own, so the credential stays.
                    return ReplayResult(created);
                default:
                    if (created.Job!.Schedule is not null) await schedules.TrySynchronizeAsync(tenant.TenantId!, created.Job.Id, cancellationToken);
                    return Results.Created($"/api/tenants/{tenant.TenantId!.Value}/backup-jobs/{created.Job.Id}", created.Job);
            }
        }
        // These are all raised before anything is committed: a credential minted for the request is dropped, never left unreferenced.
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

    /// <summary>Turns a typed login into a platform-minted reference (and drops the typed value); a reference must already belong to the job's agent.</summary>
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

    private static async Task<IResult> ListJobsAsync(bool? includeArchived, bool? enabled, ITenantContext tenant, IBackupUiStore store, TimeProvider time, CancellationToken cancellationToken) =>
        Results.Ok(await store.ListJobsAsync(tenant.TenantId!, time.GetUtcNow(), includeArchived ?? false, cancellationToken, enabled));

    /// <summary>The home page strip. The client always names its zone: a missing or unknown one is refused rather than guessed as UTC, which would hide the mistake.</summary>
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

    /// <summary>An archived job never changes again, so every route that would change one answers the same 409.</summary>
    private static async ValueTask<object?> ArchivedJobConflictAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (BackupJobArchivedException) { return Results.Conflict(new { error = "job_archived", message = "The backup job is archived and cannot be changed." }); }
    }

    /// <summary>Archiving retires a job for tenant and platform administrators; it cannot be undone, and the job's history, backup files and shares stay.</summary>
    private static async Task<IResult> ArchiveJobAsync(Guid jobId, ITenantContext tenant, BackupScheduleService schedules, IUserAccessStore users, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        if (await users.GetUserAsync(currentUser.UserId!, cancellationToken) is not { Role: UserRole.UserAdmin or UserRole.PlatformAdmin })
            return Results.Json(new { error = "forbidden", message = "Only a tenant or platform administrator can archive a backup job." }, statusCode: StatusCodes.Status403Forbidden);
        return await schedules.ArchiveAsync(tenant.TenantId!, jobId, cancellationToken, currentUser.UserId!) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> UpdateJobAsync(Guid jobId, UpdateBackupJobRequest request, HttpContext context, ITenantContext tenant,
        BackupOrchestrator service, BackupScheduleService schedules, DatabaseCredentialVault vault, AgentConnectivityQueryService agents, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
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
            if (updated.ReplacedCredentialReference is { } replaced) await vault.DeleteReplacedAsync(replaced, CancellationToken.None);
            await schedules.TrySynchronizeAsync(tenant.TenantId!, jobId, cancellationToken);
            return Results.Ok(updated.Job);
        }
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

    private static async Task<IResult> ChangeScheduleAsync(Guid jobId, BackupScheduleRequest request, ITenantContext tenant, BackupScheduleService schedules, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        try
        {
            var job = await schedules.ChangeScheduleAsync(tenant.TenantId!, jobId, request, cancellationToken, currentUser.UserId!);
            return job is null ? Results.NotFound() : Results.Ok(job);
        }
        catch (InvalidBackupScheduleException exception) { return InvalidSchedule(exception); }
        catch (ArgumentException) { return Invalid("Invalid schedule."); }
    }

    private static async Task<IResult> RemoveScheduleAsync(Guid jobId, ITenantContext tenant, BackupScheduleService schedules, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var job = await schedules.ChangeScheduleAsync(tenant.TenantId!, jobId, null, cancellationToken, currentUser.UserId!);
        return job is null ? Results.NotFound() : Results.Ok(job);
    }

    private static async Task<IResult> EnableAsync(Guid jobId, ITenantContext tenant, BackupScheduleService schedules, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var job = await schedules.SetEnabledAsync(tenant.TenantId!, jobId, true, cancellationToken, currentUser.UserId!);
        return job is null ? Results.NotFound() : Results.Ok(job);
    }

    /// <summary>Administrators only: a shorter keep period makes FUTURE backups expire sooner. Existing backups keep the expiration they were accepted with.</summary>
    private static async Task<IResult> ChangeRetentionAsync(Guid jobId, BackupRetentionPolicyRequest request, ITenantContext tenant, BackupArtifactService service, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        try
        {
            var job = await service.ChangeJobRetentionAsync(tenant.TenantId!, jobId, request, cancellationToken, currentUser.UserId!);
            return job is null ? Results.NotFound() : Results.Ok(job);
        }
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

    private static async Task<IResult> StartRunAsync(Guid jobId, HttpContext context, ITenantContext tenant, BackupOrchestrator service,
        IAgentPushDispatcher push, ILogger<BackupOrchestrator> logger, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var keys = context.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !BackupInputValidation.IsValidKey(keys[0])) return Invalid("A valid Idempotency-Key is required (1-128 printable ASCII characters).");
        var result = await service.StartRunAsync(tenant.TenantId!, jobId, keys[0]!, cancellationToken, currentUser.UserId!);
        switch (result.Outcome)
        {
            case BackupStartOutcome.NotFound:
                return Results.NotFound();
            case BackupStartOutcome.SkippedOverlap:
                // Never a silent skip: the caller learns that nothing was started and which run is in the way.
                return Results.Conflict(new { error = "overlap_skipped", message = "The job's overlap policy is Skip and another run of this job is active; no run was started.", activeRunId = result.ActiveRunId });
            case BackupStartOutcome.AdmissionDenied:
                // The reason is a stable code the caller can show: nothing was started because of the tenant's subscription or quota.
                return Results.Conflict(new { error = "admission_denied", code = result.DenialCode, message = AdmissionMessage(result.DenialCode) });
            default:
                await HintAsync(push, result.Run!.AgentId, "WorkAvailable", logger);
                return Results.Ok(BackupOrchestrator.ToView(result.Run));
        }
    }

    private static string AdmissionMessage(string? code) => code switch
    {
        BackupAdmissionDenialCodes.SubscriptionRequired => "The tenant has no active subscription; no run was started.",
        BackupAdmissionDenialCodes.QuotaSizeUnknown => "The backup size is not yet known, so space cannot be reserved safely under the hard storage quota; no run was started. Ask an administrator to establish a size estimate.",
        BackupAdmissionDenialCodes.QuotaBoundedUploadUnsupported => "The agent does not enforce the hard storage quota before uploading; update the agent. No run was started.",
        BackupAdmissionDenialCodes.StorageConnectionDisabled => "The job's storage connection is disabled; no run was started. Existing backups on it stay available.",
        BackupAdmissionDenialCodes.StorageConnectionUnavailable => "The job's storage connection does not exist for this tenant and provider; no run was started.",
        BackupAdmissionDenialCodes.MultiDestinationExecutionNotSupported => "This occurrence was recorded while multi-destination backup execution was not available; no run was started.",
        BackupAdmissionDenialCodes.AgentMultiDestinationUnsupported => "The job's agent has not reported support for multi-destination backups: it is outdated, or it has not finished connecting yet (a new agent reports within seconds of its first heartbeat). Retry shortly or update the agent. No run was started.",
        BackupAdmissionDenialCodes.AgentCentralUploadUnsupported => "The job's agent has not reported support for uploading to central storage over HTTPS; update the agent and enable central upload in its configuration. No run was started.",
        BackupAdmissionDenialCodes.AgentEngineUnsupported => "The job's agent has not reported support for the selected backup engine; no run was started.",
        BackupAdmissionDenialCodes.DestinationCombinationUnsupported => "The job's storage destinations cannot run together as configured: the same connection is used more than once, or the job's agent does not support one of the destination types or the 3-2-1 check; no run was started.",
        BackupAdmissionDenialCodes.ThreeTwoOneUnsatisfied => "The job enforces 3-2-1, but its destinations do not span at least two media classes with one off-site copy; set the media class and site of the storage connections and the job's source site, then retry. No run was started.",
        _ => "The backup does not fit in the remaining storage quota; no run was started."
    };

    private static async Task<IResult> ListRunsAsync(Guid? jobId, Guid? agentId, string? status, string? trigger,
        DateTimeOffset? from, DateTimeOffset? to, [AsParameters] ListParams list,
        ITenantContext tenant, IBackupUiStore views, CancellationToken cancellationToken)
    {
        var query = list.ToQuery();
        if (from > to) return Results.BadRequest(new { error = "invalid_request", field = "from", code = "invalid_date_range" });
        if (status is not null && status != "CancellationRequested" && !Enum.GetNames<BackupStatus>().Contains(status, StringComparer.OrdinalIgnoreCase))
            return Results.BadRequest(new { error = "invalid_request", field = "status", code = "invalid_value" });
        if (trigger is not null && trigger is not ("Manual" or "Scheduled" or "Retry"))
            return Results.BadRequest(new { error = "invalid_request", field = "trigger", code = "invalid_value" });
        return Results.Ok(await views.ListRunsAsync(tenant.TenantId!, new(query, jobId, agentId, status, from?.ToUniversalTime(), to?.ToUniversalTime(), trigger), cancellationToken));
    }

    /// <summary>The runs of one job; a job that is not this tenant's is a 404, not an empty list.</summary>
    private static async Task<IResult> ListJobRunsAsync(Guid jobId, Guid? agentId, string? status, string? trigger,
        DateTimeOffset? from, DateTimeOffset? to, [AsParameters] ListParams list,
        ITenantContext tenant, IBackupUiStore views, TimeProvider time, CancellationToken cancellationToken) =>
        await views.GetJobAsync(tenant.TenantId!, jobId, time.GetUtcNow(), cancellationToken) is null
            ? Results.NotFound()
            : await ListRunsAsync(jobId, agentId, status, trigger, from, to, list, tenant, views, cancellationToken);

    private static async Task<IResult> GetRunAsync(Guid runId, ITenantContext tenant, IBackupUiStore store, CancellationToken cancellationToken)
    {
        var run = await store.GetRunAsync(tenant.TenantId!, runId, cancellationToken);
        return run is null ? Results.NotFound() : Results.Ok(run);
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
        // Resolved only now: the scoped tenant context binds on first use, after membership is established above.
        var store = context.RequestServices.GetRequiredService<IBackupRunStore>();
        return await store.SetPauseAsync(tenantId, runId, resume, time.GetUtcNow(), cancellationToken, user.UserId) switch
        {
            BackupMutationResult.Accepted => Results.Ok(),
            BackupMutationResult.NotFound => Results.NotFound(),
            _ => Results.Conflict(new { error = "invalid_run_state" })
        };
    }

    private static async Task<IResult> CancelAsync(Guid runId, ITenantContext tenant, BackupOrchestrator service,
        IAgentPushDispatcher push, ILogger<BackupOrchestrator> logger, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var run = await service.CancelAsync(tenant.TenantId!, runId, cancellationToken, currentUser.UserId!);
        if (run is null) return Results.NotFound();
        await HintAsync(push, run.AgentId, "CancellationRequested", logger);
        return Results.Ok(BackupOrchestrator.ToView(run));
    }

    private static async Task<IResult> RetryAsync(Guid runId, ITenantContext tenant, BackupOrchestrator service,
        IAgentPushDispatcher push, ILogger<BackupOrchestrator> logger, ICurrentUser currentUser, CancellationToken cancellationToken)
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
                return Results.Ok(BackupOrchestrator.ToView(result.Run));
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

    /// <summary>Machine-readable and safe to show: names the offending field and a stable code, never the parser's own message.</summary>
    private static IResult InvalidSchedule(InvalidBackupScheduleException exception) =>
        Results.BadRequest(new { error = "invalid_schedule", field = exception.Field, code = exception.Code, message = exception.Message });

    private static IResult InvalidJob(InvalidBackupJobException exception) =>
        Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code, message = "Invalid backup job field." });

    private static IResult Invalid(string message) => Results.BadRequest(new { error = "invalid_request", message });
}

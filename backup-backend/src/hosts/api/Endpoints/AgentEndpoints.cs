using BackupPlatform.Agents;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Agents.Credentials;
using BackupPlatform.Agents.Enrollment;
using BackupPlatform.Api.Security;
using BackupPlatform.Api.Downloads;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Contracts.Downloads;
using BackupPlatform.Contracts.Protocol;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BackupPlatform.Api.Endpoints;

/// <summary>
/// Agent-facing API. Enrollment is anonymous at the HTTP layer and authorized solely by the enrollment token;
/// every other route requires the agent authentication scheme and never accepts a browser session.
/// </summary>
public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var agent = endpoints.MapGroup("/api/agent").WithMetadata(new AgentApiEndpoint());
        agent.MapPost("/enroll", EnrollAsync).AllowAnonymous().RequireRateLimiting(AgentRateLimitOptions.Policies.Enrollment);
        agent.MapPost("/certificate/enroll", EnrollCertificateAsync)
            .WithMetadata(new AllowPendingAgentCredential(), new AllowBearerBootstrap(), new RequestSizeLimitAttribute(20 * 1024))
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .RequireRateLimiting(AgentRateLimitOptions.Policies.Enrollment);
        agent.MapPost("/heartbeat", HeartbeatAsync)
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .RequireRateLimiting(AgentRateLimitOptions.Policies.Heartbeat)
            .WithMetadata(new AllowTenantCleanup(), new RequiresAgentProtocol(), new RequestSizeLimitAttribute(MaximumHeartbeatBytes));
        agent.MapPut("/capabilities", SyncCapabilitiesAsync)
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .RequireRateLimiting(AgentRateLimitOptions.Policies.Heartbeat)
            .WithMetadata(new RequiresAgentProtocol(), new RequestSizeLimitAttribute(MaximumCapabilitySyncBytes));
        agent.MapGet("/tasks", PollAsync)
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .RequireRateLimiting(AgentRateLimitOptions.Policies.Poll)
            .WithMetadata(new AllowTenantCleanup(), new RequiresAgentProtocol());
        agent.MapPost("/capacity-probes/{taskId:guid}/complete", CompleteCapacityAsync)
            .RequireAuthorization(AuthorizationPolicies.Agent).RequireRateLimiting(AgentRateLimitOptions.Policies.Poll)
            .WithMetadata(new RequiresAgentProtocol(), new RequestSizeLimitAttribute(4096));
        agent.MapPost("/file-browses/{taskId:guid}/complete", CompleteFileBrowseAsync)
            .RequireAuthorization(AuthorizationPolicies.Agent).RequireRateLimiting(AgentRateLimitOptions.Policies.Poll)
            .WithMetadata(new RequiresAgentProtocol(), new RequestSizeLimitAttribute(128 * 1024));
        agent.MapPost("/capacity-probes/{taskId:guid}/lease", AuthorizeCapacityAsync)
            .RequireAuthorization(AuthorizationPolicies.Agent).RequireRateLimiting(AgentRateLimitOptions.Policies.Poll)
            .WithMetadata(new RequiresAgentProtocol(), new RequestSizeLimitAttribute(4096));
        agent.MapGet("/me", GetIdentity).WithMetadata(new AllowBearerBootstrap()).RequireAuthorization(AuthorizationPolicies.Agent);
        agent.MapPost("/credential/rotate", BeginRotationAsync).RequireAuthorization(AuthorizationPolicies.Agent);
        agent.MapPost("/credential/confirm", ConfirmRotationAsync)
            .WithMetadata(new AllowPendingAgentCredential())
            .RequireAuthorization(AuthorizationPolicies.Agent);
        return endpoints;
    }
    public sealed record CertificateEnrollmentRequest(string SigningRequestPem);

    private static async Task<IResult> EnrollCertificateAsync(
        CertificateEnrollmentRequest request, ICurrentAgent agent, IAgentRegistryStore registry, HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var authority = context.RequestServices.GetService<AgentCertificateAuthority>();
        if (authority is null) return Error(StatusCodes.Status503ServiceUnavailable, "mtls_not_configured", null);
        try
        {
            if (request.SigningRequestPem is null) return Error(StatusCodes.Status400BadRequest, "invalid_signing_request", null);
            var pem = authority.Issue(request.SigningRequestPem, agent.Identity!);
            await registry.BindCertificateAsync(agent.Identity!.TenantId, agent.Identity.AgentId, cancellationToken);
            using (var issued = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem))
                await registry.RecordCertificateIssuedAsync(agent.Identity.TenantId, agent.Identity.AgentId, issued.SerialNumber, context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(), cancellationToken);
            return Results.Ok(new { certificatePem = pem });
        }
        catch (Exception exception) when (exception is ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_signing_request", null);
        }
    }


    private const long MaximumHeartbeatBytes = 8 * 1024;
    private const long MaximumCapabilitySyncBytes = 32 * 1024;

    private static async Task<IResult> EnrollAsync(
        AgentEnrollmentRequest request, HttpContext context, AgentEnrollmentService service, AgentSecurityOptions options,
        EnrollmentTokenThrottle tokenThrottle, CancellationToken cancellationToken)
    {
        // The token identifier is the public half of the token: limiting by it never keys on a secret.
        if (AgentSecretReference.TryParse(request.EnrollmentToken, out var tokenId, out _) && !tokenThrottle.TryAcquire(tokenId))
        {
            await AgentRateLimiting.WriteRateLimitedAsync(context, tokenThrottle.RetryAfter, cancellationToken);
            return Results.Empty;
        }
        var result = await service.EnrollAsync(request, cancellationToken);
        switch (result.Status)
        {
            case AgentEnrollmentStatus.Enrolled:
                var enrolled = result.Enrolled!;
                return Results.Json(new AgentEnrollmentResponse
                {
                    AgentId = enrolled.AgentId.Value,
                    Credential = ToWire(enrolled.Credential, null),
                    Protocol = ToWire(options.Protocol)
                }, statusCode: StatusCodes.Status201Created);
            case AgentEnrollmentStatus.InvalidRequest:
                return Error(StatusCodes.Status400BadRequest, "invalid_request", $"Invalid field: {result.InvalidField}.");
            case AgentEnrollmentStatus.ProtocolIncompatible:
                return Results.Json(new AgentApiError
                {
                    Error = "protocol_incompatible",
                    Message = "The agent protocol version is not supported by this backend.",
                    SupportedProtocol = ToWire(result.ServerProtocol!)
                }, statusCode: StatusCodes.Status400BadRequest);
            case AgentEnrollmentStatus.EnrollmentDisabled:
                return Error(StatusCodes.Status403Forbidden, "enrollment_disabled", null);
            case AgentEnrollmentStatus.InstallationConflict:
                return Error(StatusCodes.Status409Conflict, "installation_already_enrolled", null);
            case AgentEnrollmentStatus.TokenExpired:
                return Error(StatusCodes.Status401Unauthorized, "enrollment_token_expired", "The enrollment token has expired. Ask a tenant administrator for a new token.");
            case AgentEnrollmentStatus.TokenConsumed:
                return Error(StatusCodes.Status401Unauthorized, "enrollment_token_consumed", "The enrollment token has already been used. Ask a tenant administrator for a new token.");
            default:
                return Error(StatusCodes.Status401Unauthorized, "invalid_enrollment_token", null);
        }
    }

    private static async Task<IResult> HeartbeatAsync(
        AgentHeartbeatRequest request, HttpContext context, ICurrentAgent currentAgent, AgentConnectivityService service,
        AgentCapabilityService capabilities, BackupPlatform.Application.Discovery.DiscoveryService discovery, ILogger<AgentConnectivityService> logger,
        AgentConnectivityOptions options, AgentSecurityOptions security, CancellationToken cancellationToken)
    {
        var protocol = context.Features.Get<AgentProtocolFeature>()!.Version;
        var result = await service.RecordHeartbeatAsync(currentAgent.Identity!, protocol, request, cancellationToken);
        if (result.Status != HeartbeatStatus.Recorded)
        {
            return Error(StatusCodes.Status400BadRequest, AgentErrorCodes.InvalidRequest, $"Invalid field: {result.InvalidField}.");
        }
        var syncRequested = await capabilities.IsSyncRequestedAsync(currentAgent.Identity!, request.CapabilityRevision, cancellationToken);
        string? scanReason = null;
        try { scanReason = await discovery.GetScanReasonAsync(currentAgent.Identity!, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Discovery is optional work: its failure must never fail the heartbeat that keeps backups and restores scheduled.
            logger.LogWarning("Discovery scan state unavailable: Agent={AgentId} Code=discovery_state_failed Type={ExceptionType}.",
                currentAgent.Identity!.AgentId.Value, exception.GetType().Name);
        }
        return Results.Ok(new AgentHeartbeatResponse
        {
            ServerTime = result.ServerTime,
            HeartbeatIntervalSeconds = (int)options.HeartbeatInterval.TotalSeconds,
            OfflineTimeoutSeconds = (int)options.OfflineTimeout.TotalSeconds,
            Protocol = AgentProtocolMiddleware.ToWire(security.Protocol),
            CapabilitySyncRequested = syncRequested,
            DiscoveryScanReason = scanReason
        });
    }

    private static async Task<IResult> SyncCapabilitiesAsync(
        AgentCapabilitySyncRequest request, ICurrentAgent currentAgent, AgentCapabilityService service, CancellationToken cancellationToken)
    {
        var result = await service.SyncAsync(currentAgent.Identity!, request, cancellationToken);
        return result.Status switch
        {
            CapabilitySyncStatus.Synced => Results.Ok(new AgentCapabilitySyncResponse { Revision = result.Revision!, Changed = result.Changed }),
            CapabilitySyncStatus.InvalidRequest => Error(StatusCodes.Status400BadRequest, AgentErrorCodes.InvalidRequest, $"Invalid field: {result.InvalidField}."),
            _ => Error(StatusCodes.Status401Unauthorized, "unauthorized", null)
        };
    }

    private static async Task<IResult> PollAsync(
        string? cursor, ICurrentAgent currentAgent, AgentConnectivityService service, BackupOrchestrator backups,
        AgentReplicaDeletionService deletions, ReplicaRepairService repairs, RestoreService restores, AgentDownloadSource downloads, ILogger<AgentDownloadSource> logger,
        BackupPlatform.Api.Backups.AgentCapacityProbeService capacity, BackupPlatform.Api.Backups.FileBrowseStore browses, HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var poll = await service.PollAsync(currentAgent.Identity!, cursor, cancellationToken);
        if (poll is null)
        {
            return Error(StatusCodes.Status400BadRequest, AgentErrorCodes.InvalidRequest, "Invalid field: cursor.");
        }
        var deletion = await deletions.ClaimAsync(currentAgent.Identity!, cancellationToken);
        if (currentAgent.Identity is not null && httpContext.Items.ContainsKey(typeof(AllowTenantCleanup)))
        {
            return Results.Ok(new AgentPollResponse
            {
                Cursor = poll.Cursor,
                Tasks = deletion is null ? [] : [new AgentTaskEnvelope { Id = deletion.ReplicaId.ToString(), Type = "delete-replica", DeleteReplica = deletion }],
                NextPollAfterSeconds = (int)poll.NextPollAfter.TotalSeconds
            });
        }
        var repair = await repairs.ClaimForAgentAsync(currentAgent.Identity!, cancellationToken);
        // A restore is explicit user work on a target and never runs beside a backup of the same agent: it is claimed first, and when one was claimed the backup claim is
        // skipped (the store would refuse it anyway while the restore holds the agent).
        var restore = await restores.ClaimAsync(currentAgent.Identity!, cancellationToken);
        var backup = restore is null ? await backups.ClaimAsync(currentAgent.Identity!, cancellationToken) : null;
        // Housekeeping only when nothing else was claimed: the store also refuses it while the agent holds a live restore or backup attempt.
        var cleanup = restore is null && backup is null ? await restores.ClaimCleanupAsync(currentAgent.Identity!, cancellationToken) : null;
        DownloadTaskSnapshot? download;
        try { download = await downloads.ClaimAsync(currentAgent.Identity!, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Agent download claim refused: Agent={AgentId} Code=download_claim_failed Type={ExceptionType}.",
                currentAgent.Identity!.AgentId.Value, exception.GetType().Name);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        var tasks = new List<AgentTaskEnvelope>(3);
        if (deletion is not null) tasks.Add(new AgentTaskEnvelope { Id = deletion.ReplicaId.ToString(), Type = "delete-replica", DeleteReplica = deletion });
        if (repair is not null) tasks.Add(new AgentTaskEnvelope { Id = repair.OperationId.ToString(), Type = BackupPlatform.Contracts.Backups.ReplicaLifecycleProtocol.RepairTaskType, ReplicaRepair = repair });
        if (restore is not null)
        {
            var taskType = restore.Purpose switch
            {
                "Precheck" => RestoreTaskTypes.DatabaseRestorePrecheck,
                "Discovery" => RestoreTaskTypes.DatabaseRestoreDiscovery,
                "Verification" => RestoreTaskTypes.DatabaseRestoreVerification,
                _ => RestoreTaskTypes.DatabaseRestore
            };
            tasks.Add(new AgentTaskEnvelope { Id = restore.AttemptId.ToString(), Type = taskType, Restore = restore });
        }
        if (cleanup is not null) tasks.Add(new AgentTaskEnvelope { Id = cleanup.LeaseToken.ToString(), Type = RestoreTaskTypes.DatabaseRestoreCleanup, RestoreCleanup = cleanup });
        if (backup is not null) tasks.Add(new AgentTaskEnvelope { Id = backup.AttemptId.ToString(), Type = "database-backup", Backup = backup });
        if (download is not null) tasks.Add(new AgentTaskEnvelope { Id = download.SessionId.ToString(), Type = DownloadTaskTypes.BackupDownload, Download = download });
        var capacityTask = await capacity.ClaimAsync(currentAgent.Identity!, cancellationToken);
        if (capacityTask is not null) tasks.Add(new AgentTaskEnvelope { Id = capacityTask.TaskId.ToString(), Type = BackupPlatform.Contracts.Storage.CapacityProbeProtocol.TaskType, CapacityProbe = capacityTask });
        var browseTask = browses.Claim(currentAgent.Identity!.TenantId.Value, currentAgent.Identity.AgentId.Value);
        if (browseTask is not null) tasks.Add(new AgentTaskEnvelope { Id = browseTask.TaskId.ToString(), Type = BackupPlatform.Contracts.Files.FileBrowseProtocol.TaskType, FileBrowse = browseTask });
        return Results.Ok(new AgentPollResponse
        {
            Cursor = poll.Cursor,
            Tasks = tasks,
            NextPollAfterSeconds = browseTask is not null ? 1 : (int)poll.NextPollAfter.TotalSeconds
        });
    }

    private static async Task<IResult> CompleteCapacityAsync(Guid taskId, BackupPlatform.Contracts.Storage.CapacityProbeCompletionRequest request,
        ICurrentAgent currentAgent, BackupPlatform.Storage.IStorageCapacityTaskQueue queue, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await queue.CompleteAsync(currentAgent.Identity!, taskId, request, time.GetUtcNow(), cancellationToken);
        return result switch
        {
            BackupMutationResult.Accepted => Results.Ok(),
            BackupMutationResult.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> AuthorizeCapacityAsync(Guid taskId, BackupPlatform.Contracts.Storage.CapacityProbeCompletionRequest request,
        ICurrentAgent currentAgent, BackupPlatform.Storage.IStorageCapacityTaskQueue queue, TimeProvider time, CancellationToken cancellationToken) =>
        await queue.IsLiveAsync(currentAgent.Identity!, taskId, request.LeaseToken, time.GetUtcNow(), cancellationToken) ? Results.Ok() : Results.Conflict();

    private static Task<IResult> CompleteFileBrowseAsync(Guid taskId, BackupPlatform.Contracts.Files.FileBrowseCompletion? completion,
        ICurrentAgent currentAgent, BackupPlatform.Api.Backups.FileBrowseStore browses, CancellationToken cancellationToken)
    {
        if (completion is null) return Task.FromResult(Results.BadRequest());
        var accepted = browses.Complete(currentAgent.Identity!.TenantId.Value, currentAgent.Identity.AgentId.Value, taskId, completion);
        return Task.FromResult<IResult>(accepted ? Results.Ok() : Results.NotFound());
    }

    private static IResult GetIdentity(ICurrentAgent currentAgent)
    {
        var identity = currentAgent.Identity!;
        return Results.Ok(new AgentIdentityResponse
        {
            AgentId = identity.AgentId.Value,
            TenantId = identity.TenantId.Value,
            CredentialId = identity.CredentialId,
            CredentialGeneration = identity.CredentialGeneration
        });
    }

    private static async Task<IResult> BeginRotationAsync(ICurrentAgent currentAgent, AgentCredentialService service, CancellationToken cancellationToken)
    {
        var result = await service.BeginRotationAsync(currentAgent.Identity!, cancellationToken);
        return result.Status switch
        {
            BeginRotationStatus.Started => Results.Json(
                ToWire(result.Started!.Pending, result.Started.Pending.Credential.ExpiresAt), statusCode: StatusCodes.Status201Created),
            BeginRotationStatus.AgentNotActive => Error(StatusCodes.Status403Forbidden, "agent_not_active", null),
            _ => Error(StatusCodes.Status401Unauthorized, "unauthorized", null)
        };
    }

    private static async Task<IResult> ConfirmRotationAsync(ICurrentAgent currentAgent, AgentCredentialService service, CancellationToken cancellationToken)
    {
        var result = await service.ConfirmRotationAsync(currentAgent.Identity!, cancellationToken);
        return result.Status switch
        {
            ConfirmRotationStatus.Confirmed => Results.Ok(new AgentRotationConfirmationResponse { CredentialGeneration = result.CredentialGeneration }),
            ConfirmRotationStatus.AlreadyConfirmed => Results.Ok(new AgentRotationConfirmationResponse
            {
                CredentialGeneration = result.CredentialGeneration,
                AlreadyConfirmed = true
            }),
            ConfirmRotationStatus.PendingRotationExists => Error(StatusCodes.Status409Conflict, "pending_rotation_exists",
                "A pending credential exists; confirm with the pending credential, or begin a new rotation."),
            ConfirmRotationStatus.AgentNotActive => Error(StatusCodes.Status403Forbidden, "agent_not_active", null),
            _ => Error(StatusCodes.Status401Unauthorized, "unauthorized", null)
        };
    }

    private static IssuedAgentCredential ToWire(NewAgentCredential issued, DateTimeOffset? expiresAt) => new()
    {
        CredentialId = issued.Credential.Id,
        Secret = issued.Secret,
        Generation = issued.Credential.Generation,
        IssuedAt = issued.Credential.IssuedAt,
        ExpiresAt = expiresAt
    };

    private static AgentServerProtocol ToWire(ProtocolNegotiationContract protocol) => new()
    {
        Current = protocol.Version.ToString(),
        MinimumSupported = protocol.SupportedVersions.Minimum.ToString(),
        MaximumSupported = protocol.SupportedVersions.Maximum.ToString()
    };

    private static IResult Error(int status, string error, string? message) =>
        Results.Json(new AgentApiError { Error = error, Message = message }, statusCode: status);
}

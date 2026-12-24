using System.Text.Json;
using System.Text.Json.Serialization;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Agents.Platform;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Tenancy;

namespace BackupPlatform.Api.Endpoints;

public sealed class PlatformTenantRequest
{
    public string? Name { get; init; }
}

public sealed class TenantDeletionRequest
{
    public string? Confirmation { get; init; }
}

public sealed class PlatformUserRequest
{
    public string? Username { get; init; }
    public string? Email { get; init; }
    public string? DisplayName { get; init; }
    public string? Password { get; init; }
    public string? Role { get; init; }
    public Guid[]? TenantIds { get; init; }
}

public sealed class PlatformMembershipRequest
{
    public Guid UserId { get; init; }
}

public sealed record AgentCountsResponse(int Total, int Online, int Offline, int Unknown, int Disabled, int Revoked);

public sealed record PlatformSummaryResponse(long Tenants, long Users, AgentCountsResponse Agents, long EnabledBackupJobs, long FailedRunsLast24Hours);

public sealed record PlatformTenantResponse(Guid TenantId, string Name, int MemberCount, int AgentCount, bool EnrollmentEnabled, Guid? PlanId, string? PlanName);

public sealed record PlatformTenantEnrollmentResponse(bool Enabled, DateTimeOffset? ChangedAt);

public sealed record PlatformTenantDetailResponse(
    Guid TenantId, string Name, int MemberCount, int EnabledBackupJobs, AgentCountsResponse Agents, PlatformTenantEnrollmentResponse Enrollment);

public sealed record TenantDeletionRequestedResponse(bool Requested);

public sealed record TenantDeletionCompletedResponse(bool Completed);

public sealed record PlatformMembershipResponse(Guid UserId, string DisplayName, string? LoginIdentifier);

public sealed record PlatformUserResponse(
    Guid UserId, string DisplayName, string? Username, string? Email, [property: JsonConverter(typeof(JsonStringEnumConverter<UserRole>))] UserRole Role,
    int MembershipCount, bool IsDisabled, bool IsManuallyDisabled, bool IsNoMembershipDisabled, string? ManualDisableReason, DateTimeOffset? DeletionRequestedAt);

public sealed record PlatformAgentResponse(
    Guid TenantId, string TenantName, Guid AgentId, string? HostName, string Status,
    [property: JsonConverter(typeof(AgentConnectivityJsonConverter))] AgentConnectivityState Connectivity, string OperationalStatus,
    string Platform, string? OsDescription, string? AgentVersion, string? ProtocolVersion, int CapabilityCount, string? CapabilityRevision,
    DateTimeOffset? CapabilitiesReportedAt, DateTimeOffset? LastSeenAt, DateTimeOffset? EnrolledAt);

public sealed record PlatformAgentDetailResponse(
    Guid TenantId, string TenantName, Guid AgentId, string? HostName, string Status,
    [property: JsonConverter(typeof(AgentConnectivityJsonConverter))] AgentConnectivityState Connectivity, string OperationalStatus,
    string Platform, string? OsDescription, string? AgentVersion, string? ProtocolVersion, int CapabilityCount, string? CapabilityRevision,
    DateTimeOffset? CapabilitiesReportedAt, DateTimeOffset? LastSeenAt, DateTimeOffset? EnrolledAt,
    DateTimeOffset? LastHeartbeatAt, DateTimeOffset? LastConnectedAt, string? RuntimeVersion, IReadOnlyList<AgentCapabilityResponse> Capabilities);

public sealed record PlatformAuditEntryResponse(
    Guid Id, DateTimeOffset At, Guid ActorUserId, string? ActorDisplayName, [property: JsonConverter(typeof(JsonStringEnumConverter<AuditActorKind>))] AuditActorKind ActorKind,
    string Action, Guid? TenantId, string? TenantName, string TargetType, string TargetId, JsonElement Details);

public static class PlatformEndpoints
{
    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var platform = endpoints.MapGroup("/api/platform").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("/summary", GetSummaryAsync).Produces<PlatformSummaryResponse>();
        platform.MapGet("/tenants", ListTenantsAsync).WithListQuery().Produces<PagedResult<PlatformTenantResponse>>();
        platform.MapPost("/tenants", CreateTenantAsync).Produces<PlatformTenantResponse>(StatusCodes.Status201Created);
        platform.MapGet("/tenants/{tenantId:guid}", GetTenantAsync).Produces<PlatformTenantDetailResponse>();
        platform.MapPut("/tenants/{tenantId:guid}", RenameTenantAsync).Produces<PlatformTenantResponse>();
        platform.MapPost("/tenants/{tenantId:guid}/deletion", RequestTenantDeletionAsync).Produces<TenantDeletionRequestedResponse>(StatusCodes.Status202Accepted);
        platform.MapGet("/tenants/{tenantId:guid}/deletion", GetTenantDeletionAsync).Produces<TenantDeletionStatus>().Produces(StatusCodes.Status204NoContent);
        platform.MapGet("/tenants/{tenantId:guid}/deletion/replicas", ListTenantDeletionReplicasAsync).WithListQuery().Produces<PagedResult<TenantDeletionReplica>>();
        platform.MapPost("/tenants/{tenantId:guid}/deletion/retry-stopped", RetryStoppedTenantDeletionAsync).Produces<TenantDeletionRetry>();
        platform.MapPost("/tenants/{tenantId:guid}/deletion/replicas/{replicaId:guid}/retry-delete", RetryTenantDeletionReplicaAsync).Produces(StatusCodes.Status204NoContent);
        platform.MapPost("/tenants/{tenantId:guid}/deletion/force-finish", ForceFinishTenantDeletionAsync).Produces<TenantDeletionCompletedResponse>();
        platform.MapPost("/tenants/{tenantId:guid}/deletion/complete", CompleteTenantDeletionAsync).Produces<TenantDeletionCompletedResponse>();
        platform.MapGet("/tenants/{tenantId:guid}/memberships", ListMembershipsAsync).WithListQuery().Produces<PagedResult<PlatformMembershipResponse>>();
        platform.MapPost("/tenants/{tenantId:guid}/memberships", AddMembershipAsync).Produces<PlatformMembershipResponse>(StatusCodes.Status201Created);
        platform.MapDelete("/tenants/{tenantId:guid}/memberships/{userId:guid}", RemoveMembershipAsync);
        platform.MapGet("/agents", ListAgentsAsync).WithListQuery().Produces<PagedResult<PlatformAgentResponse>>();
        platform.MapGet("/tenants/{tenantId:guid}/agents/{agentId:guid}", GetAgentAsync).Produces<PlatformAgentDetailResponse>();
        platform.MapGet("/users", ListUsersAsync).WithListQuery().Produces<PagedResult<PlatformUserResponse>>();
        platform.MapPost("/users", CreateUserAsync).Produces<PlatformUserResponse>(StatusCodes.Status201Created);
        platform.MapPut("/users/{userId:guid}", UpdateUserAsync).Produces<PlatformUserResponse>();
        platform.MapPost("/users/{userId:guid}/disable", DisableUserAsync).Produces<PlatformUserResponse>();
        platform.MapPost("/users/{userId:guid}/enable", EnableUserAsync).Produces<PlatformUserResponse>();
        platform.MapPost("/users/{userId:guid}/temporary-password", AssignTemporaryPasswordAsync).Produces<PlatformUserResponse>();
        platform.MapPost("/users/{userId:guid}/deletion/cancel", CancelUserDeletionAsync);
        platform.MapGet("/audit", ListAuditAsync).WithListQuery().Produces<PagedResult<PlatformAuditEntryResponse>>();
        return endpoints;
    }

    private static async Task<IResult> GetSummaryAsync(
        IPlatformAdministrationStore store, PlatformAgentQueryService agents, TimeProvider time, CancellationToken cancellationToken)
    {
        var counts = await store.GetCountsAsync(time.GetUtcNow(), cancellationToken);
        var summary = await agents.SummarizeAsync(null, cancellationToken);
        return Results.Ok(new PlatformSummaryResponse(counts.Tenants, counts.Users, ToResponse(summary), counts.EnabledBackupJobs, counts.FailedRunsLast24Hours));
    }

    private static async Task<IResult> ListTenantsAsync(
        [AsParameters] ListParams list, Guid? planId, bool? unassigned, bool? enrollmentEnabled, string? tenantIds,
        IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        if (planId is not null && unassigned == true)
        {
            return Results.BadRequest(new { error = "invalid_request", field = "planId", code = "invalid_value" });
        }
        IReadOnlyList<TenantId>? ids = null;
        if (tenantIds is not null)
        {
            var parts = tenantIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length is 0 or > 20 || parts.Any(part => !Guid.TryParse(part, out var id) || id == Guid.Empty))
            {
                return Results.BadRequest(new { error = "invalid_request", field = "tenantIds", code = "invalid_value" });
            }
            ids = parts.Select(part => new TenantId(Guid.Parse(part))).Distinct().ToList();
        }
        var filter = new PlatformTenantFilter(planId, unassigned, enrollmentEnabled, ids);
        return Results.Ok(Page(await store.ListTenantsAsync(list.ToQuery(), filter, cancellationToken), ToResponse));
    }

    private static async Task<IResult> CreateTenantAsync(
        PlatformTenantRequest? request, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        try
        {
            var change = await service.CreateTenantAsync(request?.Name, currentUser.UserId!, cancellationToken);
            return change.Outcome switch
            {
                PlatformChangeOutcome.TenantNameTaken => Results.Conflict(new { error = "tenant_name_taken" }),
                PlatformChangeOutcome.StorageAreaUnavailable => Results.Conflict(new { error = "storage_area_unavailable" }),
                PlatformChangeOutcome.AreaDisabled => Results.Conflict(new { error = "area_disabled" }),
                _ => Results.Json(ToResponse(change.Value!), statusCode: StatusCodes.Status201Created)
            };
        }
        catch (InvalidPlatformRequestException exception)
        {
            return Invalid(exception);
        }
    }

    private static async Task<IResult> RequestTenantDeletionAsync(Guid tenantId, TenantDeletionRequest? request, ICurrentUser user,
        IPlatformAdministrationStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        var outcome = await store.RequestTenantDeletionAsync(new TenantId(tenantId), request?.Confirmation, user.UserId!, time.GetUtcNow(), cancellationToken);
        return outcome switch
        {
            PlatformChangeOutcome.TenantNotFound => TenantNotFound(),
            PlatformChangeOutcome.ConfirmationMismatch => Results.BadRequest(new { error = "confirmation_mismatch" }),
            _ => Results.Json(new TenantDeletionRequestedResponse(true), statusCode: StatusCodes.Status202Accepted)
        };
    }

    private static async Task<IResult> GetTenantDeletionAsync(Guid tenantId, IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        var result = await store.GetTenantDeletionAsync(new TenantId(tenantId), cancellationToken);
        if (result is not null) return Results.Ok(result);
        return await store.GetTenantAsync(new TenantId(tenantId), cancellationToken) is null ? Results.NotFound() : Results.NoContent();
    }

    private static async Task<IResult> CompleteTenantDeletionAsync(Guid tenantId, TenantDeletionRequest? request, ICurrentUser user,
        ITenantPurgeService purge, TimeProvider time, CancellationToken cancellationToken) =>
        PurgeResult(await purge.CompleteAsync(new TenantId(tenantId), request?.Confirmation, false, user.UserId!, time.GetUtcNow(), cancellationToken));

    private static IResult PurgeResult(TenantPurgeOutcome outcome) => outcome switch
    {
        TenantPurgeOutcome.TenantNotFound => TenantNotFound(),
        TenantPurgeOutcome.ConfirmationMismatch => Results.BadRequest(new { error = "confirmation_mismatch" }),
        TenantPurgeOutcome.NotDeleting => Results.Conflict(new { error = "deletion_not_requested" }),
        TenantPurgeOutcome.ReplicasPending => Results.Conflict(new { error = "replicas_pending" }),
        TenantPurgeOutcome.SecretsUnverifiable => Results.Conflict(new { error = "secrets_unverifiable" }),
        _ => Results.Ok(new TenantDeletionCompletedResponse(true))
    };

    private static async Task<IResult> ListTenantDeletionReplicasAsync(Guid tenantId, string? state, [AsParameters] ListParams list,
        IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        if (state is not null && state is not (TenantDeletionReplicaStates.Stopped or TenantDeletionReplicaStates.Waiting or TenantDeletionReplicaStates.Unverified))
            return Results.BadRequest(new { error = "invalid_state" });
        var page = await store.ListTenantDeletionReplicasAsync(new TenantId(tenantId), list.ToQuery(), state, cancellationToken);
        return page.Outcome switch
        {
            PlatformChangeOutcome.TenantNotFound => TenantNotFound(),
            PlatformChangeOutcome.DeletionNotReady => Results.Conflict(new { error = "deletion_not_requested" }),
            _ => Results.Ok(page.Value)
        };
    }

    private static async Task<IResult> RetryStoppedTenantDeletionAsync(Guid tenantId, ICurrentUser user, IPlatformAdministrationStore store,
        TimeProvider time, CancellationToken cancellationToken)
    {
        var change = await store.RetryStoppedTenantDeletionAsync(new TenantId(tenantId), user.UserId!, time.GetUtcNow(), cancellationToken);
        return change.Outcome switch
        {
            PlatformChangeOutcome.TenantNotFound => TenantNotFound(),
            PlatformChangeOutcome.DeletionNotReady => Results.Conflict(new { error = "deletion_not_requested" }),
            _ => Results.Ok(change.Value)
        };
    }

    private static async Task<IResult> RetryTenantDeletionReplicaAsync(Guid tenantId, Guid replicaId, ICurrentUser user,
        IPlatformAdministrationStore store, TimeProvider time, CancellationToken cancellationToken) =>
        await store.RetryTenantDeletionReplicaAsync(new TenantId(tenantId), replicaId, user.UserId!, time.GetUtcNow(), cancellationToken) switch
        {
            PlatformChangeOutcome.TenantNotFound => TenantNotFound(),
            PlatformChangeOutcome.DeletionNotReady => Results.Conflict(new { error = "deletion_not_requested" }),
            PlatformChangeOutcome.ReplicaNotFound => Results.NotFound(new { error = "replica_not_found" }),
            PlatformChangeOutcome.ReplicaNotRetryable => Results.Conflict(new { error = "not_retryable" }),
            _ => Results.NoContent()
        };

    private static async Task<IResult> ForceFinishTenantDeletionAsync(Guid tenantId, TenantDeletionRequest? request, ICurrentUser user,
        IPlatformAdministrationStore store, ITenantPurgeService purge, TimeProvider time, CancellationToken cancellationToken)
    {
        var id = new TenantId(tenantId);
        var result = await store.ForceFinishTenantDeletionAsync(id, request?.Confirmation, user.UserId!, time.GetUtcNow(), cancellationToken);
        return result switch
        {
            PlatformChangeOutcome.TenantNotFound => TenantNotFound(),
            PlatformChangeOutcome.ConfirmationMismatch => Results.BadRequest(new { error = "confirmation_mismatch" }),
            PlatformChangeOutcome.DeletionNotReady => Results.Conflict(new { error = "deletion_not_ready" }),
            _ => PurgeResult(await purge.CompleteAsync(id, request?.Confirmation, true, user.UserId!, time.GetUtcNow(), cancellationToken))
        };
    }

    private static async Task<IResult> GetTenantAsync(
        Guid tenantId, IPlatformAdministrationStore store, PlatformAgentQueryService agents, CancellationToken cancellationToken)
    {
        var id = new TenantId(tenantId);
        var tenant = await store.GetTenantAsync(id, cancellationToken);
        if (tenant is null)
        {
            return TenantNotFound();
        }
        var summary = await agents.SummarizeAsync(id, cancellationToken);
        return Results.Ok(new PlatformTenantDetailResponse(
            tenant.TenantId.Value, tenant.Name, tenant.MemberCount, tenant.EnabledBackupJobs, ToResponse(summary),
            new PlatformTenantEnrollmentResponse(tenant.EnrollmentEnabled, tenant.EnrollmentChangedAt)));
    }

    private static async Task<IResult> RenameTenantAsync(
        Guid tenantId, PlatformTenantRequest? request, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        try
        {
            var change = await service.RenameTenantAsync(new TenantId(tenantId), request?.Name, currentUser.UserId!, cancellationToken);
            return change.Outcome switch
            {
                PlatformChangeOutcome.TenantNotFound => TenantNotFound(),
                PlatformChangeOutcome.TenantNameTaken => Results.Conflict(new { error = "tenant_name_taken" }),
                _ => Results.Ok(ToResponse(change.Value!))
            };
        }
        catch (InvalidPlatformRequestException exception)
        {
            return Invalid(exception);
        }
    }

    private static async Task<IResult> ListMembershipsAsync(
        Guid tenantId, [AsParameters] ListParams list, IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        var result = await store.ListMembershipsAsync(new TenantId(tenantId), list.ToQuery(), cancellationToken);
        return result is null ? TenantNotFound() : Results.Ok(Page(result, ToResponse));
    }

    private static async Task<IResult> AddMembershipAsync(
        Guid tenantId, PlatformMembershipRequest? request, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        if (request is null || request.UserId == Guid.Empty)
        {
            return Invalid(new InvalidPlatformRequestException("userId", "required"));
        }
        var change = await service.AddMembershipAsync(new TenantId(tenantId), new UserId(request.UserId), currentUser.UserId!, cancellationToken);
        return change.Outcome switch
        {
            PlatformChangeOutcome.TenantNotFound => TenantNotFound(),
            PlatformChangeOutcome.UserNotFound => Results.NotFound(new { error = "user_not_found" }),
            PlatformChangeOutcome.AlreadyMember => Results.Conflict(new { error = "already_member" }),
            PlatformChangeOutcome.MemberOfAnotherTenant => Results.Conflict(new { error = "member_of_another_tenant" }),
            PlatformChangeOutcome.PlatformAdminCannotBeMember => Results.BadRequest(new { error = "platform_admin_membership_not_allowed" }),
            _ => Results.Json(ToResponse(change.Value!), statusCode: StatusCodes.Status201Created)
        };
    }

    private static async Task<IResult> RemoveMembershipAsync(
        Guid tenantId, Guid userId, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        var change = await service.RemoveMembershipAsync(new TenantId(tenantId), new UserId(userId), currentUser.UserId!, cancellationToken);
        return change.Outcome == PlatformChangeOutcome.MembershipNotFound ? MembershipNotFound() : Results.NoContent();
    }

    private static async Task<IResult> ListUsersAsync(
        UserRole? role, bool? disabled, [AsParameters] ListParams list, IPlatformAdministrationStore store, CancellationToken cancellationToken) =>
        Results.Ok(Page(await store.ListUsersAsync(list.ToQuery(), role, disabled, cancellationToken), ToResponse));

    private static async Task<IResult> CreateUserAsync(
        PlatformUserRequest? request, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        try
        {
            var change = await service.CreateUserAsync(request?.Username, request?.Email, request?.DisplayName, request?.Password, request?.Role, request?.TenantIds, currentUser.UserId!, cancellationToken);
            return UserChange(change, true);
        }
        catch (InvalidPlatformRequestException exception)
        {
            return Invalid(exception);
        }
    }

    private static async Task<IResult> UpdateUserAsync(
        Guid userId, PlatformUserRequest? request, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty) return Results.NotFound(new { error = "user_not_found" });
        try
        {
            var change = await service.UpdateUserAsync(new UserId(userId), request?.Username, request?.Email, request?.DisplayName, request?.Role, currentUser.UserId!, cancellationToken);
            return UserChange(change, false);
        }
        catch (InvalidPlatformRequestException exception)
        {
            return Invalid(exception);
        }
    }

    private static async Task<IResult> DisableUserAsync(
        Guid userId, DisableUserRequest? request, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty) return Results.NotFound(new { error = "user_not_found" });
        try
        {
            var change = await service.DisableUserAsync(new UserId(userId), request?.Reason, currentUser.UserId!, cancellationToken);
            return UserChange(change, false);
        }
        catch (InvalidPlatformRequestException exception)
        {
            return Invalid(exception);
        }
    }

    private static async Task<IResult> EnableUserAsync(
        Guid userId, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty) return Results.NotFound(new { error = "user_not_found" });
        try
        {
            var change = await service.EnableUserAsync(new UserId(userId), currentUser.UserId!, cancellationToken);
            return UserChange(change, false);
        }
        catch (InvalidPlatformRequestException exception)
        {
            return Invalid(exception);
        }
    }

    private static async Task<IResult> CancelUserDeletionAsync(
        Guid userId, ICurrentUser currentUser, IIdentityStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty) return Results.NotFound(new { error = "user_not_found" });
        var cancelled = await store.CancelAccountDeletionAsync(new UserId(userId), currentUser.UserId!, time.GetUtcNow(), cancellationToken);
        return cancelled ? Results.NoContent() : Results.NotFound(new { error = "deletion_not_requested" });
    }

    private static async Task<IResult> AssignTemporaryPasswordAsync(
        Guid userId, TemporaryPasswordRequest? request, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty) return Results.NotFound(new { error = "user_not_found" });
        try
        {
            var change = await service.AssignTemporaryPasswordAsync(new UserId(userId), request?.TemporaryPassword, currentUser.UserId!, cancellationToken);
            return UserChange(change, false);
        }
        catch (InvalidPlatformRequestException exception)
        {
            return Invalid(exception);
        }
    }

    public sealed record DisableUserRequest(string? Reason);
    public sealed record TemporaryPasswordRequest(string? TemporaryPassword);
    private static IResult UserChange(PlatformChange<PlatformUserItem> change, bool created) => change.Outcome switch
    {
        PlatformChangeOutcome.LoginTaken => Results.Conflict(new { error = "identity_taken" }),
        PlatformChangeOutcome.TenantNotFound => TenantNotFound(),
        PlatformChangeOutcome.UserNotFound => Results.NotFound(new { error = "user_not_found" }),
        PlatformChangeOutcome.PlatformAdminCannotBeMember => Results.BadRequest(new { error = "platform_admin_membership_not_allowed" }),
        PlatformChangeOutcome.UserAdminMembershipRequired => Results.BadRequest(new { error = "user_admin_membership_required" }),
        PlatformChangeOutcome.LastPlatformAdmin => Results.Conflict(new { error = "last_platform_admin", message = "Cannot disable the last active PlatformAdmin." }),
        _ => Results.Json(ToResponse(change.Value!), statusCode: created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
    };

    private static async Task<IResult> ListAgentsAsync(
        Guid? tenantId, string? connectivity, string? status, [AsParameters] ListParams list,
        PlatformAgentQueryService agents, CancellationToken cancellationToken)
    {
        var connectivityFilter = AgentConnectivityFilter.All;
        if (!string.IsNullOrEmpty(connectivity)
            && !(Enum.TryParse(connectivity, ignoreCase: true, out connectivityFilter) && connectivityFilter != AgentConnectivityFilter.All && Enum.IsDefined(connectivityFilter)))
        {
            return Invalid(new InvalidPlatformRequestException("connectivity", "invalid_value"));
        }
        AgentStatus? statusFilter = null;
        if (!string.IsNullOrEmpty(status))
        {
            if (!Enum.TryParse<AgentStatus>(status, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed) || status.All(char.IsDigit))
            {
                return Invalid(new InvalidPlatformRequestException("status", "invalid_value"));
            }
            statusFilter = parsed;
        }
        var filter = new PlatformAgentFilter(tenantId is null ? null : new TenantId(tenantId.Value), connectivityFilter, statusFilter);
        var result = await agents.ListAsync(filter, list.ToQuery(), cancellationToken);
        return Results.Ok(Page(result, view => ToResponse(view.Agent.Agent.TenantId.Value, view.TenantName, view.Agent, view.CapabilityCount, view.CapabilityRevision, view.CapabilitiesReportedAt)));
    }

    private static async Task<IResult> GetAgentAsync(
        Guid tenantId, Guid agentId, IPlatformAdministrationStore store, AgentConnectivityQueryService connectivity, CancellationToken cancellationToken)
    {
        var id = new TenantId(tenantId);
        var tenant = await store.GetTenantAsync(id, cancellationToken);
        var view = tenant is null ? null : await connectivity.GetAsync(id, new AgentId(agentId), cancellationToken);
        if (tenant is null || view is null)
        {
            return Results.NotFound(new { error = "agent_not_found" });
        }
        var capabilities = view.Capabilities;
        return Results.Ok(new PlatformAgentDetailResponse(
            tenantId, tenant.Name, view.Agent.Id.Value, view.Agent.HostName, view.Agent.Status.ToString(), view.Connectivity, view.Status.ToString(),
            view.Agent.Software.Platform.ToString(), view.OsDescription, view.ReportedAgentVersion, view.ReportedProtocolVersion,
            capabilities?.Capabilities.Count ?? 0, capabilities?.Revision, capabilities?.ReportedAt, view.LastSeenAt, view.EnrolledAt,
            view.LastHeartbeatAt, view.LastConnectedAt, view.RuntimeVersion,
            (capabilities?.Capabilities ?? []).Select(capability => new AgentCapabilityResponse(
                capability.Identifier, capability.Support.ToString(), null, capability.Metadata)).ToList()));
    }

    private static async Task<IResult> ListAuditAsync(
        Guid? tenantId, [AsParameters] ListParams list, IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        var result = await store.ListAuditAsync(tenantId is null ? null : new TenantId(tenantId.Value), list.ToQuery(), cancellationToken);
        return Results.Ok(Page(result, item => new PlatformAuditEntryResponse(
            item.Id, item.At, item.ActorUserId.Value, item.ActorDisplayName, item.ActorKind, item.Action, item.TenantId?.Value, item.TenantName,
            item.TargetType, item.TargetId, JsonSerializer.Deserialize<JsonElement>(item.DetailsJson))));
    }

    private static PagedResult<TResult> Page<TSource, TResult>(PagedResult<TSource> result, Func<TSource, TResult> map) =>
        new(result.Items.Select(map).ToList(), result.TotalCount, result.Page, result.PageSize);

    private static PlatformTenantResponse ToResponse(PlatformTenantItem tenant) =>
        new(tenant.TenantId.Value, tenant.Name, tenant.MemberCount, tenant.AgentCount, tenant.EnrollmentEnabled, tenant.PlanId, tenant.PlanName);

    private static PlatformUserResponse ToResponse(PlatformUserItem user) => new(
        user.UserId.Value, user.DisplayName, user.Username, user.Email, user.Role, user.MembershipCount, user.IsDisabled, user.IsManuallyDisabled,
        user.IsNoMembershipDisabled, user.ManualDisableReason, user.DeletionRequestedAt);

    private static PlatformMembershipResponse ToResponse(PlatformMembershipItem membership) =>
        new(membership.UserId.Value, membership.DisplayName, membership.LoginIdentifier);

    private static AgentCountsResponse ToResponse(AgentConnectivitySummary summary) =>
        new(summary.Total, summary.Online, summary.Offline, summary.Unknown, summary.Disabled, summary.Revoked);

    private static PlatformAgentResponse ToResponse(
        Guid tenantId, string tenantName, AgentStatusView view, int capabilityCount, string? capabilityRevision, DateTimeOffset? capabilitiesReportedAt) => new(
        tenantId, tenantName, view.Agent.Id.Value, view.Agent.HostName, view.Agent.Status.ToString(), view.Connectivity, view.Status.ToString(),
        view.Agent.Software.Platform.ToString(), view.OsDescription, view.ReportedAgentVersion, view.ReportedProtocolVersion, capabilityCount, capabilityRevision,
        capabilitiesReportedAt, view.LastSeenAt, view.EnrolledAt);

    private static IResult TenantNotFound() => Results.NotFound(new { error = "tenant_not_found" });

    private static IResult MembershipNotFound() => Results.NotFound(new { error = "membership_not_found" });

    private static IResult Invalid(InvalidPlatformRequestException exception) =>
        Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code });
}

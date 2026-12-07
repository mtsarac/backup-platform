using System.Text.Json;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Agents.Platform;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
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

/// <summary>
/// Platform administration. Every route requires the PlatformAdmin policy and none is tenant-scoped: the tenant
/// resolution middleware never runs for them, so a tenant Owner/Admin membership grants nothing here and
/// PlatformAdmin grants no tenant role. Reads and writes use explicit platform operations; writes are audited.
/// </summary>
public static class PlatformEndpoints
{
    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var platform = endpoints.MapGroup("/api/platform").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("/summary", GetSummaryAsync);
        platform.MapGet("/tenants", ListTenantsAsync).WithListQuery();
        platform.MapPost("/tenants", CreateTenantAsync);
        platform.MapGet("/tenants/{tenantId:guid}", GetTenantAsync);
        platform.MapPut("/tenants/{tenantId:guid}", RenameTenantAsync);
        platform.MapPost("/tenants/{tenantId:guid}/deletion", RequestTenantDeletionAsync);
        platform.MapGet("/tenants/{tenantId:guid}/deletion", GetTenantDeletionAsync);
        platform.MapPost("/tenants/{tenantId:guid}/deletion/force-finish", ForceFinishTenantDeletionAsync);
        platform.MapPost("/tenants/{tenantId:guid}/deletion/complete", CompleteTenantDeletionAsync);
        platform.MapGet("/tenants/{tenantId:guid}/memberships", ListMembershipsAsync).WithListQuery();
        platform.MapPost("/tenants/{tenantId:guid}/memberships", AddMembershipAsync);
        platform.MapDelete("/tenants/{tenantId:guid}/memberships/{userId:guid}", RemoveMembershipAsync);
        platform.MapGet("/agents", ListAgentsAsync).WithListQuery();
        platform.MapGet("/tenants/{tenantId:guid}/agents/{agentId:guid}", GetAgentAsync);
        platform.MapGet("/users", ListUsersAsync).WithListQuery();
        platform.MapPost("/users", CreateUserAsync);
        platform.MapPut("/users/{userId:guid}", UpdateUserAsync);
        platform.MapPost("/users/{userId:guid}/disable", DisableUserAsync);
        platform.MapPost("/users/{userId:guid}/enable", EnableUserAsync);
        platform.MapPost("/users/{userId:guid}/temporary-password", AssignTemporaryPasswordAsync);
        platform.MapGet("/audit", ListAuditAsync).WithListQuery();
        return endpoints;
    }

    private static async Task<IResult> GetSummaryAsync(
        IPlatformAdministrationStore store, PlatformAgentQueryService agents, TimeProvider time, CancellationToken cancellationToken)
    {
        var counts = await store.GetCountsAsync(time.GetUtcNow(), cancellationToken);
        var summary = await agents.SummarizeAsync(null, cancellationToken);
        return Results.Ok(new
        {
            tenants = counts.Tenants,
            users = counts.Users,
            agents = ToResponse(summary),
            enabledBackupJobs = counts.EnabledBackupJobs,
            failedRunsLast24Hours = counts.FailedRunsLast24Hours
        });
    }

    private static async Task<IResult> ListTenantsAsync(
        [AsParameters] ListParams list, IPlatformAdministrationStore store, CancellationToken cancellationToken) =>
        Results.Ok(Page(await store.ListTenantsAsync(list.ToQuery(), cancellationToken), ToResponse));

    private static async Task<IResult> CreateTenantAsync(
        PlatformTenantRequest? request, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        try
        {
            var change = await service.CreateTenantAsync(request?.Name, currentUser.UserId!, cancellationToken);
            return change.Outcome == PlatformChangeOutcome.TenantNameTaken
                ? Results.Conflict(new { error = "tenant_name_taken" })
                : Results.Json(ToResponse(change.Value!), statusCode: StatusCodes.Status201Created);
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
            _ => Results.Json(new { requested = true }, statusCode: StatusCodes.Status202Accepted)
        };
    }

    private static async Task<IResult> GetTenantDeletionAsync(Guid tenantId, IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        var result = await store.GetTenantDeletionAsync(new TenantId(tenantId), cancellationToken);
        if (result is not null) return Results.Ok(result);
        return await store.GetTenantAsync(new TenantId(tenantId), cancellationToken) is null ? Results.NotFound() : Results.Content("null", "application/json");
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
        _ => Results.Ok(new { completed = true })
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
        return Results.Ok(new
        {
            tenantId = tenant.TenantId.Value,
            name = tenant.Name,
            memberCount = tenant.MemberCount,
            enabledBackupJobs = tenant.EnabledBackupJobs,
            agents = ToResponse(summary),
            enrollment = new { enabled = tenant.EnrollmentEnabled, changedAt = tenant.EnrollmentChangedAt }
        });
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
        [AsParameters] ListParams list, IPlatformAdministrationStore store, CancellationToken cancellationToken) =>
        Results.Ok(Page(await store.ListUsersAsync(list.ToQuery(), cancellationToken), ToResponse));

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
        return Results.Ok(new
        {
            tenantId = tenantId,
            tenantName = tenant.Name,
            agentId = view.Agent.Id.Value,
            hostName = view.Agent.HostName,
            status = view.Agent.Status.ToString(),
            connectivity = view.Connectivity.ToString().ToLowerInvariant(),
            operationalStatus = view.Status.ToString(),
            platform = view.Agent.Software.Platform.ToString(),
            osDescription = view.OsDescription,
            agentVersion = view.ReportedAgentVersion,
            protocolVersion = view.ReportedProtocolVersion,
            capabilityCount = capabilities?.Capabilities.Count ?? 0,
            capabilityRevision = capabilities?.Revision,
            capabilitiesReportedAt = capabilities?.ReportedAt,
            lastSeenAt = view.LastSeenAt,
            enrolledAt = view.EnrolledAt,
            lastHeartbeatAt = view.LastHeartbeatAt,
            lastConnectedAt = view.LastConnectedAt,
            runtimeVersion = view.RuntimeVersion,
            capabilities = (capabilities?.Capabilities ?? []).Select(capability => new
            {
                identifier = capability.Identifier,
                support = capability.Support.ToString(),
                metadata = capability.Metadata
            })
        });
    }

    private static async Task<IResult> ListAuditAsync(
        Guid? tenantId, [AsParameters] ListParams list, IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        var result = await store.ListAuditAsync(tenantId is null ? null : new TenantId(tenantId.Value), list.ToQuery(), cancellationToken);
        return Results.Ok(Page(result, item => new
        {
            id = item.Id,
            at = item.At,
            actorUserId = item.ActorUserId.Value,
            actorDisplayName = item.ActorDisplayName,
            actorKind = item.ActorKind.ToString(),
            action = item.Action,
            tenantId = item.TenantId?.Value,
            tenantName = item.TenantName,
            targetType = item.TargetType,
            targetId = item.TargetId,
            details = JsonSerializer.Deserialize<JsonElement>(item.DetailsJson)
        }));
    }

    private static object Page<TSource, TResult>(PagedResult<TSource> result, Func<TSource, TResult> map) => new
    {
        items = result.Items.Select(map).ToList(),
        totalCount = result.TotalCount,
        page = result.Page,
        pageSize = result.PageSize
    };

    private static object ToResponse(PlatformTenantItem tenant) => new
    {
        tenantId = tenant.TenantId.Value,
        name = tenant.Name,
        memberCount = tenant.MemberCount,
        agentCount = tenant.AgentCount,
        enrollmentEnabled = tenant.EnrollmentEnabled
    };

    private static object ToResponse(PlatformUserItem user) => new
    {
        userId = user.UserId.Value,
        displayName = user.DisplayName,
        username = user.Username,
        email = user.Email,
        role = user.Role.ToString(),
        membershipCount = user.MembershipCount,
        isDisabled = user.IsDisabled,
        isManuallyDisabled = user.IsManuallyDisabled,
        isSecurityDisabled = user.IsSecurityDisabled,
        isNoMembershipDisabled = user.IsNoMembershipDisabled,
        manualDisableReason = user.ManualDisableReason
    };

    private static object ToResponse(PlatformMembershipItem membership) => new
    {
        userId = membership.UserId.Value,
        displayName = membership.DisplayName,
        loginIdentifier = membership.LoginIdentifier
    };

    private static object ToResponse(AgentConnectivitySummary summary) => new
    {
        total = summary.Total,
        online = summary.Online,
        offline = summary.Offline,
        unknown = summary.Unknown,
        disabled = summary.Disabled,
        revoked = summary.Revoked
    };

    private static object ToResponse(
        Guid tenantId, string tenantName, AgentStatusView view, int capabilityCount, string? capabilityRevision, DateTimeOffset? capabilitiesReportedAt) => new
    {
        tenantId,
        tenantName,
        agentId = view.Agent.Id.Value,
        hostName = view.Agent.HostName,
        status = view.Agent.Status.ToString(),
        connectivity = view.Connectivity.ToString().ToLowerInvariant(),
        operationalStatus = view.Status.ToString(),
        platform = view.Agent.Software.Platform.ToString(),
        osDescription = view.OsDescription,
        agentVersion = view.ReportedAgentVersion,
        protocolVersion = view.ReportedProtocolVersion,
        capabilityCount,
        capabilityRevision,
        capabilitiesReportedAt,
        lastSeenAt = view.LastSeenAt,
        enrolledAt = view.EnrolledAt
    };

    private static IResult TenantNotFound() => Results.NotFound(new { error = "tenant_not_found" });

    private static IResult MembershipNotFound() => Results.NotFound(new { error = "membership_not_found" });

    private static IResult Invalid(InvalidPlatformRequestException exception) =>
        Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code });
}

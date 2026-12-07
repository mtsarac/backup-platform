using System.Text.Json;
using System.Text.Json.Serialization;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Agents.Enrollment;
using BackupPlatform.Agents.Management;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Api.Endpoints;

public sealed class CreateEnrollmentTokenRequest
{
}

public sealed class UpdatePlatformAgentSettingsRequest
{
    public string? ServerUrl { get; init; }
    public int EnrollmentTokenLifetimeMinutes { get; init; }
}

public sealed class SetAgentEnrollmentRequest
{
    public bool Enabled { get; init; }
}

public sealed record EnrollmentPolicyResponse(Guid TenantId, bool Enabled, DateTimeOffset? ChangedAt);

public sealed record EnrollmentPolicyChangeResponse(Guid TenantId, bool Enabled, bool Changed);

public sealed record AgentSettingsLimitsResponse(int MinMinutes, int MaxMinutes);

public sealed record AgentSettingsResponse(
    string? ServerUrl, int EnrollmentTokenLifetimeMinutes, AgentSettingsLimitsResponse Limits, DateTimeOffset? UpdatedAt);

public sealed record EnrollmentTokenResponse(Guid TokenId, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, Guid CreatedBy);

public sealed record CreatedEnrollmentTokenResponse(Guid TokenId, string Token, DateTimeOffset ExpiresAt);

public sealed class AgentConnectivityJsonConverter() : JsonStringEnumConverter<AgentConnectivityState>(JsonNamingPolicy.CamelCase);

public sealed record EnrollmentTokenStatusResponse(
    Guid TokenId, DateTimeOffset ExpiresAt, [property: JsonConverter(typeof(JsonStringEnumConverter<EnrollmentTokenState>))] EnrollmentTokenState State, Guid? AgentId);

public sealed record AgentCapabilityResponse(string Identifier, string Support, string? Version, IReadOnlyDictionary<string, string>? Metadata);

public sealed record AgentResponse(
    Guid AgentId, string? HostName, string Status, [property: JsonConverter(typeof(AgentConnectivityJsonConverter))] AgentConnectivityState Connectivity, string OperationalStatus,
    DateTimeOffset? LastSeenAt, DateTimeOffset? LastHeartbeatAt, DateTimeOffset? LastConnectedAt,
    string Platform, string? AgentVersion, string? ProtocolVersion, string? CapabilityRevision,
    string? OsDescription, string? RuntimeVersion, DateTimeOffset? EnrolledAt,
    string? CapabilitiesRevision, DateTimeOffset? CapabilitiesReportedAt, IReadOnlyList<AgentCapabilityResponse> Capabilities);

/// <summary>
/// Platform enrollment operations require PlatformAdmin. Tenant agent operations require tenant access.
/// </summary>
public static class AgentAdministrationEndpoints
{
    public static IEndpointRouteBuilder MapAgentAdministrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var platform = endpoints.MapGroup("/api/platform/tenants/{tenantId:guid}/agent-enrollment")
            .RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("", GetPolicyAsync).Produces<EnrollmentPolicyResponse>();
        platform.MapPut("", SetPlatformPolicyAsync).Produces<EnrollmentPolicyChangeResponse>();

        var settings = endpoints.MapGroup("/api/platform/agent-settings")
            .RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        settings.MapGet("", GetAgentSettingsAsync).Produces<AgentSettingsResponse>();
        settings.MapPut("", UpdateAgentSettingsAsync).Produces<AgentSettingsResponse>();

        var tenant = endpoints.MapTenantGroup();
        tenant.MapGet("/agent-enrollment", GetPolicyAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<EnrollmentPolicyResponse>();
        tenant.MapPut("/agent-enrollment", SetTenantPolicyAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<EnrollmentPolicyChangeResponse>();
        tenant.MapPost("/agent-enrollment-tokens", CreateTokenAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<CreatedEnrollmentTokenResponse>(StatusCodes.Status201Created);
        tenant.MapGet("/agent-enrollment-tokens", ListTokensAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<EnrollmentTokenResponse[]>();
        tenant.MapGet("/agent-enrollment-tokens/{tokenId:guid}", GetTokenStatusAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<EnrollmentTokenStatusResponse>();
        tenant.MapDelete("/agent-enrollment-tokens/{tokenId:guid}", RevokeTokenAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        tenant.MapGet("/agents", ListAgentsAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<AgentResponse[]>();
        tenant.MapGet("/agents/connectivity-summary", GetConnectivitySummaryAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        tenant.MapGet("/agents/{agentId:guid}", GetAgentAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<AgentResponse>();
        tenant.MapPost("/agents/{agentId:guid}/revoke", RevokeAgentAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        return endpoints;
    }

    private static async Task<IResult> GetPolicyAsync(Guid tenantId, EnrollmentAdministrationService service, CancellationToken cancellationToken)
    {
        var policy = await service.GetPolicyAsync(new TenantId(tenantId), cancellationToken);
        return policy is null
            ? Results.NotFound()
            : Results.Ok(new EnrollmentPolicyResponse(policy.TenantId.Value, policy.IsEnabled, policy.ChangedAt));
    }

    private static Task<IResult> SetPlatformPolicyAsync(
        Guid tenantId, SetAgentEnrollmentRequest request, ICurrentUser currentUser, EnrollmentAdministrationService service, CancellationToken cancellationToken) =>
        SetPolicyAsync(tenantId, request, currentUser, service, AuditActorKind.PlatformAdmin, cancellationToken);

    private static Task<IResult> SetTenantPolicyAsync(
        Guid tenantId, SetAgentEnrollmentRequest request, ICurrentUser currentUser, EnrollmentAdministrationService service, CancellationToken cancellationToken) =>
        SetPolicyAsync(tenantId, request, currentUser, service, AuditActorKind.UserAdmin, cancellationToken);

    private static async Task<IResult> SetPolicyAsync(
        Guid tenantId, SetAgentEnrollmentRequest request, ICurrentUser currentUser, EnrollmentAdministrationService service,
        AuditActorKind actorKind, CancellationToken cancellationToken)
    {
        var change = await service.SetEnrollmentEnabledAsync(new TenantId(tenantId), request.Enabled, currentUser.UserId!, actorKind, cancellationToken);
        return change is null
            ? Results.NotFound()
            : Results.Ok(new EnrollmentPolicyChangeResponse(change.TenantId.Value, change.IsEnabled, change.Changed));
    }

    private static async Task<IResult> CreateTokenAsync(
        ITenantContext tenantContext, ICurrentUser currentUser,
        EnrollmentAdministrationService service, CancellationToken cancellationToken)
    {
        var result = await service.CreateTokenAsync(tenantContext.TenantId!, currentUser.UserId!, cancellationToken);
        return result.Status switch
        {
            CreateEnrollmentTokenStatus.Created => Results.Json(
                new CreatedEnrollmentTokenResponse(result.Issued!.Token.Id, result.Issued.Plaintext, result.Issued.Token.ExpiresAt), statusCode: StatusCodes.Status201Created),
            CreateEnrollmentTokenStatus.EnrollmentDisabled => Results.Json(
                new { error = "enrollment_disabled", message = "Agent enrollment is not enabled for this tenant." }, statusCode: StatusCodes.Status403Forbidden),
            _ => Results.BadRequest()
        };
    }

    private static async Task<IResult> GetAgentSettingsAsync(PlatformAgentSettingsService service, CancellationToken cancellationToken)
    {
        var view = await service.GetAsync(cancellationToken);
        return Results.Ok(ToAgentSettingsResponse(view));
    }

    private static async Task<IResult> UpdateAgentSettingsAsync(
        UpdatePlatformAgentSettingsRequest? request, ICurrentUser currentUser, PlatformAgentSettingsService service, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return Results.BadRequest(new { error = "invalid_request" });
        }
        var result = await service.SaveAsync(request.ServerUrl, request.EnrollmentTokenLifetimeMinutes, currentUser.UserId!, cancellationToken);
        return result.Status switch
        {
            SavePlatformAgentSettingsStatus.Saved => Results.Ok(ToAgentSettingsResponse(result.Settings!)),
            SavePlatformAgentSettingsStatus.InvalidServerUrl => Results.BadRequest(new { error = "invalid_server_url" }),
            SavePlatformAgentSettingsStatus.InvalidLifetime => Results.BadRequest(new { error = "invalid_lifetime" }),
            _ => Results.BadRequest(new { error = "invalid_request" })
        };
    }

    private static AgentSettingsResponse ToAgentSettingsResponse(PlatformAgentSettingsView view) => new(
        view.ServerUrl, view.EnrollmentTokenLifetimeMinutes, new AgentSettingsLimitsResponse(view.MinimumMinutes, view.MaximumMinutes), view.UpdatedAt);

    private static async Task<IResult> ListTokensAsync(ITenantContext tenantContext, EnrollmentAdministrationService service, CancellationToken cancellationToken)
    {
        var tokens = await service.ListActiveTokensAsync(tenantContext.TenantId!, cancellationToken);
        return Results.Ok(tokens.Select(token => new EnrollmentTokenResponse(token.Id, token.CreatedAt, token.ExpiresAt, token.CreatedBy.Value)));
    }

    private static async Task<IResult> GetTokenStatusAsync(
        Guid tokenId, ITenantContext tenantContext, EnrollmentAdministrationService service, CancellationToken cancellationToken)
    {
        var status = await service.GetTokenStatusAsync(tenantContext.TenantId!, tokenId, cancellationToken);
        return status is null ? Results.NotFound() : Results.Ok(new EnrollmentTokenStatusResponse(status.TokenId, status.ExpiresAt, status.State, status.AgentId?.Value));
    }

    private static async Task<IResult> RevokeTokenAsync(
        Guid tokenId, ITenantContext tenantContext, ICurrentUser currentUser, EnrollmentAdministrationService service, CancellationToken cancellationToken)
    {
        var revoked = await service.RevokeTokenAsync(tenantContext.TenantId!, tokenId, currentUser.UserId!, cancellationToken);
        return revoked is null ? Results.NotFound() : Results.NoContent();
    }

    /// <summary>Revoked agents are history, not choices: they are listed only when <paramref name="includeRevoked"/> is set. Every other reader keeps resolving them by id.</summary>
    private static async Task<IResult> ListAgentsAsync(
        string? connectivity, bool? includeRevoked, ITenantContext tenantContext, AgentConnectivityQueryService service, CancellationToken cancellationToken)
    {
        if (!TryParseFilter(connectivity, out var filter))
        {
            return Results.Json(new { error = "connectivity must be online, offline or unknown." }, statusCode: StatusCodes.Status400BadRequest);
        }
        var agents = await service.ListAsync(tenantContext.TenantId!, filter, cancellationToken);
        return Results.Ok(agents.Where(agent => includeRevoked == true || agent.Agent.Status != AgentStatus.Revoked).Select(ToAgentResponse));
    }

    private static async Task<IResult> GetAgentAsync(
        Guid agentId, ITenantContext tenantContext, AgentConnectivityQueryService service, CancellationToken cancellationToken)
    {
        var agent = await service.GetAsync(tenantContext.TenantId!, new AgentId(agentId), cancellationToken);
        return agent is null ? Results.NotFound() : Results.Ok(ToAgentResponse(agent));
    }

    private static AgentResponse ToAgentResponse(AgentStatusView view) => new(
        view.Agent.Id.Value, view.Agent.HostName, view.Agent.Status.ToString(), view.Connectivity, view.Status.ToString(),
        view.LastSeenAt, view.LastHeartbeatAt, view.LastConnectedAt,
        view.Agent.Software.Platform.ToString(), view.ReportedAgentVersion, view.ReportedProtocolVersion, view.CapabilityRevision,
        view.OsDescription, view.RuntimeVersion, view.EnrolledAt,
        view.Capabilities?.Revision, view.Capabilities?.ReportedAt,
        (view.Capabilities?.Capabilities ?? []).Select(capability => new AgentCapabilityResponse(
            capability.Identifier, capability.Support.ToString(), null, capability.Metadata)).ToList());

    private static async Task<IResult> GetConnectivitySummaryAsync(
        ITenantContext tenantContext, AgentConnectivityQueryService service, CancellationToken cancellationToken)
    {
        var summary = await service.SummarizeAsync(tenantContext.TenantId!, cancellationToken);
        return Results.Ok(new
        {
            online = summary.Online,
            offline = summary.Offline,
            unknown = summary.Unknown,
            disabled = summary.Disabled,
            revoked = summary.Revoked,
            total = summary.Total
        });
    }

    private static bool TryParseFilter(string? value, out AgentConnectivityFilter filter)
    {
        filter = AgentConnectivityFilter.All;
        return string.IsNullOrEmpty(value)
            || (Enum.TryParse(value, ignoreCase: true, out filter) && filter != AgentConnectivityFilter.All && Enum.IsDefined(filter));
    }

    private static async Task<IResult> RevokeAgentAsync(
        Guid agentId, ITenantContext tenantContext, ICurrentUser currentUser, AgentManagementService service, CancellationToken cancellationToken)
    {
        var revoked = await service.RevokeAsync(tenantContext.TenantId!, new AgentId(agentId), currentUser.UserId!, cancellationToken);
        return revoked is null ? Results.NotFound() : Results.NoContent();
    }
}

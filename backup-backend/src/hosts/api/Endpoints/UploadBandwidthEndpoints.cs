using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public sealed record UploadBandwidthLimitRequest(long? BytesPerSecond, string? Version = null);
public sealed record BandwidthProfileAssignmentRequest(Guid? ProfileId, string? Version = null);
public sealed record SaveBandwidthProfileRequest(string Name, string TimeZoneId, List<TransferScheduleWindowDto> Windows);

public sealed record UploadBandwidthTenantResponse(long? BytesPerSecond, Guid? ProfileId);
public sealed record UploadBandwidthAgentResponse(Guid AgentId, long? BytesPerSecond, Guid? ProfileId);
public sealed record UploadBandwidthJobResponse(Guid JobId, long? BytesPerSecond, Guid? ProfileId);
public sealed record UploadBandwidthResponse(
    long MinimumBytesPerSecond, long MaximumBytesPerSecond, UploadBandwidthTenantResponse Tenant,
    IReadOnlyList<UploadBandwidthAgentResponse> Agents, IReadOnlyList<UploadBandwidthJobResponse> Jobs);
public sealed record UploadBandwidthLimitResponse(string Scope, Guid ScopeId, long? BytesPerSecond);
public sealed record UploadBandwidthAssignmentResponse(string Scope, Guid ScopeId, Guid? ProfileId);

public static class UploadBandwidthEndpoints
{
    public static IEndpointRouteBuilder MapUploadBandwidthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var limits = endpoints.MapTenantGroup("/upload-bandwidth");
        limits.MapGet("", GetAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<UploadBandwidthResponse>();
        limits.MapPut("/tenant", (UploadBandwidthLimitRequest request, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
            SetAsync(UploadBandwidthScope.Tenant, tenant.TenantId!.Value, request, tenant, user, service, cancellationToken)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<UploadBandwidthLimitResponse>();
        limits.MapPut("/agents/{agentId:guid}", (Guid agentId, UploadBandwidthLimitRequest request, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
            SetAsync(UploadBandwidthScope.Agent, agentId, request, tenant, user, service, cancellationToken)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<UploadBandwidthLimitResponse>();
        limits.MapPut("/jobs/{jobId:guid}", (Guid jobId, UploadBandwidthLimitRequest request, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
            SetAsync(UploadBandwidthScope.Job, jobId, request, tenant, user, service, cancellationToken)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<UploadBandwidthLimitResponse>().Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status409Conflict);

        limits.MapPut("/tenant/profile", (BandwidthProfileAssignmentRequest request, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
            AssignProfileAsync(UploadBandwidthScope.Tenant, tenant.TenantId!.Value, request, tenant, user, service, cancellationToken)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<UploadBandwidthAssignmentResponse>();
        limits.MapPut("/agents/{agentId:guid}/profile", (Guid agentId, BandwidthProfileAssignmentRequest request, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
            AssignProfileAsync(UploadBandwidthScope.Agent, agentId, request, tenant, user, service, cancellationToken)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<UploadBandwidthAssignmentResponse>();
        limits.MapPut("/jobs/{jobId:guid}/profile", (Guid jobId, BandwidthProfileAssignmentRequest request, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
            AssignProfileAsync(UploadBandwidthScope.Job, jobId, request, tenant, user, service, cancellationToken)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<UploadBandwidthAssignmentResponse>().Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status409Conflict);

        var profiles = endpoints.MapTenantGroup("/bandwidth-profiles");
        profiles.MapGet("", ListProfilesAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BandwidthProfileView[]>();
        profiles.MapGet("/{profileId:guid}", GetProfileAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BandwidthProfileView>();
        profiles.MapPost("", (SaveBandwidthProfileRequest request, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
            SaveProfileAsync(null, request, tenant, user, service, cancellationToken)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BandwidthProfileView>();
        profiles.MapPut("/{profileId:guid}", (Guid profileId, SaveBandwidthProfileRequest request, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
            SaveProfileAsync(profileId, request, tenant, user, service, cancellationToken)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BandwidthProfileView>();
        profiles.MapDelete("/{profileId:guid}", DeleteProfileAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);

        endpoints.MapGroup("/api/agent/tasks/{attemptId:guid}")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol(), new RequestSizeLimitAttribute(4 * 1024))
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .MapPost("/upload-policy", PolicyAsync);
        return endpoints;
    }

    private static async Task<IResult> GetAsync(ITenantContext tenant, UploadBandwidthService service, CancellationToken cancellationToken)
    {
        var settings = await service.GetAsync(tenant.TenantId!, cancellationToken);
        return Results.Ok(new UploadBandwidthResponse(
            UploadBandwidth.MinimumBytesPerSecond, UploadBandwidth.MaximumBytesPerSecond,
            new UploadBandwidthTenantResponse(settings.Tenant, settings.TenantProfileId),
            settings.Agents.Keys.Union(settings.AgentProfiles?.Keys ?? []).Select(id =>
                new UploadBandwidthAgentResponse(id, settings.Agents.TryGetValue(id, out var rate) ? rate : null, settings.AgentProfiles?.GetValueOrDefault(id))).ToList(),
            settings.Jobs.Keys.Union(settings.JobProfiles?.Keys ?? []).Select(id =>
                new UploadBandwidthJobResponse(id, settings.Jobs.TryGetValue(id, out var rate) ? rate : null, settings.JobProfiles?.GetValueOrDefault(id))).ToList()));
    }

    private static async Task<IResult> ListProfilesAsync(ITenantContext tenant, UploadBandwidthService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.ListProfilesAsync(tenant.TenantId!, cancellationToken));

    private static async Task<IResult> GetProfileAsync(Guid profileId, ITenantContext tenant, UploadBandwidthService service, CancellationToken cancellationToken)
    {
        var profile = await service.GetProfileAsync(tenant.TenantId!, profileId, cancellationToken);
        return profile is null ? Results.NotFound() : Results.Ok(profile);
    }

    private static async Task<IResult> SaveProfileAsync(Guid? profileId, SaveBandwidthProfileRequest request, ITenantContext tenant,
        ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken)
    {
        try
        {
            var saved = await service.SaveProfileAsync(tenant.TenantId!, profileId, request.Name, request.TimeZoneId, request.Windows, user.UserId!, cancellationToken);
            return Results.Ok(saved);
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", message = exception.Message });
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> DeleteProfileAsync(Guid profileId, ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken) =>
        await service.DeleteProfileAsync(tenant.TenantId!, profileId, user.UserId!, cancellationToken) ? Results.NoContent() : Results.NotFound();

    private static async Task<IResult> AssignProfileAsync(UploadBandwidthScope scope, Guid scopeId, BandwidthProfileAssignmentRequest request,
        ITenantContext tenant, ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken)
    {
        uint? version = null;
        if (scope == UploadBandwidthScope.Job)
        {
            if (BackupVersion.Parse(request.Version) is not { } parsed) return VersionRequired();
            version = parsed;
        }
        try
        {
            return await service.AssignProfileAsync(tenant.TenantId!, scope, scopeId, request.ProfileId, user.UserId!, cancellationToken, version)
                ? Results.Ok(new UploadBandwidthAssignmentResponse(scope.ToString().ToLowerInvariant(), scopeId, request.ProfileId))
                : Results.NotFound();
        }
        catch (JobVersionConflictException) { return Results.Conflict(new { error = "setting_changed" }); }
    }

    private static async Task<IResult> SetAsync(UploadBandwidthScope scope, Guid scopeId, UploadBandwidthLimitRequest request, ITenantContext tenant,
        ICurrentUser user, UploadBandwidthService service, CancellationToken cancellationToken)
    {
        uint? version = null;
        if (scope == UploadBandwidthScope.Job)
        {
            if (BackupVersion.Parse(request.Version) is not { } parsed) return VersionRequired();
            version = parsed;
        }
        try
        {
            return await service.SetAsync(tenant.TenantId!, scope, scopeId, request.BytesPerSecond, user.UserId!, cancellationToken, version)
                ? Results.Ok(new UploadBandwidthLimitResponse(scope.ToString().ToLowerInvariant(), scopeId, request.BytesPerSecond))
                : Results.NotFound();
        }
        catch (JobVersionConflictException) { return Results.Conflict(new { error = "setting_changed" }); }
        catch (ArgumentOutOfRangeException)
        {
            return Results.BadRequest(new { error = "invalid_request", field = "bytesPerSecond", code = "out_of_range", message = "The upload limit is outside the supported range." });
        }
    }

    private static IResult VersionRequired() => Results.BadRequest(new { error = "invalid_request", field = "version", code = "version_required", message = "Send the current version from the job answer." });

    private static async Task<IResult> PolicyAsync(Guid attemptId, UploadPolicyRequest request, ICurrentAgent agent, BackupOrchestrator orchestrator,
        UploadBandwidthService service, CancellationToken cancellationToken)
    {
        if (request.LeaseToken == Guid.Empty || request is { Release: true, Observe: true }) return BackupTaskEndpoints.Invalid();
        var action = request.Release ? UploadSliceAction.Release : request.Observe ? UploadSliceAction.Observe : UploadSliceAction.Renew;
        var policy = await service.PolicyAsync(orchestrator.Command(agent.Identity!, attemptId, request.LeaseToken) with { UploadId = request.UploadId == Guid.Empty ? null : request.UploadId }, action, cancellationToken);
        return policy is null ? BackupTaskEndpoints.Mutation(BackupMutationResult.Conflict) : Results.Ok(policy);
    }
}

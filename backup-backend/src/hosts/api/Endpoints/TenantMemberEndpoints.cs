using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Platform;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Api.Security;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Tenancy;

namespace BackupPlatform.Api.Endpoints;

public static class TenantMemberEndpoints
{
    public static IEndpointRouteBuilder MapTenantMemberEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var members = endpoints.MapTenantGroup("/members");
        members.MapGet("", ListAsync).WithListQuery().Produces<PagedResult<PlatformMembershipResponse>>();
        members.MapGet("/candidates", CandidatesAsync).WithListQuery().Produces<PagedResult<PlatformUserResponse>>();
        members.MapPost("", AddAsync).Produces<PlatformMembershipResponse>(StatusCodes.Status201Created);
        members.MapDelete("/{userId:guid}", RemoveAsync);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        [AsParameters] ListParams list, ITenantContext tenant, IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        var result = await store.ListMembershipsAsync(tenant.TenantId!, list.ToQuery(), cancellationToken);
        return result is null
            ? Results.NotFound(new { error = "tenant_not_found" })
            : Results.Ok(new PagedResult<PlatformMembershipResponse>(
                result.Items.Select(item => new PlatformMembershipResponse(item.UserId.Value, item.DisplayName, item.LoginIdentifier)).ToList(),
                result.TotalCount, result.Page, result.PageSize));
    }

    private static async Task<IResult> CandidatesAsync(
        [AsParameters] ListParams list, IPlatformAdministrationStore store, CancellationToken cancellationToken)
    {
        var result = await store.ListMembershipCandidatesAsync(list.ToQuery(), cancellationToken);
        var items = result.Items
            .Select(user => new PlatformUserResponse(
                user.UserId.Value, user.DisplayName, user.Username, user.Email, user.Role, user.MembershipCount, user.IsDisabled, user.IsManuallyDisabled,
                user.IsSecurityDisabled, user.IsNoMembershipDisabled, user.ManualDisableReason, user.DeletionRequestedAt))
            .ToList();
        return Results.Ok(new PagedResult<PlatformUserResponse>(items, result.TotalCount, result.Page, result.PageSize));
    }

    private static async Task<IResult> AddAsync(
        PlatformMembershipRequest? request, ITenantContext tenant, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        if (request is null || request.UserId == Guid.Empty)
        {
            return Results.BadRequest(new { error = "invalid_request", field = "userId", code = "required" });
        }
        var change = await service.AddMembershipAsync(tenant.TenantId!, new UserId(request.UserId), currentUser.UserId!, cancellationToken);
        return change.Outcome switch
        {
            PlatformChangeOutcome.TenantNotFound => Results.NotFound(new { error = "tenant_not_found" }),
            PlatformChangeOutcome.UserNotFound => Results.NotFound(new { error = "user_not_found" }),
            PlatformChangeOutcome.AlreadyMember => Results.Conflict(new { error = "already_member" }),
            PlatformChangeOutcome.MemberOfAnotherTenant => Results.Conflict(new { error = "member_of_another_tenant" }),
            PlatformChangeOutcome.PlatformAdminCannotBeMember => Results.BadRequest(new { error = "platform_admin_membership_not_allowed" }),
            _ => Results.Json(new PlatformMembershipResponse(change.Value!.UserId.Value, change.Value.DisplayName, change.Value.LoginIdentifier), statusCode: StatusCodes.Status201Created),
        };
    }

    private static async Task<IResult> RemoveAsync(
        Guid userId, ITenantContext tenant, ICurrentUser currentUser, PlatformAdministrationService service, CancellationToken cancellationToken)
    {
        var change = await service.RemoveMembershipAsync(tenant.TenantId!, new UserId(userId), currentUser.UserId!, cancellationToken);
        return change.Outcome == PlatformChangeOutcome.MembershipNotFound
            ? Results.NotFound(new { error = "membership_not_found" })
            : Results.NoContent();
    }
}

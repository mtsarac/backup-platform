using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.Api.Endpoints;

public sealed class DemoRequestBody
{
    public string? Name { get; init; }
    public string? Company { get; init; }
    public string? Email { get; init; }
    public string? Message { get; init; }
}

public sealed class DemoRequestNotificationPreference
{
    public bool? Enabled { get; init; }
}

public static class DemoRequestEndpoints
{
    public static IEndpointRouteBuilder MapDemoRequestEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/demo-requests");
        group.MapPost("", CreateAsync).AllowAnonymous().RequireRateLimiting(AgentRateLimitOptions.Policies.DemoRequests);
        group.MapGet("", ListAsync).RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        group.MapGet("/notification-preference", GetPreferenceAsync).RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        group.MapPut("/notification-preference", SetPreferenceAsync).RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        return endpoints;
    }

    private static async Task<IResult> CreateAsync(DemoRequestBody? body, IDemoRequestStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        try
        {
            var request = new DemoRequest(Guid.NewGuid(), body?.Name, body?.Company, body?.Email, body?.Message, time.GetUtcNow());
            await store.AddAsync(request, cancellationToken);
            return Results.Json(new { id = request.Id }, statusCode: StatusCodes.Status201Created);
        }
        catch (InvalidDemoRequestException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code });
        }
    }

    private static async Task<IResult> ListAsync(IDemoRequestStore store, CancellationToken cancellationToken) =>
        Results.Ok((await store.ListAsync(cancellationToken)).Select(request => new
        {
            id = request.Id, name = request.Name, company = request.Company, email = request.Email, message = request.Message, createdAt = request.CreatedAt
        }));

    private static async Task<IResult> GetPreferenceAsync(ICurrentUser currentUser, IDemoRequestStore store, CancellationToken cancellationToken) =>
        Results.Ok(new { enabled = await store.GetEmailOptInAsync(currentUser.UserId!, cancellationToken) });

    private static async Task<IResult> SetPreferenceAsync(
        DemoRequestNotificationPreference? body, ICurrentUser currentUser, IDemoRequestStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        if (body?.Enabled is not { } enabled)
            return Results.BadRequest(new { error = "invalid_request", field = "enabled", code = "required" });
        await store.SetEmailOptInAsync(currentUser.UserId!, enabled, time.GetUtcNow(), cancellationToken);
        return Results.Ok(new { enabled });
    }
}

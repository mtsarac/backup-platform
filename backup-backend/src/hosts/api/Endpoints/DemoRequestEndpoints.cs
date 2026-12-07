using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Notifications;
using Microsoft.Extensions.Options;

namespace BackupPlatform.Api.Endpoints;

public sealed class DemoRequestBody
{
    public string? Name { get; init; }
    public string? Company { get; init; }
    public string? Email { get; init; }
    public string? Message { get; init; }
}

public sealed record DemoRequestCreatedResponse(Guid Id);

public sealed class DemoRequestNotificationPreference
{
    public bool? Enabled { get; init; }
}

public static class DemoRequestEndpoints
{
    private const long MaximumBodyBytes = 16 * 1024;

    public static IEndpointRouteBuilder MapDemoRequestEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/demo-requests");
        group.MapPost("", CreateAsync).AllowAnonymous().RequireRateLimiting(AgentRateLimitOptions.Policies.DemoRequests).Produces<DemoRequestCreatedResponse>(StatusCodes.Status201Created);
        group.MapGet("", ListAsync).RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        group.MapGet("/notification-preference", GetPreferenceAsync).RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        group.MapPut("/notification-preference", SetPreferenceAsync).RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        return endpoints;
    }

    private static async Task<IResult> CreateAsync(
        HttpRequest http, IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, IDemoRequestStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await http.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaximumBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            buffer.Write(chunk, 0, read);
        }
        DemoRequestBody? body;
        try { body = System.Text.Json.JsonSerializer.Deserialize<DemoRequestBody>(buffer.ToArray(), json.Value.SerializerOptions); }
        catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "invalid_request", field = "body", code = "invalid_value" }); }
        try
        {
            var request = new DemoRequest(Guid.NewGuid(), body?.Name, body?.Company, body?.Email, body?.Message, time.GetUtcNow());
            await store.AddAsync(request, cancellationToken);
            return Results.Json(new DemoRequestCreatedResponse(request.Id), statusCode: StatusCodes.Status201Created);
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

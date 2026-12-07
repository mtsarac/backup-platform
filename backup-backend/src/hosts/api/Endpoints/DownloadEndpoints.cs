using BackupPlatform.Api.Downloads;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Contracts.Downloads;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Downloads;

namespace BackupPlatform.Api.Endpoints;

public static class DownloadEndpoints
{
    public static IEndpointRouteBuilder MapDownloadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapTenantGroup("/backup-artifacts/{artifactId:guid}")
            .RequireAuthorization(AuthorizationPolicies.ArtifactContentAccess);
        group.MapGet("/download-availability", AvailabilityAsync).Produces<DownloadAvailability>();
        group.MapPost("/downloads", PrepareAsync).Produces<PreparedDownload>();
        group.MapGet("/downloads/{sessionId:guid}", StatusAsync).Produces<DownloadStatus>();
        group.MapGet("/downloads/{sessionId:guid}/content", ContentAsync).Produces<DownloadSignal>();
        group.MapPost("/downloads/{sessionId:guid}/content", ContentAsync).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64 * 1024)).Produces<DownloadSignal>();
        return endpoints;
    }

    private static async Task<IResult> AvailabilityAsync(Guid artifactId, ITenantContext tenant, DownloadService service, ILogger<DownloadService> logger, CancellationToken cancellationToken)
    {
        try
        {
            var availability = await service.GetAvailabilityAsync(tenant.TenantId!, artifactId, cancellationToken);
            return availability is null ? Results.NotFound() : Results.Ok(availability);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Download availability failed with {ExceptionType} for artifact {ArtifactId}", exception.GetType().Name, artifactId);
            return Results.Json(new { error = "download_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> PrepareAsync(Guid artifactId, PrepareDownloadRequest request, HttpContext httpContext, ITenantContext tenant, ICurrentUser user,
        DownloadService service, ILogger<DownloadService> logger, CancellationToken cancellationToken)
    {
        try
        {
            var shareId = request.ShareId
                ?? (Guid.TryParse(httpContext.Request.Query["shareId"], out var qSid) ? (Guid?)qSid : null)
                ?? (Guid.TryParse(httpContext.Request.Headers["X-Share-Id"], out var hSid) ? (Guid?)hSid : null);
            var req = request.ShareId == shareId ? request : request with { ShareId = shareId };
            var result = await service.PrepareAsync(tenant.TenantId!, artifactId, user.UserId!.Value, req, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }
        catch (DownloadUnavailableException exception)
        {
            return exception.Code switch
            {
                "replica_not_found" => Results.NotFound(new { error = exception.Code }),
                "share_missing" or "share_not_found" or "share_tenant_mismatch" or "share_artifact_mismatch" or "share_expired" or "share_revoked" or "forbidden"
                    => Results.Json(new { error = exception.Code }, statusCode: StatusCodes.Status403Forbidden),
                _ => Results.Conflict(new { error = exception.Code })
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Download request or audit persistence failed with {ExceptionType} for artifact {ArtifactId}", exception.GetType().Name, artifactId);
            return Results.Json(new { error = "download_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> StatusAsync(Guid artifactId, Guid sessionId, ITenantContext tenant, ICurrentUser user,
        DownloadService service, ILogger<DownloadService> logger, CancellationToken cancellationToken)
    {
        try
        {
            var session = await service.GetOwnedAsync(tenant.TenantId!, artifactId, sessionId, user.UserId!.Value, cancellationToken);
            return session is null ? Results.NotFound() : Results.Ok(new DownloadStatus(session.Id, session.State.ToString(), session.FailureCode, session.TransferredBytes));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Download {SessionId} status or expiry audit failed with {ExceptionType}", sessionId, exception.GetType().Name);
            return Results.Json(new { error = "download_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> ContentAsync(Guid artifactId, Guid sessionId, ITenantContext tenant, ICurrentUser user,
        DownloadService service, DownloadStreamer streamer, DirectDownloadSignals signals, HttpContext http, ILogger<DownloadService> logger, CancellationToken cancellationToken)
    {
        try
        {
            var session = await service.GetOwnedAsync(tenant.TenantId!, artifactId, sessionId, user.UserId!.Value, cancellationToken);
            if (session is null) return Results.NotFound();
            if (session.AgentId is not null) return await signals.BrowserAsync(http, session);
            if (!HttpMethods.IsGet(http.Request.Method)) return Results.BadRequest();
            if (session.State != DownloadState.Ready) return Results.Conflict(new { error = session.FailureCode ?? "download_not_ready" });
            return new NativeDownloadResult(session, streamer);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Download {SessionId} authorization or expiry audit failed with {ExceptionType}", sessionId, exception.GetType().Name);
            return Results.Json(new { error = "download_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private sealed class NativeDownloadResult(DownloadSession session, DownloadStreamer streamer) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => streamer.StreamAsync(httpContext, session);
    }
}

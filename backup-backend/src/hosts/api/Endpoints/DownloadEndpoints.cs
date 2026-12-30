using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Api.Downloads;
using BackupPlatform.Api.Security;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Storage;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Contracts.Downloads;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Downloads;
namespace BackupPlatform.Api.Endpoints;

public static class DownloadEndpoints
{
    private const int MaxPrepareBodyBytes = 12 * 1024 * 1024;

    public static IEndpointRouteBuilder MapDownloadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapTenantGroup("/backup-artifacts/{artifactId:guid}")
            .RequireAuthorization(AuthorizationPolicies.ArtifactContentAccess);
        group.MapGet("/download-availability", AvailabilityAsync).Produces<DownloadAvailability>();
        group.MapPost("/downloads", PrepareAsync)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxPrepareBodyBytes))
            .RequireRateLimiting(AgentRateLimitOptions.Policies.DownloadPrepare)
            .Produces<PreparedDownload>()
            .Finally(WrapPrepareBodyLimit);
        group.MapGet("/downloads/{sessionId:guid}", StatusAsync).Produces<DownloadStatus>();
        group.MapGet("/downloads/{sessionId:guid}/content", ContentAsync).Produces<DownloadSignal>();
        group.MapPost("/downloads/{sessionId:guid}/content", ContentAsync).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64 * 1024)).Produces<DownloadSignal>();
        return endpoints;
    }

    private static void WrapPrepareBodyLimit(EndpointBuilder endpoint)
    {
        var prepare = endpoint.RequestDelegate!;
        endpoint.RequestDelegate = async context =>
        {
            if (context.Request.ContentLength > MaxPrepareBodyBytes)
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            else
                await prepare(context);

            if (context.Response.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
                await context.Response.WriteAsJsonAsync(new { error = "selection_too_large" }, context.RequestAborted);
        };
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

    private static async Task<IResult> PrepareSelectionAsync(Guid artifactId, PrepareDownloadRequest request, ITenantContext tenant, ICurrentUser user,
        ICentralAuthorizationService centralAuth, IDownloadStore store, IBackupStorageResolver storage, ITenantWrapKeyStore? keys,
        BackupArchiveIndexService indexService, BackupSelectionRegistry selections, IWorkspaceOperationGate gate, DownloadService service, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId!;
        var userId = user.UserId!.Value;
        if (!await centralAuth.EvaluateContentAccessAsync(new UserId(userId), tenantId, cancellationToken).ConfigureAwait(false))
        {
            var isPlatformAdmin = await centralAuth.IsPlatformAdminAsync(new UserId(userId), cancellationToken).ConfigureAwait(false);
            await store.RecordRefusalAsync(new DownloadRefusalCommand(tenantId, artifactId, userId, null, "forbidden", DateTimeOffset.UtcNow, isPlatformAdmin), cancellationToken).ConfigureAwait(false);
            return Results.Json(new { error = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);
        }
        var workspaceLease = await gate.TryEnterAsync(tenantId, cancellationToken).ConfigureAwait(false);
        if (workspaceLease is null) return BackupArchiveAccess.Error(new BackupArchiveException("storage_moving"));
        await using (workspaceLease)
        {
            var (artifact, replica, _, encrypted) = await BackupArchiveAccess.ResolveAsync(tenantId, artifactId, store, storage, keys, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
            var index = await indexService.GetOrLoadAsync(tenantId, artifact, replica, encrypted, cancellationToken).ConfigureAwait(false);
            var jobName = await store.GetJobNameAsync(tenantId, artifactId, cancellationToken).ConfigureAwait(false) ?? "backup";
            var zipDisplayName = $"{jobName} {artifact.CreatedAt:yyyy-MM-dd HHmm}";
            var selection = index.Resolve(request.Paths!, zipDisplayName);
            var keptPaths = new List<string>();
            var budget = 2000;
            var used = 0;
            foreach (var path in selection.Paths)
            {
                var step = path.Length * 6 + 3;
                if (used + step > budget && JsonSerializer.Serialize(new { paths = keptPaths, truncated = true }).Length + step > 2048)
                    break;
                keptPaths.Add(path);
                used += step;
            }
            var truncated = keptPaths.Count < selection.Paths.Count;
            var selectedPathsJson = JsonSerializer.Serialize(new { paths = keptPaths, truncated });
            while (selectedPathsJson.Length > 2048 && keptPaths.Count > 0)
            {
                keptPaths.RemoveAt(keptPaths.Count - 1);
                truncated = true;
                selectedPathsJson = JsonSerializer.Serialize(new { paths = keptPaths, truncated });
            }
            var selectedPathsSalt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var selectedPathsSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{selectedPathsSalt}:{selectedPathsJson}")));
            var details = new Dictionary<string, object?>
            {
                ["selectedCount"] = selection.Paths.Count,
                ["selectedFileCount"] = selection.Files.Count,
                ["selectedSizeBytes"] = selection.TotalSizeBytes,
                ["selectedPathsSha256"] = selectedPathsSha256
            };
            var selectionRequest = new PrepareDownloadRequest(ReplicaId: replica.Id, Decrypt: encrypted, Paths: request.Paths);
            var prepared = await service.PrepareAsync(tenantId, artifactId, userId, selectionRequest, cancellationToken,
                selection.Filename, details, selection.Files.Count, selectedPathsJson, selectedPathsSalt).ConfigureAwait(false);
            if (prepared is null) return Results.NotFound();
            selections.Register(prepared.SessionId, userId, tenantId, selection);
            return Results.Ok(prepared with { SizeBytes = selection.TotalSizeBytes, FileCount = selection.Files.Count, SkippedEntries = index.SkippedEntries });
        }
    }

    private static async Task<IResult> PrepareAsync(Guid artifactId, PrepareDownloadRequest request, HttpContext httpContext, ITenantContext tenant, ICurrentUser user,
        DownloadService service, ICentralAuthorizationService centralAuth, IDownloadStore store, IBackupStorageResolver storage, ITenantWrapKeyStore? keys,
        BackupArchiveIndexService indexService, BackupSelectionRegistry selections, IWorkspaceOperationGate gate, ILogger<DownloadService> logger, CancellationToken cancellationToken)
    {
        try
        {
            if (request.Paths is not null) return await PrepareSelectionAsync(artifactId, request, tenant, user, centralAuth, store, storage, keys, indexService, selections, gate, service, cancellationToken);
            var shareId = request.ShareId
                ?? (Guid.TryParse(httpContext.Request.Query["shareId"], out var qSid) ? (Guid?)qSid : null)
                ?? (Guid.TryParse(httpContext.Request.Headers["X-Share-Id"], out var hSid) ? (Guid?)hSid : null);
            var req = request.ShareId == shareId ? request : request with { ShareId = shareId };
            var result = await service.PrepareAsync(tenant.TenantId!, artifactId, user.UserId!.Value, req, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }
        catch (BackupArchiveException exception)
        {
            return BackupArchiveAccess.Error(exception);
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
            return session is null ? Results.NotFound() : Results.Ok(new DownloadStatus(session.Id, session.State.ToString(), session.FailureCode, session.TransferredBytes, session.AgentId is not null));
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
            if (http.Request.Headers.ContainsKey("X-Download-Signal"))
                return Results.Ok(new DownloadSignal(null));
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

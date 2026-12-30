using BackupPlatform.Api.Downloads;
using BackupPlatform.Api.Security;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Storage;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public static class BackupFileBrowseEndpoints
{
    public static IEndpointRouteBuilder MapBackupFileBrowseEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapTenantGroup("/backup-artifacts/{artifactId:guid}")
            .RequireAuthorization(AuthorizationPolicies.ArtifactContentAccess);
        group.MapPost("/files/list", ListAsync)
            .WithMetadata(new RequestSizeLimitAttribute(64 * 1024))
            .RequireRateLimiting(AgentRateLimitOptions.Policies.Browse)
            .Produces<BackupFileListResult>();
        return endpoints;
    }

    private static async Task<IResult> ListAsync(Guid artifactId, BackupFileListRequest request, HttpContext http, ITenantContext tenant, ICurrentUser user,
        ICentralAuthorizationService centralAuth, IDownloadStore store, IBackupStorageResolver storage, ITenantWrapKeyStore? keys,
        BackupArchiveIndexService indexService, IWorkspaceOperationGate gate, ILogger<BackupArchiveReader> logger, CancellationToken cancellationToken)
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
            try
            {
                var (artifact, replica, _, encrypted) = await BackupArchiveAccess.ResolveAsync(
                    tenantId, artifactId, store, storage, keys, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
                var index = await indexService.GetOrLoadAsync(
                    tenantId, artifact, replica, encrypted, cancellationToken).ConfigureAwait(false);
                return Results.Ok(index.List(request));
            }
            catch (BackupArchiveException exception)
            {
                return BackupArchiveAccess.Error(exception);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("File browse failed for artifact {ArtifactId} with {ExceptionType}", artifactId, exception.GetType().Name);
                return Results.Json(new { error = "download_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }
    }
}

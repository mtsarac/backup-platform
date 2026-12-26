using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Security;
using BackupPlatform.Contracts.Files;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public sealed record FileBrowseCreateRequest(string? Reference, string? RelativePath, bool Roots);

public sealed record FileBrowseCreateDirectoryRequest(string? Reference, string? RelativePath, string? Name);

public static class FileBrowseEndpoints
{
    public static IEndpointRouteBuilder MapFileBrowseEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenant = endpoints.MapTenantGroup("/file-browses");
        tenant.MapPost("/agents/{agentId:guid}", CreateAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .WithMetadata(new RequestSizeLimitAttribute(4096))
            .Produces<FileBrowseStatus>(StatusCodes.Status202Accepted);
        tenant.MapPost("/agents/{agentId:guid}/directories", CreateDirectoryAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .WithMetadata(new RequestSizeLimitAttribute(4096))
            .Produces<FileBrowseStatus>(StatusCodes.Status202Accepted);
        tenant.MapGet("/{id:guid}", GetAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .Produces<FileBrowseStatus>();
        return endpoints;
    }

    private static async Task<IResult> CreateAsync(
        Guid agentId, FileBrowseCreateRequest? request, ITenantContext tenant, FileBrowseStore store,
        IAgentPushDispatcher push, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (request is null) return Invalid("A reference and relative path are required.");
        var relativePath = request.RelativePath ?? "";
        if (request.Roots)
        {
            if (!string.IsNullOrEmpty(request.Reference) || relativePath is not ("" or "."))
                return Invalid("A roots listing takes no reference or path.");
        }
        else if (!FileBrowsePaths.IsValid(request.Reference, relativePath))
        {
            return Invalid("The reference must be a simple name and the path confined inside the source.");
        }
        var status = store.Create(tenant.TenantId!.Value, agentId,
            request.Roots ? FileBrowseKinds.Roots : FileBrowseKinds.Entries,
            request.Roots ? null : request.Reference, relativePath);
        if (status.Status == "pending")
        {
            try { await push.TrySendPollHintAsync(new AgentId(agentId), "file_browse", CancellationToken.None); }
            catch (Exception exception) { loggerFactory.CreateLogger("FileBrowseEndpoints").LogWarning(exception, "File browse poll hint delivery failed; durable polling remains authoritative."); }
        }
        return Results.Json(status, statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> CreateDirectoryAsync(
        Guid agentId, FileBrowseCreateDirectoryRequest? request, ITenantContext tenant, FileBrowseStore store,
        IAgentPushDispatcher push, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (request is null) return Invalid("A reference, relative path, and folder name are required.");
        var relativePath = request.RelativePath ?? "";
        if (!FileBrowsePaths.IsValid(request.Reference, relativePath))
            return Invalid("The reference must be a simple name and the path confined inside the source.");
        var name = request.Name?.Trim();
        if (!FileBrowsePaths.IsValidDirectoryName(name))
            return Invalid("The folder name must be a single valid name without path separators.");
        var status = store.CreateDirectory(tenant.TenantId!.Value, agentId, request.Reference!, relativePath, name!);
        if (status.Status == "pending")
        {
            try { await push.TrySendPollHintAsync(new AgentId(agentId), "file_browse", CancellationToken.None); }
            catch (Exception exception) { loggerFactory.CreateLogger("FileBrowseEndpoints").LogWarning(exception, "File browse poll hint delivery failed; durable polling remains authoritative."); }
        }
        return Results.Json(status, statusCode: StatusCodes.Status202Accepted);
    }

    private static Task<IResult> GetAsync(Guid id, ITenantContext tenant, FileBrowseStore store, CancellationToken cancellationToken)
    {
        var status = store.Get(tenant.TenantId!.Value, id);
        return Task.FromResult<IResult>(status is null ? Results.NotFound() : Results.Ok(status));
    }

    private static IResult Invalid(string message) => Results.BadRequest(new { error = "invalid_request", message });
}

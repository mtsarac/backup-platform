using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Api.Databases;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Contracts.Agents;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public sealed record DatabaseLoginReferenceResponse(string Reference);

public static class DatabaseCredentialEndpoints
{
    public static IEndpointRouteBuilder MapDatabaseCredentialEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/agent/database-credentials")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .MapPost("", ResolveAsync).WithMetadata(new RequestSizeLimitAttribute(1024));
        endpoints.MapTenantGroup("/agents/{agentId:guid}/database-logins")
            .MapPost("", StoreAsync).WithMetadata(new RequestSizeLimitAttribute(4096)).Produces<DatabaseLoginReferenceResponse>();
        return endpoints;
    }

    private static async Task<IResult> StoreAsync(Guid agentId, DatabaseLoginInput? login, ITenantContext tenant, AgentConnectivityQueryService agents, DatabaseCredentialVault vault, CancellationToken cancellationToken)
    {
        if (await agents.GetAsync(tenant.TenantId!, new AgentId(agentId), cancellationToken) is null) return Results.NotFound();
        if (login is null) return Results.BadRequest(new { error = "invalid_request", field = "databaseLogin", code = "invalid_value" });
        try { return Results.Ok(new DatabaseLoginReferenceResponse(await vault.StoreAsync(agentId, login, cancellationToken, Guid.NewGuid().ToString("N")))); }
        catch (DatabaseLoginRejectedException) { return Results.BadRequest(new { error = "invalid_request", field = "databaseLogin", code = "invalid_value" }); }
    }

    private static async Task<IResult> ResolveAsync(DatabaseCredentialRequest? request, ICurrentAgent agent, DatabaseCredentialVault vault, CancellationToken cancellationToken)
    {
        var login = await vault.ResolveAsync(agent.Identity!.AgentId.Value, request?.Reference, cancellationToken);
        return login is null ? Results.NotFound(new AgentApiError { Error = "credential_unavailable" }) : Results.Ok(login);
    }
}

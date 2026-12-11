using BackupPlatform.Api.Security;
using BackupPlatform.Contracts.Agents;
using Microsoft.AspNetCore.Http.Connections;

namespace BackupPlatform.Api.Push;

public static class AgentHubEndpoints
{
    public static IEndpointRouteBuilder MapAgentHub(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHub<AgentHub>(AgentPushChannelContract.HubPath, options => options.Transports = HttpTransportType.WebSockets)
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .RequireRateLimiting(AgentRateLimitOptions.Policies.Connect)
            .WithMetadata(new RequiresAgentProtocol());
        return endpoints;
    }
}

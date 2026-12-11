using BackupPlatform.Agents;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Protocol;

namespace BackupPlatform.Api.Security;

public sealed class RequiresAgentProtocol { }

public sealed record AgentProtocolFeature(ProtocolVersion Version);

public sealed class AgentProtocolMiddleware(RequestDelegate next, AgentProtocolGate gate, AgentSecurityOptions options)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<RequiresAgentProtocol>() is null)
        {
            await next(context);
            return;
        }
        var values = context.Request.Headers[AgentProtocolHeader.Name];
        var decision = values.Count > 1 ? gate.Evaluate("multiple") : gate.Evaluate(values.Count == 1 ? values[0] : null);
        if (decision.ToError() is not { } error)
        {
            context.Features.Set(new AgentProtocolFeature(decision.Version!));
            await next(context);
            return;
        }
        var logger = context.RequestServices.GetRequiredService<ILogger<AgentProtocolMiddleware>>();
        logger.LogInformation("Agent request rejected by the protocol gate: {Outcome}, declared {DeclaredProtocol}.",
            decision.Outcome, decision.Version?.ToString() ?? "(none)");
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new AgentApiError
        {
            Error = error.Error,
            Action = error.Action,
            SupportedProtocol = ToWire(options.Protocol),
            Message = decision.Outcome == AgentProtocolOutcome.Malformed
                ? $"{AgentProtocolHeader.Name} must be major.minor."
                : null
        }, context.RequestAborted);
    }

    public static AgentServerProtocol ToWire(ProtocolNegotiationContract protocol) => new()
    {
        Current = protocol.Version.ToString(),
        MinimumSupported = protocol.SupportedVersions.Minimum.ToString(),
        MaximumSupported = protocol.SupportedVersions.Maximum.ToString()
    };
}

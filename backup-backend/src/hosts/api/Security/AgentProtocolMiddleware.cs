using System.Text.Json;
using BackupPlatform.Agents;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Protocol;

namespace BackupPlatform.Api.Security;

public sealed class RequiresAgentProtocol { }

public sealed class CompletesBackupAttempt { }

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
        await EndRefusedBackupAsync(context, error.Action == AgentErrorActions.WaitForServerUpgrade
            ? BackupFailureCodes.ServerOutdated : BackupFailureCodes.ResultRefused);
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

    private static async Task EndRefusedBackupAsync(HttpContext context, string reason)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<CompletesBackupAttempt>() is null
            || context.RequestServices.GetRequiredService<ICurrentAgent>().Identity is not { } identity
            || !Guid.TryParse(context.Request.RouteValues["attemptId"]?.ToString(), out var attemptId)
            || !context.Request.HasJsonContentType()) return;
        BackupTaskLeaseRequest? request;
        try { request = await context.Request.ReadFromJsonAsync<BackupTaskLeaseRequest>(context.RequestAborted); }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            context.RequestServices.GetRequiredService<ILogger<AgentProtocolMiddleware>>()
                .LogWarning("Refused backup attempt {AttemptId} could not be ended: its report is unreadable ({ExceptionType}).", attemptId, exception.GetType().Name);
            return;
        }
        if (request is null) return;
        await context.RequestServices.GetRequiredService<BackupOrchestrator>()
            .EndRefusedAsync(identity, attemptId, request.LeaseToken, reason, context.RequestAborted);
    }

    public static AgentServerProtocol ToWire(ProtocolVersion protocol) => new()
    {
        Current = protocol.ToString()
    };
}

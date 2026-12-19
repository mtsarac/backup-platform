using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Infrastructure.Persistence;

namespace BackupPlatform.Api.Storage;

internal interface IAccessGrantAuditor
{
    Task IssuedAsync(ScopedAccessGrant grant, CancellationToken cancellationToken);

    Task RefusedAsync(AccessGrantRefusal refusal, CancellationToken cancellationToken);
}

internal sealed class AccessGrantAuditor(DbContextOptions<PlatformDbContext> options, TimeProvider time) : IAccessGrantAuditor
{
    public Task IssuedAsync(ScopedAccessGrant grant, CancellationToken cancellationToken) =>
        RecordAsync(grant.Audit, cancellationToken);

    public Task RefusedAsync(AccessGrantRefusal refusal, CancellationToken cancellationToken) =>
        RecordAsync(refusal.Audit, cancellationToken);

    private async Task RecordAsync(AccessGrantAudit audit, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        context.RecordAudit(AuditEvent.Record(
            time.GetUtcNow(), UserId.System, AuditActorKind.System,
            audit.RefusalReason is null ? AuditActions.AgentAccessGrantIssued : AuditActions.AgentAccessGrantRefused,
            audit.TenantId, "agent_access_grant", audit.TargetId,
            new Dictionary<string, object?>
            {
                ["agentId"] = audit.AgentId?.ToString("D"),
                ["operation"] = audit.Operation.ToString(),
                ["destinationConnectionId"] = audit.DestinationConnectionId?.ToString("D"),
                ["runId"] = audit.RunId?.ToString("D"),
                ["operationId"] = audit.OperationId?.ToString("D"),
                ["expiresAt"] = audit.ExpiresAt,
                ["reason"] = audit.RefusalReason?.ToString()
            }));
        await context.SaveChangesAsync(cancellationToken);
    }
}

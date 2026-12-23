using BackupPlatform.Agents.Credentials;
using BackupPlatform.Application.Agents;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Agents;

public sealed class PostgreSqlAgentRegistryStore(DbContextOptions<PlatformDbContext> options) : IAgentRegistryStore
{
    public async Task<AgentCredentialRecord?> FindCredentialAsync(Guid credentialId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var row = await (from credential in context.AgentCredentials.AsNoTracking()
                         join agent in context.Agents.AsNoTracking() on credential.AgentId equals agent.Id
                         where credential.Id == credentialId
                         select new { Credential = credential, agent.Status, agent.CredentialGeneration, agent.TenantId, agent.CertificateBound })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : new AgentCredentialRecord(row.Credential, row.Status, row.CredentialGeneration, row.TenantId, row.CertificateBound);
    }

    public async Task BindCertificateAsync(TenantId tenantId, AgentId agentId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await context.Agents
            .Where(row => row.Id == agentId && row.TenantId == tenantId && !row.CertificateBound
                && (row.Status == AgentStatus.Active || row.Status == AgentStatus.Disabled))
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.CertificateBound, true), cancellationToken);
    }

    public async Task RecordCertificateIssuedAsync(TenantId tenantId, AgentId agentId, Guid credentialId, string serialNumber, DateTimeOffset expiresAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var agent = await context.Agents.SingleAsync(row => row.Id == agentId && row.TenantId == tenantId, cancellationToken);
        var credential = await context.AgentCredentials.SingleAsync(
            row => row.Id == credentialId && row.AgentId == agentId && row.TenantId == tenantId, cancellationToken);
        if (credential.Status == AgentCredentialStatus.Pending)
        {
            agent.RecordPendingCertificate(expiresAt, now, credential.Id);
        }
        else
        {
            agent.BindCertificate();
            agent.RecordCertificate(expiresAt, now);
        }
        context.RecordAudit(AuditEvent.Record(
            now, UserId.System, AuditActorKind.System, AuditActions.AgentCertificateIssued, tenantId,
            "agent", agentId.ToString(), new Dictionary<string, object?> { ["serialNumber"] = serialNumber, ["credentialGeneration"] = credential.Generation }));
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<RotationBeginCommit> BeginRotationAsync(
        AgentIdentity caller, DateTimeOffset now, TimeSpan pendingLifetime, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var state = await LoadLockedAsync(context, caller.TenantId, caller.AgentId, cancellationToken);
        if (state is null)
        {
            return new RotationBeginCommit(RotationBeginOutcome.NotAuthorized, null, null);
        }
        var decision = AgentCredentialRotation.EvaluateBegin(state.Agent, state.Credentials, caller.CredentialId);
        if (decision.Outcome != RotationBeginOutcome.Ready)
        {
            return new RotationBeginCommit(decision.Outcome, null, null);
        }
        if (decision.ReplacedPending is { } replaced)
        {
            replaced.Revoke(AgentCredentialRevocationReason.RotationReplaced, now);
            state.Agent.ClearPendingCertificate();
            await context.SaveChangesAsync(cancellationToken);
        }
        var issued = AgentCredential.IssuePending(state.Agent.Id, state.Agent.TenantId, decision.NextGeneration, now, pendingLifetime);
        context.AgentCredentials.Add(issued.Credential);
        context.RecordAudit(AuditEvent.Record(
            now, UserId.System, AuditActorKind.System, AuditActions.AgentCredentialRotationStarted, caller.TenantId,
            "agent", caller.AgentId.ToString(),
            new Dictionary<string, object?>
            {
                ["credentialGeneration"] = decision.NextGeneration,
                ["pendingCredentialId"] = issued.Credential.Id.ToString("D"),
                ["replacedPending"] = decision.ReplacedPending is not null,
                ["result"] = "pending"
            }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RotationBeginCommit(RotationBeginOutcome.Ready, issued, decision.ReplacedPending?.Id);
    }

    public async Task<RotationConfirmCommit> ConfirmRotationAsync(AgentIdentity caller, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var state = await LoadLockedAsync(context, caller.TenantId, caller.AgentId, cancellationToken);
        if (state is null)
        {
            return new RotationConfirmCommit(RotationConfirmOutcome.NotAuthorized, 0, null);
        }
        var decision = AgentCredentialRotation.EvaluateConfirm(state.Agent, state.Credentials, caller.CredentialId, now);
        switch (decision.Outcome)
        {
            case RotationConfirmOutcome.Activate:
                if (decision.Superseded is { } superseded)
                {
                    superseded.Revoke(AgentCredentialRevocationReason.Superseded, now);
                    await context.SaveChangesAsync(cancellationToken);
                }
                decision.Pending!.Activate(now);
                state.Agent.RecordCredentialRotation();
                state.Agent.PromotePendingCertificate(decision.Pending!.Id);
                context.RecordAudit(AuditEvent.Record(
                    now, UserId.System, AuditActorKind.System, AuditActions.AgentCredentialRotationConfirmed, caller.TenantId,
                    "agent", caller.AgentId.ToString(),
                    new Dictionary<string, object?>
                    {
                        ["credentialGeneration"] = state.Agent.CredentialGeneration,
                        ["activatedCredentialId"] = decision.Pending!.Id.ToString("D"),
                        ["supersededCredentialId"] = decision.Superseded?.Id.ToString("D"),
                        ["result"] = "confirmed"
                    }));
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new RotationConfirmCommit(decision.Outcome, state.Agent.CredentialGeneration, decision.Superseded?.Id);
            case RotationConfirmOutcome.AlreadyConfirmed:
                return new RotationConfirmCommit(decision.Outcome, state.Agent.CredentialGeneration, null);
            default:
                return new RotationConfirmCommit(decision.Outcome, 0, null);
        }
    }

    public async Task<AgentRevocationCommit?> RevokeAgentAsync(TenantId tenantId, AgentId agentId, UserId? actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var state = await LoadLockedAsync(context, tenantId, agentId, cancellationToken);
        if (state is null)
        {
            return null;
        }
        if (state.Agent.Status == AgentStatus.Revoked)
        {
            return new AgentRevocationCommit(false, 0);
        }
        foreach (var credential in state.Credentials)
        {
            credential.Revoke(AgentCredentialRevocationReason.AgentRevoked, now);
        }
        state.Agent.Revoke();
        var jobs = await context.BackupJobs.Where(job => job.TenantId == tenantId && job.AgentId == agentId && job.Enabled).ToListAsync(cancellationToken);
        foreach (var job in jobs)
        {
            job.Disable();
            BackupAudit.AddJobEvent(context, job, actor, now, AuditActions.BackupJobDisabled);
            await BackupAudit.CancelWaitingRunsOfDisabledJobAsync(context, job, true, actor, now, cancellationToken);
        }
        context.RecordAudit(AuditEvent.Record(
            now, actor ?? UserId.System, actor is null ? AuditActorKind.System : AuditActorKind.UserAdmin,
            AuditActions.AgentRevoked, tenantId, "agent", agentId.ToString(),
            new Dictionary<string, object?> { ["credentialsRevoked"] = state.Credentials.Count, ["jobsDisabled"] = jobs.Count, ["result"] = "revoked" }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AgentRevocationCommit(true, state.Credentials.Count);
    }

    private static async Task<LockedAgent?> LoadLockedAsync(
        PlatformDbContext context, TenantId tenantId, AgentId agentId, CancellationToken cancellationToken)
    {
        var tenant = tenantId.Value;
        var agentValue = agentId.Value;
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM agents WHERE \"Id\" = {agentValue} AND \"TenantId\" = {tenant} FOR UPDATE", cancellationToken);
        var agent = await context.Agents.SingleOrDefaultAsync(row => row.Id == agentId && row.TenantId == tenantId, cancellationToken);
        if (agent is null)
        {
            return null;
        }
        var credentials = await context.AgentCredentials
            .Where(row => row.AgentId == agentId && row.TenantId == tenantId && row.Status != AgentCredentialStatus.Revoked)
            .ToListAsync(cancellationToken);
        return new LockedAgent(agent, credentials);
    }

    private sealed record LockedAgent(Agent Agent, List<AgentCredential> Credentials);
}

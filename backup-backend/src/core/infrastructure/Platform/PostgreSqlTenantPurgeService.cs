#pragma warning disable EF1002
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace BackupPlatform.Infrastructure.Platform;

public sealed class PostgreSqlTenantPurgeService(DbContextOptions<PlatformDbContext> options, ISecretStore secrets, ISecretCiphertextRepository secretNames) : ITenantPurgeService
{
    private sealed class Edge
    {
        public string Child { get; set; } = null!;
        public string Parent { get; set; } = null!;
    }

    private const string Retained = "audit_events";

    public async Task<TenantPurgeOutcome> CompleteAsync(TenantId tenantId, string? confirmation, bool force, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM tenants WHERE \"Id\" = {tenantId.Value} FOR UPDATE", cancellationToken);
        var tenant = await context.Tenants.SingleOrDefaultAsync(row => row.Id == tenantId, cancellationToken);
        if (tenant is null) return TenantPurgeOutcome.TenantNotFound;
        if (!string.Equals(tenant.Name, confirmation, StringComparison.Ordinal)) return TenantPurgeOutcome.ConfirmationMismatch;
        if (tenant.DeletionRequestedAt is null) return TenantPurgeOutcome.NotDeleting;
        if (await context.BackupReplicas.AnyAsync(r => r.TenantId == tenantId && r.Status != BackupReplicaStatus.Deleted && (!force || r.DeleteAbandonedAt == null), cancellationToken))
            return TenantPurgeOutcome.ReplicasPending;

        var references = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sql in new[] { "storage_connections", "notification_channels" })
        {
            references.UnionWith(await SecretReferencesAsync(context, sql, tenantId, cancellationToken));
        }
        var wrapKeyReferences = await SecretReferencesAsync(context, "tenant_wrap_keys", tenantId, cancellationToken);
        foreach (var agentId in await context.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM agents WHERE \"TenantId\" = {tenantId.Value}").ToListAsync(cancellationToken))
        {
            try { references.UnionWith(await secretNames.ListAsync($"dbc-{agentId:N}-", cancellationToken)); }
            catch (Exception exception) when (exception is not OperationCanceledException) { return TenantPurgeOutcome.SecretsUnverifiable; }
        }

        foreach (var reference in wrapKeyReferences) await secrets.DestroyAsync(new SecretReference(reference), cancellationToken);
        foreach (var reference in references) await secrets.DeleteAsync(new SecretReference(reference), cancellationToken);

        var users = await context.Database.SqlQuery<Guid>($"""
            SELECT m."UserId" AS "Value" FROM tenant_memberships m
            WHERE m."TenantId" = {tenantId.Value}
              AND NOT EXISTS (SELECT 1 FROM tenant_memberships o WHERE o."UserId" = m."UserId" AND o."TenantId" <> {tenantId.Value})
              AND NOT EXISTS (SELECT 1 FROM users u WHERE u."Id" = m."UserId" AND u."Role" = 1)
            """).ToListAsync(cancellationToken);

        var tenantTables = await Tables(context, "TenantId", cancellationToken);
        tenantTables.Remove(Retained);
        tenantTables.Remove("tenants");
        var edges = await context.Database.SqlQuery<Edge>($"""
            SELECT cl.relname AS "Child", pl.relname AS "Parent" FROM pg_constraint c
            JOIN pg_class cl ON cl.oid = c.conrelid JOIN pg_class pl ON pl.oid = c.confrelid
            WHERE c.contype = 'f' AND cl.relnamespace = current_schema()::regnamespace
            """).ToListAsync(cancellationToken);
        var remaining = new HashSet<string>(tenantTables, StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            var ready = remaining.Where(table => !edges.Any(edge => edge.Parent == table && edge.Child != table && remaining.Contains(edge.Child))).ToList();
            if (ready.Count == 0) throw new InvalidOperationException("Tenant tables have a foreign key cycle.");
            foreach (var table in ready)
            {
                await context.Database.ExecuteSqlRawAsync($"DELETE FROM \"{table}\" WHERE \"TenantId\" = {{0}}", [tenantId.Value], cancellationToken);
                remaining.Remove(table);
            }
        }

        if (users.Count > 0)
        {
            var userTables = await Tables(context, "UserId", cancellationToken);
            userTables.ExceptWith(tenantTables);
            userTables.Remove(Retained);
            userTables.Remove("users");
            foreach (var table in userTables)
                await context.Database.ExecuteSqlRawAsync($"DELETE FROM \"{table}\" WHERE \"UserId\" = ANY({{0}})", [users.ToArray()], cancellationToken);
            foreach (var userId in users) await RemoveOrTombstoneAsync(context, transaction, userId, cancellationToken);
        }

        await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tenants WHERE \"Id\" = {tenantId.Value}", cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, "tenant.deleted", tenantId, "tenant", tenantId.Value.ToString("D"),
            new Dictionary<string, object?> { ["name"] = tenant.Name, ["forced"] = force, ["secretsRemoved"] = references.Count + wrapKeyReferences.Count, ["accountsRemoved"] = users.Count }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TenantPurgeOutcome.Completed;
    }

    private static async Task<List<string>> SecretReferencesAsync(PlatformDbContext context, string table, TenantId tenantId, CancellationToken cancellationToken) =>
        await context.Database.SqlQueryRaw<string>(
            $"SELECT \"SecretReference\" AS \"Value\" FROM {table} WHERE \"TenantId\" = {{0}} AND \"SecretReference\" IS NOT NULL", tenantId.Value).ToListAsync(cancellationToken);

    private static async Task<HashSet<string>> Tables(PlatformDbContext context, string column, CancellationToken cancellationToken) =>
        [.. await context.Database.SqlQueryRaw<string>(
            "SELECT DISTINCT c.table_name AS \"Value\" FROM information_schema.columns c JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name " +
            "WHERE c.table_schema = current_schema() AND t.table_type = 'BASE TABLE' AND c.column_name = {0}", column).ToListAsync(cancellationToken)];

    private static async Task RemoveOrTombstoneAsync(PlatformDbContext context, IDbContextTransaction transaction, Guid userId, CancellationToken cancellationToken)
    {
        await transaction.CreateSavepointAsync("account", cancellationToken);
        try
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {userId}", cancellationToken);
            await transaction.ReleaseSavepointAsync("account", cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation)
        {
            await transaction.RollbackToSavepointAsync("account", cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE users SET "DisplayName" = 'Deleted account', "IsManuallyDisabled" = true, "IsSecurityDisabled" = false, "IsNoMembershipDisabled" = true,
                                 "ManualDisableReason" = 'tenant_deleted'
                WHERE "Id" = {userId}
                """, cancellationToken);
        }
    }
}

using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace BackupPlatform.Infrastructure.Discovery;

internal static class DiscoveryStoreShared
{
    private const string LockAgentSql = """
        SELECT "Id" AS "Value" FROM agents WHERE "Id" = @agent AND "TenantId" = @tenant FOR NO KEY UPDATE
        """;

    internal static async Task<bool> LockAgentAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, CancellationToken cancellationToken)
    {
        var locked = await context.Database.SqlQueryRaw<Guid>(LockAgentSql,
            new NpgsqlParameter("agent", NpgsqlDbType.Uuid) { Value = agentId.Value },
            new NpgsqlParameter("tenant", NpgsqlDbType.Uuid) { Value = tenantId.Value })
            .ToListAsync(cancellationToken);
        return locked.Count != 0;
    }
}

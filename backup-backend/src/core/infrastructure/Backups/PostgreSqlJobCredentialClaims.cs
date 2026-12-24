using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal sealed class JobCredentialClaimRecord
{
    public string Reference { get; set; } = null!;
    public DateTimeOffset ClaimedAt { get; set; }
}

public sealed class PostgreSqlJobCredentialClaims(DbContextOptions<Persistence.PlatformDbContext> options) : IJobCredentialClaims
{
    public async Task ClaimAsync(string reference, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Persistence.PlatformOperationsDbContext.Create(options);
        var at = now.ToUniversalTime();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO job_credential_claims ("Reference", "ClaimedAt") VALUES ({reference}, {at})
            ON CONFLICT ("Reference") DO UPDATE SET "ClaimedAt" = EXCLUDED."ClaimedAt"
            """, cancellationToken);
    }

    private static Task<bool> IsUsedByOpenRunAsync(Persistence.PlatformDbContext context, string reference, CancellationToken cancellationToken) =>
        context.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM backup_runs WHERE "Configuration"->>'DatabaseCredentialReference' = {reference}
                AND "Status" NOT IN ({(int)BackupStatus.Succeeded}, {(int)BackupStatus.Failed}, {(int)BackupStatus.Cancelled}, {(int)BackupStatus.AgentLost})) AS "Value"
            """).SingleAsync(cancellationToken);

    public async Task ReleaseAsync(string reference, CancellationToken cancellationToken)
    {
        await using var context = Persistence.PlatformOperationsDbContext.Create(options);
        await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM job_credential_claims WHERE \"Reference\" = {reference}", cancellationToken);
    }

    public async Task<int> SweepStaleAsync(DateTimeOffset olderThan, int limit, Func<string, CancellationToken, Task> deleteCredential, CancellationToken cancellationToken)
    {
        await using var context = Persistence.PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var cutoff = olderThan.ToUniversalTime();
        var stale = await context.Database.SqlQuery<string>($"""
            SELECT "Reference" AS "Value" FROM job_credential_claims WHERE "ClaimedAt" < {cutoff} ORDER BY "ClaimedAt" LIMIT {limit} FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);
        var removed = 0;
        foreach (var reference in stale)
        {
            if (!await StoredLogins.IsReferencedAsync(context, reference, cancellationToken))
            {
                if (await IsUsedByOpenRunAsync(context, reference, cancellationToken))
                {
                    await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE job_credential_claims SET \"ClaimedAt\" = {cutoff} WHERE \"Reference\" = {reference}", cancellationToken);
                    continue;
                }
                await deleteCredential(reference, cancellationToken);
                removed++;
            }
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM job_credential_claims WHERE \"Reference\" = {reference}", cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return removed;
    }
}

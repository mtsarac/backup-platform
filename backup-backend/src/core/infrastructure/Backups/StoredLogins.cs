using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal static class StoredLogins
{
    private const string VaultPrefix = "dbc-";

    internal static async Task<bool> HoldAsync(Persistence.PlatformDbContext platform, string? reference, CancellationToken cancellationToken)
    {
        if (reference?.StartsWith(VaultPrefix, StringComparison.Ordinal) != true) return true;
        var claimed = await platform.Database.SqlQuery<string>(
            $"""SELECT "Reference" AS "Value" FROM job_credential_claims WHERE "Reference" = {reference} FOR UPDATE""").ToListAsync(cancellationToken);
        return claimed.Count > 0 || await IsReferencedAsync(platform, reference, cancellationToken);
    }

    internal static Task<bool> IsReferencedAsync(Persistence.PlatformDbContext platform, string reference, CancellationToken cancellationToken) =>
        platform.Database.SqlQuery<bool>($"""
            SELECT (EXISTS (SELECT 1 FROM backup_jobs WHERE "Configuration"->>'DatabaseCredentialReference' = {reference})
                 OR EXISTS (SELECT 1 FROM restore_operations WHERE "TargetCredentialReference" = {reference})
                 OR EXISTS (SELECT 1 FROM discovery_instances WHERE "CredentialReference" = {reference})) AS "Value"
            """).SingleAsync(cancellationToken);
}

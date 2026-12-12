using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Backups;

internal static class StorageSecretReauthorizationMarker
{
    public static async Task<bool> MarkAsync(DbContextOptions<PlatformDbContext> options, StorageConnection expected)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var db = PlatformOperationsDbContext.Create(options);
            await using var transaction = await db.Database.BeginTransactionAsync(timeout.Token);
            await GoogleDriveOAuthService.LockOwnerAsync(db, expected.TenantId, timeout.Token);
            var current = await db.StorageConnections.SingleOrDefaultAsync(
                row => row.TenantId == expected.TenantId && row.Id == expected.Id, timeout.Token);
            if (current is null || current.SecretReference != expected.SecretReference
                || current.SecretUpdatedAt != expected.SecretUpdatedAt)
                return false;
            if (current.Configuration.GetValueOrDefault("reauthorizationRequired") == "true")
                return true;
            current.Reconfigure(new Dictionary<string, string>(current.Configuration, StringComparer.Ordinal)
            {
                ["reauthorizationRequired"] = "true"
            }, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(timeout.Token);
            await transaction.CommitAsync(timeout.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static StorageException Undecryptable() =>
        new(StorageFailureKind.AuthenticationFailed,
            "The stored storage credentials cannot be decrypted (the encryption key ring may have been lost or replaced). Re-enter the credentials or reauthorize the connection.");
}

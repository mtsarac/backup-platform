namespace BackupPlatform.Domain.Backups;

/// <summary>What remains of a backup the platform deleted: identity, size, times and the reason, never its content.</summary>
public sealed class BackupDeletionRecord
{
    public const string SubscriptionExpired = "subscription_expired";

    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid JobId { get; init; }
    public Guid ArtifactId { get; init; }
    public long SizeBytes { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset DeletedAt { get; init; }
    public string Reason { get; init; } = SubscriptionExpired;
}

namespace BackupPlatform.BackupProviders.Abstractions.Database;

public enum DatabaseAvailability
{
    Unknown = 0,
    Online,
    Unavailable
}

public sealed record DatabaseInstanceInfo(
    DatabaseEngineId Engine,
    string ServerName,
    string? InstanceName,
    string? Version,
    string? Edition,
    string? HostPlatform);

public sealed record DatabaseInfo(
    string Name,
    bool IsSystem,
    DatabaseAvailability Availability,
    DatabaseCapabilitySet Capabilities,
    string? RecoveryModel = null);

public sealed record DatabaseInstanceDiscovery(
    DatabaseInstanceInfo Instance,
    DatabaseCapabilitySet Capabilities,
    IReadOnlyList<DatabaseInfo> Databases);

public interface IDatabaseBackupProvider
{
    DatabaseEngineId Engine { get; }

    Task<DatabaseInstanceDiscovery> DiscoverAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        CancellationToken cancellationToken);

    Task<BackupPreCheckReport> PreCheckFullBackupAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        FullBackupPreCheckRequest request,
        CancellationToken cancellationToken);

    Task<FullBackupResult> ExecuteFullBackupAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        FullBackupRequest request,
        IProgress<BackupProgress>? progress,
        CancellationToken cancellationToken);
}

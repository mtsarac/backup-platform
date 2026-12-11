using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.BackupProviders.PostgreSql;

public static class PostgreSqlCapabilityIds
{
    public static DatabaseCapabilityId FullBackup { get; } = new("postgres.backup.full");
    public static DatabaseCapabilityId BackupCompression { get; } = new("postgres.backup.compression");

    public static DatabaseCapabilityId BackupChecksum { get; } = new("postgres.backup.checksum");

    public static DatabaseCapabilityId CopyOnly { get; } = new("postgres.backup.copy-only");

    public static DatabaseCapabilityId DifferentialBackup { get; } = new("postgres.backup.differential");
    public static DatabaseCapabilityId IncrementalBackup { get; } = new("postgres.backup.incremental");
    public static DatabaseCapabilityId WalArchiving { get; } = new("postgres.backup.wal");

    public static DatabaseCapabilityId RestoreFull { get; } = new("postgres.restore.full");
    public static DatabaseCapabilityId RestorePrecheck { get; } = new("postgres.restore.precheck");
    public static DatabaseCapabilityId RestoreDiscovery { get; } = new("postgres.restore.discovery");
    public static DatabaseCapabilityId RestoreVerify { get; } = new("postgres.restore.verify");

    internal static bool IsBackupCapability(DatabaseCapabilityId id) => id.Value.StartsWith("postgres.backup.", StringComparison.Ordinal);
}

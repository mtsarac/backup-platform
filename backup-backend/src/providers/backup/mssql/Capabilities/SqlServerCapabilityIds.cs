using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.BackupProviders.MSSQL.Capabilities;

public static class SqlServerCapabilityIds
{
    public static DatabaseCapabilityId FullBackup { get; } = new("mssql.backup.full");
    public static DatabaseCapabilityId DifferentialBackup { get; } = new("mssql.backup.differential");
    public static DatabaseCapabilityId LogBackup { get; } = new("mssql.backup.log");
    public static DatabaseCapabilityId BackupCompression { get; } = new("mssql.backup.compression");
    public static DatabaseCapabilityId BackupChecksum { get; } = new("mssql.backup.checksum");
    public static DatabaseCapabilityId CopyOnly { get; } = new("mssql.backup.copy-only");
    public static DatabaseCapabilityId BackupEncryption { get; } = new("mssql.backup.encryption");
    public static DatabaseCapabilityId TransparentDataEncryption { get; } = new("mssql.tde");
    public static DatabaseCapabilityId RestoreVerifyOnly { get; } = new("mssql.restore.verify-only");

    public static DatabaseCapabilityId RestoreDatabase { get; } = new("mssql.restore.database");

    internal static bool IsBackupCapability(DatabaseCapabilityId id) => id.Value.StartsWith("mssql.backup.", StringComparison.Ordinal);
}

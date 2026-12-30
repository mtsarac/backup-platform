using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal static class SqlServerBackupTypes
{
    private static readonly SqlServerBackupType[] Registered =
    [
        new(DatabaseBackupType.Full),
        new(DatabaseBackupType.Differential),
        new(DatabaseBackupType.TransactionLog)
    ];

    public static SqlServerBackupType For(DatabaseBackupType type) =>
        Registered.FirstOrDefault(item => item.Type == type)
        ?? throw new ArgumentOutOfRangeException(nameof(type), type, "No SQL Server execution path is registered for this backup type.");
}

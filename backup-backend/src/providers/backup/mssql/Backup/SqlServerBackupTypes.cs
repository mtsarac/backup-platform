using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal static class SqlServerBackupTypes
{
    private static readonly Dictionary<DatabaseBackupType, ISqlServerBackupType> Registered =
        new ISqlServerBackupType[] { new SqlServerFullBackupType(), new SqlServerDifferentialBackupType(), new SqlServerLogBackupType() }.ToDictionary(type => type.Type);

    public static IReadOnlyCollection<ISqlServerBackupType> RegisteredTypes => Registered.Values;

    public static ISqlServerBackupType For(DatabaseBackupType type) =>
        Registered.TryGetValue(type, out var operations)
            ? operations
            : throw new ArgumentOutOfRangeException(nameof(type), type, "No SQL Server execution path is registered for this backup type.");
}

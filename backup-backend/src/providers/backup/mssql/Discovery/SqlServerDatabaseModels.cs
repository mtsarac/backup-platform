namespace BackupPlatform.BackupProviders.MSSQL.Discovery;

public enum SqlServerDatabaseState
{
    Unknown = 0,
    Online,
    Restoring,
    Recovering,
    RecoveryPending,
    Suspect,
    Emergency,
    Offline
}

public enum SqlServerRecoveryModel
{
    Unknown = 0,
    Simple,
    Full,
    BulkLogged
}

public enum SqlServerUserAccess
{
    Unknown = 0,
    MultiUser,
    SingleUser,
    RestrictedUser
}

public enum SqlServerSystemDatabase
{
    None = 0,
    Master,
    Tempdb,
    Model,
    Msdb
}

public enum SqlServerHostPlatform
{
    Unknown = 0,
    Windows,
    Linux
}

public enum SqlServerBackupPermission
{
    Unknown = 0,
    Granted,
    Denied
}

public sealed record SqlServerInstanceInfo(
    string ServerName,
    string? MachineName,
    string? InstanceName,
    SqlServerVersion? Version,
    string? RawProductVersion,
    string? ProductLevel,
    string? ProductUpdateLevel,
    SqlServerEdition Edition,
    SqlServerHostPlatform HostPlatform,
    string? DefaultBackupDirectory);

public sealed record SqlServerDatabaseInfo(
    int DatabaseId,
    string Name,
    SqlServerDatabaseState State,
    int? StateCode,
    SqlServerUserAccess UserAccess,
    SqlServerRecoveryModel RecoveryModel,
    SqlServerCompatibilityLevel? CompatibilityLevel,
    SqlServerSystemDatabase SystemDatabase,
    bool IsReadOnly,
    bool? IsTransparentDataEncrypted,
    bool IsSnapshot,
    string? RecoveryModelDescription = null)
{
    public bool IsSystem => SystemDatabase != SqlServerSystemDatabase.None;
}

public sealed record SqlServerInstanceDiscovery(
    SqlServerInstanceInfo Instance,
    IReadOnlyList<SqlServerDatabaseInfo> Databases);

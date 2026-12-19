using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Discovery;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal sealed record SqlServerBackupContext(
    string DatabaseName,
    DatabaseServerPath ServerFile,
    SqlServerInstanceInfo Instance,
    SqlServerDatabaseInfo Database,
    DatabaseCapabilitySet Capabilities,
    SqlServerOptionResolution Options);

internal sealed record SqlServerBackupTypeFailure(string ReasonCode, string Message);

internal interface ISqlServerBackupType
{
    DatabaseBackupType Type { get; }

    string BuildCommand(SqlServerBackupContext context);

    SqlServerBackupTypeFailure? PreCheck(SqlServerBackupContext context);

    DatabaseBackupSource HeaderMetadata(SqlServerBackupContext context);
}

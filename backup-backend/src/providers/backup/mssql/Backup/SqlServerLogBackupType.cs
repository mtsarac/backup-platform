using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Capabilities;
using BackupPlatform.BackupProviders.MSSQL.Discovery;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal sealed class SqlServerLogBackupType : ISqlServerBackupType
{
    public DatabaseBackupType Type => DatabaseBackupType.TransactionLog;

    public string BuildCommand(SqlServerBackupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return SqlServerBackupCommandBuilder.BuildLogBackup(
            context.DatabaseName, context.ServerFile, context.Options.Outcome.Applied, context.Options.CompressionCapabilitySupported, stats: true);
    }

    public SqlServerBackupTypeFailure? PreCheck(SqlServerBackupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Database.State != SqlServerDatabaseState.Online)
        {
            return new SqlServerBackupTypeFailure(SqlServerBackupReasons.DatabaseNotOnline, "The database is not online and cannot be backed up.");
        }

        var support = context.Capabilities.SupportOf(SqlServerCapabilityIds.LogBackup);
        if (support != DatabaseCapabilitySupport.Supported)
        {
            if (context.Database.RecoveryModel == SqlServerRecoveryModel.Simple)
            {
                return new SqlServerBackupTypeFailure(SqlServerBackupReasons.RecoveryModelSimple,
                    "Transaction log backups need the FULL or BULK_LOGGED recovery model. The database is in SIMPLE recovery, so no log backup was taken.");
            }

            if (context.Database.RecoveryModel == SqlServerRecoveryModel.Unknown)
            {
                return new SqlServerBackupTypeFailure(SqlServerBackupReasons.RecoveryModelUnknown,
                    "The recovery model could not be read, so a transaction log backup was refused. A connected server can report it; check the connection and the login's permissions.");
            }

            return new SqlServerBackupTypeFailure(SqlServerBackupReasons.BackupNotSupported,
                support == DatabaseCapabilitySupport.Unknown
                    ? "Whether this server edition supports transaction log backups could not be confirmed, so the log backup was refused."
                    : "A transaction log backup of this database is not supported.");
        }

        if (context.Options.UnsupportedRequired.Count > 0)
        {
            return new SqlServerBackupTypeFailure(SqlServerBackupReasons.RequiredOptionUnsupported,
                $"A required backup option is not supported here: {string.Join(", ", context.Options.UnsupportedRequired)}.");
        }

        return null;
    }

    public DatabaseBackupSource HeaderMetadata(SqlServerBackupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return SqlServerInstanceInfoMapping.ToBackupSource(context.Instance, context.Database);
    }
}

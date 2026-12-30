using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Capabilities;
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

internal sealed class SqlServerBackupType(DatabaseBackupType type)
{
    public DatabaseBackupType Type { get; } = type;

    public string BuildCommand(SqlServerBackupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Type switch
        {
            DatabaseBackupType.Full => SqlServerBackupCommandBuilder.BuildFullBackup(
                context.DatabaseName, context.ServerFile, context.Options.Outcome.Applied, context.Options.CompressionCapabilitySupported, stats: true),
            DatabaseBackupType.Differential => SqlServerBackupCommandBuilder.BuildDifferentialBackup(
                context.DatabaseName, context.ServerFile, context.Options.Outcome.Applied, context.Options.CompressionCapabilitySupported, stats: true),
            DatabaseBackupType.TransactionLog => SqlServerBackupCommandBuilder.BuildLogBackup(
                context.DatabaseName, context.ServerFile, context.Options.Outcome.Applied, context.Options.CompressionCapabilitySupported, stats: true),
            _ => throw new ArgumentOutOfRangeException(nameof(Type), Type, null)
        };
    }

    public SqlServerBackupTypeFailure? PreCheck(SqlServerBackupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Database.State != SqlServerDatabaseState.Online)
        {
            return new SqlServerBackupTypeFailure(SqlServerBackupReasons.DatabaseNotOnline, "The database is not online and cannot be backed up.");
        }

        if (Type == DatabaseBackupType.TransactionLog)
        {
            if (LogPreCheck(context) is { } logFailure) return logFailure;
        }
        else if (Type switch
        {
            DatabaseBackupType.Full => context.Capabilities.SupportOf(SqlServerCapabilityIds.FullBackup) == DatabaseCapabilitySupport.Unsupported,
            DatabaseBackupType.Differential => context.Capabilities.SupportOf(SqlServerCapabilityIds.DifferentialBackup) == DatabaseCapabilitySupport.Unsupported,
            _ => false
        })
        {
            return new SqlServerBackupTypeFailure(SqlServerBackupReasons.BackupNotSupported,
                Type == DatabaseBackupType.Full ? "A full backup of this database is not supported." : "A differential backup of this database is not supported.");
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

    private static SqlServerBackupTypeFailure? LogPreCheck(SqlServerBackupContext context)
    {
        var support = context.Capabilities.SupportOf(SqlServerCapabilityIds.LogBackup);
        if (support == DatabaseCapabilitySupport.Supported) return null;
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
}

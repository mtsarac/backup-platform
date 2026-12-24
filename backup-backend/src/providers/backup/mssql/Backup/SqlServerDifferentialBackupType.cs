using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Capabilities;
using BackupPlatform.BackupProviders.MSSQL.Discovery;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal sealed class SqlServerDifferentialBackupType : ISqlServerBackupType
{
    public DatabaseBackupType Type => DatabaseBackupType.Differential;

    public string BuildCommand(SqlServerBackupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return SqlServerBackupCommandBuilder.BuildDifferentialBackup(
            context.DatabaseName, context.ServerFile, context.Options.Outcome.Applied, context.Options.CompressionCapabilitySupported, stats: true);
    }

    public SqlServerBackupTypeFailure? PreCheck(SqlServerBackupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Database.State != SqlServerDatabaseState.Online)
        {
            return new SqlServerBackupTypeFailure(SqlServerBackupReasons.DatabaseNotOnline, "The database is not online and cannot be backed up.");
        }

        if (context.Capabilities.SupportOf(SqlServerCapabilityIds.DifferentialBackup) == DatabaseCapabilitySupport.Unsupported)
        {
            return new SqlServerBackupTypeFailure(SqlServerBackupReasons.BackupNotSupported, "A differential backup of this database is not supported.");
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

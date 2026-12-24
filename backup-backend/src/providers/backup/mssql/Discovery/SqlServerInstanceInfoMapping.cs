using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.BackupProviders.MSSQL.Discovery;

internal static class SqlServerInstanceInfoMapping
{
    public static DatabaseInstanceInfo ToInstanceInfo(SqlServerInstanceInfo instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return new DatabaseInstanceInfo(
            DatabaseEngineId.MsSql,
            instance.ServerName,
            instance.InstanceName,
            instance.Version?.ToString() ?? instance.RawProductVersion,
            instance.Edition.Text,
            instance.HostPlatform == SqlServerHostPlatform.Unknown ? null : instance.HostPlatform.ToString());
    }

    public static DatabaseBackupSource ToBackupSource(SqlServerInstanceInfo instance, SqlServerDatabaseInfo database)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(database);

        var details = new Dictionary<string, string>
        {
            ["recovery-model"] = database.RecoveryModel switch
            {
                SqlServerRecoveryModel.Simple => "simple",
                SqlServerRecoveryModel.Full => "full",
                SqlServerRecoveryModel.BulkLogged => "bulk-logged",
                _ => "unknown"
            },
            ["compatibility-level"] = database.CompatibilityLevel?.ToString() ?? "unknown",
            ["transparent-data-encryption"] = database.IsTransparentDataEncrypted switch
            {
                true => "enabled",
                false => "disabled",
                null => "unknown"
            },
            ["user-access"] = database.UserAccess switch
            {
                SqlServerUserAccess.MultiUser => "multi-user",
                SqlServerUserAccess.SingleUser => "single-user",
                SqlServerUserAccess.RestrictedUser => "restricted-user",
                _ => "unknown"
            },
            ["edition"] = instance.Edition.Text ?? "unknown",
            ["host-platform"] = instance.HostPlatform switch
            {
                SqlServerHostPlatform.Windows => "windows",
                SqlServerHostPlatform.Linux => "linux",
                _ => "unknown"
            }
        };

        return new DatabaseBackupSource(ToInstanceInfo(instance), database.Name, details);
    }

    public static string RecoveryModelName(SqlServerDatabaseInfo database)
    {
        var description = database.RecoveryModelDescription?.ToUpperInvariant() switch
        {
            "SIMPLE" => "Simple",
            "FULL" => "Full",
            "BULK_LOGGED" => "BulkLogged",
            _ => null
        };
        if (description is not null) return description;
        return database.RecoveryModel switch
        {
            SqlServerRecoveryModel.Simple => "Simple",
            SqlServerRecoveryModel.Full => "Full",
            SqlServerRecoveryModel.BulkLogged => "BulkLogged",
            _ => "Unknown"
        };
    }
}

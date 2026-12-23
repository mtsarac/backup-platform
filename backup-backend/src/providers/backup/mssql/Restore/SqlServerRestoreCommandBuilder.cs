using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Backup;

namespace BackupPlatform.BackupProviders.MSSQL.Restore;

internal static class SqlServerRestoreCommandBuilder
{
    public const int TargetExistsErrorNumber = 50001;

    private const string TargetExistsErrorText = "target-database-exists";

    public static string BuildRestoreHeaderOnly(DatabaseServerPath serverFile)
    {
        ArgumentNullException.ThrowIfNull(serverFile);
        return $"RESTORE HEADERONLY FROM DISK = {SqlServerBackupCommandBuilder.QuoteStringLiteral(serverFile.Value)};";
    }

    public static string BuildRestoreFileListOnly(DatabaseServerPath serverFile)
    {
        ArgumentNullException.ThrowIfNull(serverFile);
        return $"RESTORE FILELISTONLY FROM DISK = {SqlServerBackupCommandBuilder.QuoteStringLiteral(serverFile.Value)};";
    }

    public static string BuildRestoreDatabase(
        string databaseName,
        DatabaseServerPath serverFile,
        IReadOnlyList<RestoreFileMapping> moves,
        bool replace,
        bool withChecksum,
        bool stats,
        bool withRecovery = true)
    {
        ArgumentNullException.ThrowIfNull(serverFile);
        ArgumentNullException.ThrowIfNull(moves);
        if (moves.Count == 0)
        {
            throw new ArgumentException("A restore moves every file; without a MOVE a file would go back to the source server's path.", nameof(moves));
        }

        var options = new List<string>(moves.Count + 5);
        foreach (var move in moves)
        {
            options.Add($"MOVE {SqlServerBackupCommandBuilder.QuoteStringLiteral(move.LogicalName)} TO {SqlServerBackupCommandBuilder.QuoteStringLiteral(move.TargetPath.Value)}");
        }

        AddTrailingOptions(options, replace, withChecksum, stats, withRecovery, stopAt: null);
        var identifier = SqlServerBackupCommandBuilder.QuoteIdentifier(databaseName);
        var guard = replace
            ? string.Empty
            : $"IF DB_ID({SqlServerBackupCommandBuilder.QuoteStringLiteral(databaseName)}) IS NOT NULL THROW {TargetExistsErrorNumber}, N'{TargetExistsErrorText}', 1; ";
        return $"{guard}RESTORE DATABASE {identifier} FROM DISK = {SqlServerBackupCommandBuilder.QuoteStringLiteral(serverFile.Value)} WITH {string.Join(", ", options)};";
    }

    public static string BuildRestoreDifferential(
        string databaseName,
        DatabaseServerPath serverFile,
        bool withChecksum,
        bool stats,
        bool withRecovery)
    {
        ArgumentNullException.ThrowIfNull(serverFile);
        var options = new List<string>(5);
        AddTrailingOptions(options, replace: false, withChecksum, stats, withRecovery, stopAt: null);
        return $"RESTORE DATABASE {SqlServerBackupCommandBuilder.QuoteIdentifier(databaseName)} FROM DISK = {SqlServerBackupCommandBuilder.QuoteStringLiteral(serverFile.Value)} WITH {string.Join(", ", options)};";
    }

    public static string BuildRestoreLog(
        string databaseName,
        DatabaseServerPath serverFile,
        bool withChecksum,
        bool stats,
        bool withRecovery,
        DateTimeOffset? stopAt)
    {
        ArgumentNullException.ThrowIfNull(serverFile);
        var options = new List<string>(6);
        AddTrailingOptions(options, replace: false, withChecksum, stats, withRecovery, stopAt);
        var identifier = SqlServerBackupCommandBuilder.QuoteIdentifier(databaseName);
        var restore = $"RESTORE LOG {identifier} FROM DISK = {SqlServerBackupCommandBuilder.QuoteStringLiteral(serverFile.Value)} WITH {string.Join(", ", options)};";
        return stopAt is null || !withRecovery
            ? restore
            : $"{restore} IF @@ERROR = 0 AND DATABASEPROPERTYEX({SqlServerBackupCommandBuilder.QuoteStringLiteral(databaseName)}, 'Status') = N'RESTORING' RESTORE DATABASE {identifier} WITH RECOVERY;";
    }

    private static void AddTrailingOptions(List<string> options, bool replace, bool withChecksum, bool stats, bool withRecovery, DateTimeOffset? stopAt)
    {
        if (stopAt is { } stop)
        {
            options.Add($"STOPAT = {SqlServerBackupCommandBuilder.QuoteStringLiteral(stop.DateTime.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))}");
        }

        options.Add(withRecovery ? "RECOVERY" : "NORECOVERY");
        if (withChecksum)
        {
            options.Add("CHECKSUM");
        }

        if (replace)
        {
            options.Add("REPLACE");
        }

        if (stats)
        {
            options.Add("STATS = 1");
        }
    }

    public static string BuildSetSingleUser(string databaseName) =>
        $"ALTER DATABASE {SqlServerBackupCommandBuilder.QuoteIdentifier(databaseName)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;";

    public static string BuildSetMultiUser(string databaseName) =>
        $"ALTER DATABASE {SqlServerBackupCommandBuilder.QuoteIdentifier(databaseName)} SET MULTI_USER;";
}

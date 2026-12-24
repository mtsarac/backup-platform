using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal static class SqlServerBackupCommandBuilder
{
    public const int MaxIdentifierLength = 128;

    public const string BackupSetName = "BackupPlatform full backup";

    public const string DifferentialBackupSetName = "BackupPlatform differential backup";

    public const string LogBackupSetName = "BackupPlatform transaction log backup";

    public static string QuoteIdentifier(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || name.Length > MaxIdentifierLength)
        {
            throw new ArgumentException($"An identifier is 1 to {MaxIdentifierLength} characters.", nameof(name));
        }

        RejectControlCharacters(name, nameof(name));
        return "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    public static string QuoteStringLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        RejectControlCharacters(value, nameof(value));
        return "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    public static string BuildFullBackup(
        string databaseName,
        DatabaseServerPath serverFilePath,
        AppliedFullBackupOptions applied,
        bool compressionCapabilitySupported,
        bool stats) =>
        BuildBackup("DATABASE", databaseName, serverFilePath, applied, compressionCapabilitySupported, stats, BackupSetName, copyOnly: applied.CopyOnly, differential: false);

    public static string BuildDifferentialBackup(
        string databaseName,
        DatabaseServerPath serverFilePath,
        AppliedFullBackupOptions applied,
        bool compressionCapabilitySupported,
        bool stats) =>
        BuildBackup("DATABASE", databaseName, serverFilePath, applied, compressionCapabilitySupported, stats, DifferentialBackupSetName, copyOnly: false, differential: true);

    public static string BuildLogBackup(
        string databaseName,
        DatabaseServerPath serverFilePath,
        AppliedFullBackupOptions applied,
        bool compressionCapabilitySupported,
        bool stats) =>
        BuildBackup("LOG", databaseName, serverFilePath, applied, compressionCapabilitySupported, stats, LogBackupSetName, copyOnly: false, differential: false);

    private static string BuildBackup(
        string target,
        string databaseName,
        DatabaseServerPath serverFilePath,
        AppliedFullBackupOptions applied,
        bool compressionCapabilitySupported,
        bool stats,
        string backupSetName,
        bool copyOnly,
        bool differential)
    {
        ArgumentNullException.ThrowIfNull(serverFilePath);
        ArgumentNullException.ThrowIfNull(applied);

        var options = new List<string> { "INIT", "NAME = " + QuoteStringLiteral(backupSetName) };
        if (differential)
        {
            options.Add("DIFFERENTIAL");
        }
        else if (copyOnly)
        {
            options.Add("COPY_ONLY");
        }

        options.Add(applied.Checksum ? "CHECKSUM" : "NO_CHECKSUM");

        if (applied.Compression)
        {
            options.Add("COMPRESSION");
        }
        else if (compressionCapabilitySupported)
        {
            options.Add("NO_COMPRESSION");
        }

        if (stats)
        {
            options.Add("STATS = 1");
        }

        return $"BACKUP {target} {QuoteIdentifier(databaseName)} TO DISK = {QuoteStringLiteral(serverFilePath.Value)} WITH {string.Join(", ", options)};";
    }

    public static string BuildVerifyOnly(DatabaseServerPath serverFilePath, bool checksumApplied)
    {
        ArgumentNullException.ThrowIfNull(serverFilePath);
        return $"RESTORE VERIFYONLY FROM DISK = {QuoteStringLiteral(serverFilePath.Value)}{(checksumApplied ? " WITH CHECKSUM" : string.Empty)};";
    }

    public static string BuildCreateSubdirectory(DatabaseServerPath directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        return $"EXEC master.sys.xp_create_subdir {QuoteStringLiteral(directory.Value)};";
    }

    private static void RejectControlCharacters(string value, string parameter)
    {
        if (value.Any(char.IsControl))
        {
            throw new ArgumentException("The value contains control characters.", parameter);
        }
    }
}

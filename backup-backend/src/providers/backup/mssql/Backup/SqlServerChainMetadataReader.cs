using System.Globalization;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Connectivity;
using BackupPlatform.BackupProviders.MSSQL.Discovery;
using BackupPlatform.BackupProviders.MSSQL.Restore;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal sealed record SqlServerClock(int OffsetMinutes, DateTime Utc);

internal static class SqlServerChainMetadataReader
{
    public static async Task<SqlServerClock> ReadClockAsync(SqlServerSession session, CancellationToken cancellationToken) =>
        (await session.QueryAsync(
            "backup-server-clock",
            "SELECT DATEPART(TZOFFSET, SYSDATETIMEOFFSET()), SYSUTCDATETIME();",
            bind: null,
            reader => new SqlServerClock(Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture), reader.GetDateTime(1)),
            cancellationToken).ConfigureAwait(false))[0];

    public static async Task<DatabaseBackupChainMetadata> ReadAsync(
        SqlServerSession session,
        DatabaseServerPath serverFile,
        SqlServerDatabaseInfo database,
        SqlServerClock beforeBackup,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(database);
        var rows = await session.QueryAsync(
            "restore-headeronly",
            SqlServerRestoreCommandBuilder.BuildRestoreHeaderOnly(serverFile),
            bind: null,
            SqlServerBackupMetadataMapper.ReadRow,
            cancellationToken).ConfigureAwait(false);
        if (rows.Count != 1)
        {
            throw new DatabaseProviderException(DatabaseFailureKind.Unexpected,
                "The backup file does not contain exactly one backup set, so its chain metadata cannot be read.");
        }

        return Map(rows[0], database, beforeBackup, await ReadClockAsync(session, cancellationToken).ConfigureAwait(false));
    }

    internal static DatabaseBackupChainMetadata Map(IReadOnlyDictionary<string, object?> row, SqlServerDatabaseInfo database,
        SqlServerClock beforeBackup, SqlServerClock afterBackup)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(database);
        var databaseName = Text(row, "DatabaseName");
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            throw new DatabaseProviderException(DatabaseFailureKind.Unexpected, "The backup header does not name its source database.");
        }

        var firstLsn = Lsn(row, "FirstLSN") ?? throw Missing("FirstLSN");
        var lastLsn = Lsn(row, "LastLSN") ?? throw Missing("LastLSN");
        var backupType = Integer(row, "BackupType") is { } type
            ? type switch { 1 => DatabaseBackupTypeNames.Full, 2 => DatabaseBackupTypeNames.TransactionLog, 5 => DatabaseBackupTypeNames.Differential, _ => null }
            : null;
        if (backupType is null)
        {
            throw new DatabaseProviderException(DatabaseFailureKind.Unexpected, "The backup header has an unknown backup type.");
        }

        var finishedLocal = LocalMoment(row, "BackupFinishDate") ?? throw Missing("BackupFinishDate");
        var offsetMinutes = OffsetAt(finishedLocal, beforeBackup, afterBackup);
        DateTimeOffset Utc(DateTime local) => new(DateTime.SpecifyKind(local.AddMinutes(-offsetMinutes), DateTimeKind.Utc));

        return new DatabaseBackupChainMetadata(
            backupType,
            firstLsn,
            lastLsn,
            Lsn(row, "DatabaseBackupLSN"),
            Lsn(row, "DifferentialBaseLSN"),
            GuidValue(row, "FamilyGUID"),
            GuidValue(row, "RecoveryForkID"),
            Lsn(row, "ForkPointLSN"),
            Utc(finishedLocal),
            LocalMoment(row, "LastValidRestoreTime") is { } lastValid ? Utc(lastValid) : null,
            RecoveryModel(database.RecoveryModel),
            Flag(row, "HasBulkLoggedData"),
            Flag(row, "IsCopyOnly"),
            databaseName,
            offsetMinutes);
    }

    private static int OffsetAt(DateTime finishedLocal, SqlServerClock beforeBackup, SqlServerClock afterBackup)
    {
        var larger = Math.Max(beforeBackup.OffsetMinutes, afterBackup.OffsetMinutes);
        return finishedLocal.AddMinutes(-larger) >= beforeBackup.Utc.AddSeconds(-2)
            ? larger
            : Math.Min(beforeBackup.OffsetMinutes, afterBackup.OffsetMinutes);
    }

    private static DatabaseProviderException Missing(string column) =>
        new(DatabaseFailureKind.Unexpected, $"The backup header is missing {column}.");

    private static string RecoveryModel(SqlServerRecoveryModel model) => model switch
    {
        SqlServerRecoveryModel.Simple => "Simple",
        SqlServerRecoveryModel.Full => "Full",
        SqlServerRecoveryModel.BulkLogged => "BulkLogged",
        _ => "Unknown"
    };

    private static string? Text(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var value) && value is not null ? Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() : null;

    private static decimal? Lsn(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null) return null;
        try
        {
            return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException)
        {
            return null;
        }
    }

    private static int? Integer(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null) return null;
        try
        {
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException)
        {
            return null;
        }
    }

    private static bool Flag(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null) return false;
        try
        {
            return value is bool flag ? flag : Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException)
        {
            return false;
        }
    }

    private static Guid? GuidValue(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var value) && value is Guid guid && guid != Guid.Empty ? guid : null;

    private static DateTime? LocalMoment(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var value) && value is DateTime moment ? moment : null;
}

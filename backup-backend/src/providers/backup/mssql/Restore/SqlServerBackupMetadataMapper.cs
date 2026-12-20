using System.Globalization;
using BackupPlatform.BackupProviders.Abstractions.Database;
using Microsoft.Data.SqlClient;

namespace BackupPlatform.BackupProviders.MSSQL.Restore;

internal static class SqlServerBackupMetadataMapper
{
    public static IReadOnlyDictionary<string, object?> ReadRow(SqlDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
        for (var ordinal = 0; ordinal < reader.FieldCount; ordinal++)
        {
            row[reader.GetName(ordinal)] = reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal);
        }

        return row;
    }

    public static RestoreBackupHeader? MapHeader(IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var databaseName = Text(row, "DatabaseName");
        if (string.IsNullOrWhiteSpace(databaseName) || Integer(row, "BackupType") is not { } type)
        {
            return null;
        }

        Version? version = Integer(row, "SoftwareVersionMajor") is { } major and >= 0
            && Integer(row, "SoftwareVersionMinor") is { } minor and >= 0
            && Integer(row, "SoftwareVersionBuild") is { } build and >= 0
                ? new Version(major, minor, build)
                : null;

        return new RestoreBackupHeader(
            DatabaseName: databaseName,
            Kind: MapKind(type),
            SourceServerVersion: version,
            SourceServerName: Text(row, "ServerName"),
            CompatibilityLevel: Integer(row, "CompatibilityLevel"),
            Collation: Text(row, "Collation"),
            BackupStartedAt: Moment(row, "BackupStartDate"),
            BackupFinishedAt: Moment(row, "BackupFinishDate"),
            Position: Integer(row, "Position") ?? 1,
            BackupSizeBytes: Bytes(row, "BackupSize") ?? 0,
            IsCopyOnly: Flag(row, "IsCopyOnly"),
            HasChecksums: Flag(row, "HasBackupChecksums"),
            IsCompressed: Flag(row, "Compressed") || Flag(row, "IsCompressed"),
            IsEncrypted: IsEncrypted(row),
            FamilyGuid: GuidValue(row, "FamilyGUID"),
            HasBulkLoggedData: Flag(row, "HasBulkLoggedData"));
    }

    public static RestoreBackupFile? MapFile(IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var logicalName = Text(row, "LogicalName");
        if (string.IsNullOrEmpty(logicalName))
        {
            return null;
        }

        return new RestoreBackupFile(
            logicalName,
            Text(row, "PhysicalName") ?? string.Empty,
            MapFileKind(Text(row, "Type")),
            Text(row, "FileGroupName"),
            Bytes(row, "Size") ?? 0);
    }

    public static RestoreBackupKind MapKind(int code) => code switch
    {
        1 => RestoreBackupKind.Database,
        2 => RestoreBackupKind.TransactionLog,
        5 => RestoreBackupKind.Differential,
        _ => RestoreBackupKind.Other
    };

    public static RestoreFileKind MapFileKind(string? type) => type?.Trim().ToUpperInvariant() switch
    {
        "D" => RestoreFileKind.Data,
        "L" => RestoreFileKind.Log,
        "F" => RestoreFileKind.FullText,
        "S" => RestoreFileKind.FileStream,
        _ => RestoreFileKind.Other
    };

    private static bool IsEncrypted(IReadOnlyDictionary<string, object?> row) =>
        Text(row, "KeyAlgorithm") is { Length: > 0 } algorithm && !string.Equals(algorithm, "NO_Encryption", StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrWhiteSpace(Text(row, "EncryptorType"))
        || row.TryGetValue("EncryptorThumbprint", out var thumbprint) && thumbprint is byte[] { Length: > 0 };

    private static string? Text(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim()
            : null;

    private static int? Integer(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException)
        {
            return null;
        }
    }

    private static long? Bytes(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null)
        {
            return null;
        }

        try
        {
            var number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            return number <= 0 ? 0 : number >= long.MaxValue ? long.MaxValue : (long)number;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException)
        {
            return null;
        }
    }

    private static bool Flag(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null)
        {
            return false;
        }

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

    private static DateTime? Moment(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var value) && value is DateTime local
            ? DateTime.SpecifyKind(local, DateTimeKind.Unspecified)
            : null;
}

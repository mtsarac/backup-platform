using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.BackupProviders.MSSQL.Restore;

internal static class SqlServerTargetDirectoryResolver
{
    public static SqlServerTargetDirectories? Resolve(SqlServerRawDirectories raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var dataFallback = false;
        var data = Usable(raw.DefaultData);
        if (data is null)
        {
            dataFallback = true;
            data = Usable(DirectoryOf(raw.MasterData));
        }

        if (data is null)
        {
            return null;
        }

        var logFallback = false;
        var log = Usable(raw.DefaultLog);
        if (log is null)
        {
            logFallback = true;
            log = Usable(DirectoryOf(raw.MasterLog)) ?? data;
        }

        return new SqlServerTargetDirectories(new DatabaseServerPath(data), new DatabaseServerPath(log), dataFallback, logFallback);
    }

    public static string? DirectoryOf(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var index = filePath.LastIndexOfAny(['/', '\\']);
        if (index < 0)
        {
            return null;
        }

        return index == 0 || (index == 2 && filePath[1] == ':') ? filePath[..(index + 1)] : filePath[..index];
    }

    public static string? Usable(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        var value = directory.Trim();
        if (value.Any(char.IsControl) || value.Split('/', '\\').Contains(".."))
        {
            return null;
        }

        var absolute = new DatabaseServerPath(value).IsWindowsStyle || value.StartsWith('/');
        if (!absolute)
        {
            return null;
        }

        var trimmed = value.TrimEnd('/', '\\');
        return trimmed.Length == 0 ? value[..1]
            : trimmed.Length == 2 && trimmed[1] == ':' ? value[..Math.Min(3, value.Length)]
            : trimmed;
    }
}

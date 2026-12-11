using System.Text;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Discovery;

namespace BackupPlatform.BackupProviders.MSSQL.Restore;

internal sealed record SqlServerRestoreMappingInput(
    string DatabaseName,
    IReadOnlyList<RestoreBackupFile> Files,
    SqlServerTargetDirectories Directories,
    SqlServerHostPlatform HostPlatform,
    bool ReplaceExisting,
    IReadOnlyList<SqlServerMasterFile> TargetFiles,
    IReadOnlyList<SqlServerMasterFile> AllServerFiles);

internal sealed record SqlServerRestoreMappingResult(IReadOnlyList<RestoreFileMapping>? Mappings, string? FailureMessage, int ReusedFiles)
{
    public bool Succeeded => Mappings is not null;
}

internal static class SqlServerRestoreFileMapper
{
    public const int MaxNamePartLength = 40;

    private const int MaxPathLength = 255;

    private const int MaxCollisionAttempts = 1000;

    public static SqlServerRestoreMappingResult Map(SqlServerRestoreMappingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (RejectUnsupportedFiles(input.Files) is { } rejection)
        {
            return Fail(rejection);
        }

        if (StyleMismatch(input.Directories, input.HostPlatform))
        {
            return Fail("The default directories the server reports do not match the server's operating system, so no safe destination can be derived.");
        }

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in input.AllServerFiles)
        {
            taken.Add(file.PhysicalName);
        }

        foreach (var file in input.Files)
        {
            taken.Add(file.SourcePhysicalName);
        }

        var destinations = new string?[input.Files.Count];
        var reused = 0;
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (input.ReplaceExisting)
        {
            for (var index = 0; index < input.Files.Count; index++)
            {
                var file = input.Files[index];
                var existing = input.TargetFiles.FirstOrDefault(target =>
                    string.Equals(target.LogicalName, file.LogicalName, StringComparison.OrdinalIgnoreCase)
                    && target.Kind == file.Kind
                    && IsUsablePath(target.PhysicalName)
                    && !claimed.Contains(target.PhysicalName));
                if (existing is not null)
                {
                    destinations[index] = existing.PhysicalName;
                    claimed.Add(existing.PhysicalName);
                    reused++;
                }
            }
        }

        var databasePart = Sanitize(input.DatabaseName);
        var firstDataAssigned = false;
        for (var index = 0; index < input.Files.Count; index++)
        {
            var file = input.Files[index];
            var isFirstData = file.Kind == RestoreFileKind.Data && !firstDataAssigned;
            firstDataAssigned |= file.Kind == RestoreFileKind.Data;
            if (destinations[index] is not null)
            {
                continue;
            }

            var directory = file.Kind == RestoreFileKind.Log ? input.Directories.Log : input.Directories.Data;
            var extension = file.Kind == RestoreFileKind.Log ? "ldf" : isFirstData ? "mdf" : "ndf";
            var basePart = $"{databasePart}_{Sanitize(file.LogicalName)}";

            string? chosen = null;
            for (var attempt = 1; attempt <= MaxCollisionAttempts; attempt++)
            {
                var candidate = directory.Combine($"{basePart}_{attempt}.{extension}").Value;
                if (candidate.Length > MaxPathLength)
                {
                    return Fail("The server's default directory path is too long to place the restored files in it.");
                }

                if (!taken.Contains(candidate) && !claimed.Contains(candidate))
                {
                    chosen = candidate;
                    break;
                }
            }

            if (chosen is null)
            {
                return Fail("No unused file name could be found in the server's default directory.");
            }

            destinations[index] = chosen;
            claimed.Add(chosen);
        }

        var mappings = new RestoreFileMapping[input.Files.Count];
        for (var index = 0; index < mappings.Length; index++)
        {
            var file = input.Files[index];
            mappings[index] = new RestoreFileMapping(
                file.LogicalName, file.Kind, file.SourcePhysicalName, new DatabaseServerPath(destinations[index]!), file.SizeBytes, file.FileGroupName);
        }

        return new SqlServerRestoreMappingResult(mappings, null, reused);
    }

    public static string Sanitize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var builder = new StringBuilder(Math.Min(name.Length, MaxNamePartLength));
        foreach (var character in name)
        {
            if (builder.Length == MaxNamePartLength)
            {
                break;
            }

            builder.Append(char.IsAsciiLetterOrDigit(character) || character is '_' or '-' ? character : '_');
        }

        return builder.Length == 0 ? "_" : builder.ToString();
    }

    private static bool IsUsablePath(string path) =>
        !string.IsNullOrWhiteSpace(path) && !path.Any(char.IsControl) && (new DatabaseServerPath(path).IsWindowsStyle || path.StartsWith('/'));

    private static bool StyleMismatch(SqlServerTargetDirectories directories, SqlServerHostPlatform platform) => platform switch
    {
        SqlServerHostPlatform.Windows => !directories.Data.IsWindowsStyle || !directories.Log.IsWindowsStyle,
        SqlServerHostPlatform.Linux => directories.Data.IsWindowsStyle || directories.Log.IsWindowsStyle,
        _ => false
    };

    private static string Describe(RestoreFileKind kind) => kind switch
    {
        RestoreFileKind.FileStream => "FILESTREAM or memory-optimized data",
        RestoreFileKind.FullText => "full-text catalogs",
        _ => "files of an unknown type"
    };

    private static SqlServerRestoreMappingResult Fail(string message) => new(null, message, 0);

    public static string? RejectUnsupportedFiles(IReadOnlyList<RestoreBackupFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        if (files.Count == 0)
        {
            return "The backup does not list any database file.";
        }

        var unsupported = files.Where(file => file.Kind is not (RestoreFileKind.Data or RestoreFileKind.Log)).Select(file => file.Kind).Distinct().ToArray();
        if (unsupported.Length > 0)
        {
            return "The backup contains files this version cannot restore: "
                + string.Join(", ", unsupported.Select(Describe))
                + ". Only data and log files are supported.";
        }

        if (files.Select(file => file.LogicalName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
        {
            return "The backup lists the same logical file name more than once.";
        }

        return files.Any(file => file.Kind == RestoreFileKind.Data) ? null : "The backup contains no data file.";
    }
}

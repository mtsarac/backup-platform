using System.Globalization;
using System.Text;

namespace BackupPlatform.Contracts.Files;

public static class FileBrowseProtocol
{
    public const string TaskType = "file-browse";
    public const string Capability = "file-system.browse";
    public const string CreateDirectoryCapability = "file-system.create-directory";
    public const int MaximumRelativePathLength = 1024;
    public const int MaximumDirectoryNameLength = 255;
    public const int MaximumEntries = 1000;
}

public static class FileBrowseKinds
{
    public const string Roots = "roots";
    public const string Entries = "entries";
    public const string CreateDirectory = "create-directory";
}

public static class FileBrowseFailureCodes
{
    public const string Unavailable = "unavailable";
    public const string AccessDenied = "access_denied";
    public const string InvalidPath = "invalid_path";
    public const string Timeout = "timeout";
    public const string AlreadyExists = "already_exists";
    public const string SourceGone = "source_gone";
    public const string FolderGone = "folder_gone";
    public const string PermissionDenied = "permission_denied";
}

public static class FileBrowsePaths
{
    public static bool IsValid(string? reference, string? relativePath)
    {
        if (!IsValidReference(reference) || relativePath is null) return false;
        return relativePath is "" or "." || IsConfined(relativePath);
    }

    public static bool IsValidReference(string? reference) =>
        !string.IsNullOrEmpty(reference) && reference.Length <= 64
        && reference.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')
        && reference[0] is not '-' && reference[^1] is not '-';

    public static bool IsConfined(string? path) =>
        !string.IsNullOrEmpty(path) && path.Length <= FileBrowseProtocol.MaximumRelativePathLength
        && !path.Contains('\\') && !path.Contains(':') && !path.Any(char.IsControl) && !Path.IsPathRooted(path)
        && path.Split('/').All(segment => segment is not ("" or "." or ".."));

    public static string Normalize(string relativePath) => relativePath is "" or "." ? "" : relativePath;

    public static bool EntryInside(string requestedRelativePath, string? entryRelativePath)
    {
        if (!IsConfined(entryRelativePath)) return false;
        var requested = Normalize(requestedRelativePath);
        return requested.Length == 0 || entryRelativePath!.StartsWith(requested + "/", StringComparison.Ordinal);
    }

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static bool IsValidDirectoryName(string? name, bool isWindows = false)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var maximumExceeded = isWindows
            ? name.Length > FileBrowseProtocol.MaximumDirectoryNameLength
            : Encoding.UTF8.GetByteCount(name) > FileBrowseProtocol.MaximumDirectoryNameLength;
        if (maximumExceeded || name is "." or "..") return false;
        if (char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[^1]) || name[^1] == '.') return false;
        foreach (var ch in name)
        {
            if (char.IsControl(ch) || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.Format
                || ch is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*')
                return false;
        }
        return !isWindows || !ReservedNames.Contains(name.Split('.')[0]);
    }
}

public sealed record FileBrowseTaskRequest
{
    public Guid TaskId { get; init; }
    public Guid TenantId { get; init; }
    public Guid AgentId { get; init; }
    public string Kind { get; init; } = FileBrowseKinds.Entries;
    public string? Reference { get; init; }
    public string RelativePath { get; init; } = "";
    public string? DirectoryName { get; init; }
}

public sealed record FileBrowseEntry
{
    public string Name { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public bool IsSymbolicLink { get; init; }
    public long? SizeBytes { get; init; }
    public string? FullPath { get; init; }
    public bool? CanWrite { get; init; }
    public long? TotalBytes { get; init; }
    public long? FreeBytes { get; init; }
    public string? ReadyStoragePath { get; init; }
    public string? ReadyRestorePath { get; init; }
}

public sealed record FileBrowseCompletion
{
    public bool Succeeded { get; init; }
    public string? ErrorCode { get; init; }
    public IReadOnlyList<FileBrowseEntry> Entries { get; init; } = [];
    public bool Truncated { get; init; }
}

public sealed record FileBrowseStatus
{
    public Guid Id { get; init; }
    public string Status { get; init; } = "pending";
    public string Kind { get; init; } = FileBrowseKinds.Entries;
    public string? Reference { get; init; }
    public string RelativePath { get; init; } = "";
    public IReadOnlyList<FileBrowseEntry> Entries { get; init; } = [];
    public bool Truncated { get; init; }
    public string? ErrorCode { get; init; }
    public double? RoundTripMs { get; init; }
    public double? ClaimWaitMs { get; init; }
    public double? AgentMs { get; init; }
    public bool Cached { get; init; }
}

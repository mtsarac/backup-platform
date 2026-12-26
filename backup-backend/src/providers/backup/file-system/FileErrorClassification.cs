namespace BackupPlatform.BackupProviders.FileSystem;

public enum FileFailureKind
{
    AccessDenied,
    Locked,
    DiskFull,
    TargetExists,
    Other
}

public sealed class FileAccessFailureException(FileFailureKind kind, string? relativePath, string message, Exception? innerException = null)
    : IOException(message, innerException)
{
    public FileFailureKind Kind { get; } = kind;
    public string? RelativePath { get; } = relativePath;
}

public static class FileErrorClassification
{
    private const int WinAccessDenied = unchecked((int)0x80070005);
    private const int WinWriteProtect = unchecked((int)0x80070013);
    private const int WinSharingViolation = unchecked((int)0x80070020);
    private const int WinLockViolation = unchecked((int)0x80070021);
    private const int WinDiskFull = unchecked((int)0x80070070);
    private const int WinHandleDiskFull = unchecked((int)0x80070027);
    private const int PosixEperm = 1;
    private const int PosixEacces = 13;
    private const int PosixEbusy = 16;
    private const int PosixEtxtbsy = 26;
    private const int PosixEnospc = 28;
    private const int PosixErofs = 30;
    private const int PosixEdquot = 122;

    public static FileFailureKind Classify(Exception error)
    {
        if (error is FileAccessFailureException failure) return failure.Kind;
        if (IsAccessDenied(error)) return FileFailureKind.AccessDenied;
        if (IsFileLocked(error)) return FileFailureKind.Locked;
        if (IsDiskFull(error)) return FileFailureKind.DiskFull;
        return FileFailureKind.Other;
    }

    public static bool IsAccessDenied(Exception error) => error is UnauthorizedAccessException
        or FileAccessFailureException { Kind: FileFailureKind.AccessDenied }
        or IOException { HResult: WinAccessDenied or WinWriteProtect or PosixEacces or PosixEperm or PosixErofs };

    public static bool IsFileLocked(Exception error) => error is FileAccessFailureException { Kind: FileFailureKind.Locked }
        or IOException { HResult: WinSharingViolation or WinLockViolation or PosixEtxtbsy or PosixEbusy };

    public static bool IsDiskFull(Exception error) => error is FileAccessFailureException { Kind: FileFailureKind.DiskFull }
        or IOException { HResult: WinDiskFull or WinHandleDiskFull or PosixEnospc or PosixEdquot };

    public static string? SanitizeRelativePath(string? relativePath, int maxLength = 256)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || maxLength <= 0) return null;
        var chars = new char[relativePath.Length];
        var length = 0;
        foreach (var ch in relativePath)
        {
            if (char.IsControl(ch)) continue;
            chars[length++] = ch == '\\' ? '/' : ch;
        }
        var cleaned = new string(chars, 0, length).TrimStart('/');
        if (string.IsNullOrWhiteSpace(cleaned)) return null;
        if (cleaned.Contains(':') || Path.IsPathRooted(cleaned)) return null;
        if (cleaned.Split('/').Any(segment => segment == "..")) return null;
        if (cleaned.Length <= maxLength) return cleaned;
        return char.IsHighSurrogate(cleaned[maxLength - 1]) ? cleaned[..(maxLength - 1)] : cleaned[..maxLength];
    }
}

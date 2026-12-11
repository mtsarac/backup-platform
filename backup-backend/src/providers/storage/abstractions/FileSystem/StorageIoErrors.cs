namespace BackupPlatform.StorageProviders.Abstractions.FileSystem;

internal static class StorageIoErrors
{
    private const int WindowsDiskFull = unchecked((int)0x80070070);
    private const int WindowsHandleDiskFull = unchecked((int)0x80070027);
    private const int UnixNoSpace = 28;
    private const int LinuxQuotaExceeded = 122;

    public static StorageException Map(Exception exception) =>
        exception switch
        {
            UnauthorizedAccessException => new StorageException(StorageFailureKind.AccessDenied, "Access to the storage was denied.", exception),
            IOException io when IsDiskFull(io) => new StorageException(StorageFailureKind.InsufficientSpace, "The storage does not have enough free space.", exception),
            _ => new StorageException(StorageFailureKind.Io, "The storage could not be read or written.", exception)
        };

    private static bool IsDiskFull(IOException exception) =>
        exception.HResult is WindowsDiskFull or WindowsHandleDiskFull or UnixNoSpace or LinuxQuotaExceeded;
}

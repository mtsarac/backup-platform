namespace BackupPlatform.StorageProviders.Abstractions.FileSystem;

public static class FileSystemStorageRoot
{
    public static string Normalize(string rootDirectory)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        if (string.IsNullOrWhiteSpace(rootDirectory)
            || rootDirectory.Contains('\0')
            || !Path.IsPathFullyQualified(rootDirectory))
        {
            throw new ArgumentException("The storage root directory must be an absolute path.", nameof(rootDirectory));
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
    }
}

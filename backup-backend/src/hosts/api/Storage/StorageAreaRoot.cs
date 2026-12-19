using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Storage;

internal sealed record StorageAreaRootInspection(string Canonical, StorageAreaOutcome? Failure = null);

internal static class StorageAreaRoot
{
    public static StorageAreaRootInspection Inspect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0') || !Path.IsPathFullyQualified(path))
            return new("", StorageAreaOutcome.InvalidPath);
        string canonical;
        try
        {
            canonical = StorageRootPath.Canonicalize(path);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new("", StorageAreaOutcome.InvalidPath);
        }
        if (!Directory.Exists(canonical))
            return new(canonical, File.Exists(canonical) ? StorageAreaOutcome.PathNotDirectory : StorageAreaOutcome.InvalidPath);
        if (!CanRead(canonical)) return new(canonical, StorageAreaOutcome.InvalidPath);
        if (!CanWrite(canonical)) return new(canonical, StorageAreaOutcome.PathNotWritable);
        return new(canonical);
    }

    internal static bool CanRead(string directory)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool CanWrite(string directory)
    {
        var probe = Path.Combine(directory, ".backup-platform-write-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

namespace BackupPlatform.ManagedService.Plans;

public static class StorageLimits
{
    public const long BytesPerGigabyte = 1_000_000_000;

    public const long MaximumBytes = 1_000_000_000_000_000;

    public static bool IsValid(long bytes) => bytes is > 0 and <= MaximumBytes;
}

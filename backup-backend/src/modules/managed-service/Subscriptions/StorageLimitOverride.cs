using BackupPlatform.ManagedService.Plans;

namespace BackupPlatform.ManagedService.Subscriptions;

public enum StorageLimitOverrideKind
{
    None = 0,
    Limited = 1,
    Unlimited = 2
}

public readonly record struct StorageLimitOverride
{
    private StorageLimitOverride(StorageLimitOverrideKind kind, long? bytes)
    {
        Kind = kind;
        Bytes = bytes;
    }

    public StorageLimitOverrideKind Kind { get; }
    public long? Bytes { get; }

    public static StorageLimitOverride None => default;

    public static StorageLimitOverride Unlimited => new(StorageLimitOverrideKind.Unlimited, null);

    public static StorageLimitOverride Limited(long bytes)
    {
        if (!StorageLimits.IsValid(bytes))
        {
            throw new InvalidManagedServiceRequestException("storageLimitOverride", "out_of_range");
        }
        return new StorageLimitOverride(StorageLimitOverrideKind.Limited, bytes);
    }

    public static StorageLimitOverride From(StorageLimitOverrideKind kind, long? bytes) => kind switch
    {
        StorageLimitOverrideKind.None when bytes is null => None,
        StorageLimitOverrideKind.Unlimited when bytes is null => Unlimited,
        StorageLimitOverrideKind.Limited when bytes is { } value => Limited(value),
        _ => throw new ArgumentException("The override kind and byte count are inconsistent.", nameof(kind))
    };
}

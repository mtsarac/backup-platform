namespace BackupPlatform.ManagedService.Subscriptions;

public enum EffectiveStorageLimitSource
{
    Plan = 1,
    Override = 2
}

public readonly record struct EffectiveStorageLimit(bool IsUnlimited, long? Bytes, EffectiveStorageLimitSource Source)
{
    public static EffectiveStorageLimit Resolve(long? planStorageLimitBytes, StorageLimitOverride limitOverride) => limitOverride.Kind switch
    {
        StorageLimitOverrideKind.Limited => new(false, limitOverride.Bytes, EffectiveStorageLimitSource.Override),
        StorageLimitOverrideKind.Unlimited => new(true, null, EffectiveStorageLimitSource.Override),
        _ => planStorageLimitBytes is { } bytes
            ? new(false, bytes, EffectiveStorageLimitSource.Plan)
            : new(true, null, EffectiveStorageLimitSource.Plan)
    };
}

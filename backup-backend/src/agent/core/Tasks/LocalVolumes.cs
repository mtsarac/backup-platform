using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed class LocalVolumes(IStorageProvider? defaultStorage, IReadOnlyDictionary<string, IStorageProvider> volumes,
    Func<string, IStorageProvider?>? pathResolver = null)
{
    public const string DefaultName = "local";
    public const int MaximumTargetLength = 512;

    public static LocalVolumes None { get; } = new(null, new Dictionary<string, IStorageProvider>());

    public IStorageProvider? Resolve(string? volume)
    {
        if (string.IsNullOrEmpty(volume) || volume == DefaultName) return defaultStorage;
        if (volumes.TryGetValue(volume, out var declared)) return declared;
        return Path.IsPathFullyQualified(volume) ? pathResolver?.Invoke(volume) : null;
    }

    public IEnumerable<IStorageProvider> All() => volumes.Values.Concat(defaultStorage is null ? [] : [defaultStorage]);

    public static bool IsValidName(string? name) =>
        name is { Length: >= 1 and <= 32 } && name != DefaultName && name[0] != '-' && name[^1] != '-'
        && name.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    public static bool IsNamedTarget(string? target) => target == DefaultName || IsValidName(target);

    public bool IsValidTarget(string? target) =>
        target == DefaultName || IsValidName(target)
        || (target is { Length: >= 1 and <= MaximumTargetLength } && Path.IsPathFullyQualified(target) && Resolve(target) is not null);
}

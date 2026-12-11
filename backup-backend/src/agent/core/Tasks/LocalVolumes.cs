using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed class LocalVolumes(IStorageProvider? defaultStorage, IReadOnlyDictionary<string, IStorageProvider> volumes)
{
    public const string DefaultName = "local";

    public static LocalVolumes None { get; } = new(null, new Dictionary<string, IStorageProvider>());

    public IStorageProvider? Resolve(string? volume) =>
        string.IsNullOrEmpty(volume) || volume == DefaultName ? defaultStorage : volumes.GetValueOrDefault(volume);

    public IEnumerable<IStorageProvider> All() => volumes.Values.Concat(defaultStorage is null ? [] : [defaultStorage]);

    public static bool IsValidName(string? name) =>
        name is { Length: >= 1 and <= 32 } && name != DefaultName && name[0] != '-' && name[^1] != '-'
        && name.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');
}

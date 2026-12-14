using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;

namespace BackupPlatform.StorageProviders.Local;

public sealed record LocalStorageOptions
{
    public LocalStorageOptions(string rootDirectory)
    {
        RootDirectory = FileSystemStorageRoot.Normalize(rootDirectory);
    }

    public string RootDirectory { get; }
}

public sealed class LocalStorageProvider : FileSystemStorageProvider
{
    public LocalStorageProvider(LocalStorageOptions options, bool confineWrites = false)
        : base(StorageProviderId.Local, StorageTopology.AgentDirect, (options ?? throw new ArgumentNullException(nameof(options))).RootDirectory, confineWrites: confineWrites)
    {
    }
}

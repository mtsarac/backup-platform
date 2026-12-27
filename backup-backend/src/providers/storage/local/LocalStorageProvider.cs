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
        : base(StorageProviderId.Local, StorageTopology.AgentDirect, Validate(options ?? throw new ArgumentNullException(nameof(options))).RootDirectory, confineWrites: confineWrites)
    {
    }

    private static LocalStorageOptions Validate(LocalStorageOptions options)
    {
        if (AgentFolderPolicy.IsForbiddenDiskTarget(options.RootDirectory))
            throw new ArgumentException("The agent's own folders cannot be used as a local storage disk.");
        return options;
    }
}

using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.GoogleDrive;

public interface IGoogleDriveStagingStore
{
    Task<GoogleDriveStagedFile> StageAsync(Stream content, long expectedLength, ContentChecksum checksum, CancellationToken token);
}

public sealed class GoogleDriveStagedFile(string path, Action delete) : IDisposable
{
    public string Path { get; } = path;
    public void Dispose() => delete();
}

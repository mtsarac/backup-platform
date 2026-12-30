using System.Buffers;
using System.Security.Cryptography;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.GoogleDrive;

public sealed class GoogleDriveStagingStore(string stagingDirectory) : IGoogleDriveStagingStore
{
    public async Task<GoogleDriveStagedFile> StageAsync(Stream content, long expectedLength, ContentChecksum checksum, CancellationToken token)
    {
        Directory.CreateDirectory(stagingDirectory);
        var path = Path.Combine(stagingDirectory, $"gdrive_{Guid.NewGuid():N}.staging");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    long length = 0;
                    int count;
                    while ((count = await content.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        if (count > expectedLength - length)
                            throw new StorageException(StorageFailureKind.IntegrityMismatch, "Staged length exceeded expectation.");
                        hash.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                        length += count;
                    }
                    if (length != expectedLength || !ContentChecksum.Sha256(hash.GetHashAndReset()).Equals(checksum))
                        throw new StorageException(StorageFailureKind.IntegrityMismatch, "Staged file checksum mismatch.");
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
            return new GoogleDriveStagedFile(path, () => { try { File.Delete(path); } catch { } });
        }
        catch
        {
            try { File.Delete(path); } catch { }
            throw;
        }
    }
}

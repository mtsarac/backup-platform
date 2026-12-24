using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Infrastructure.Backups;

public static class BackupTransferLock
{
    public static long Id(Guid connectionId, string key)
    {
        var slash = key.LastIndexOf('/');
        var name = key[(slash + 1)..];
        if (ManagedBackupLayout.IsManagedArtifactName(name)) key = key[..(slash + 1)] + TemporaryObjectName.Tag(name);
        else if (TemporaryObjectName.TryGetTag(name, out var tag)) key = key[..(slash + 1)] + tag;
        return BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"{connectionId:N}:{key}")));
    }
}

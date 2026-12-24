using BackupPlatform.Contracts.Backups;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using Xunit;

namespace BackupPlatform.UnitTests.Storage;

public sealed class TemporaryObjectNameTests
{
    [Theory]
    [InlineData(48, false)]
    [InlineData(48, true)]
    [InlineData(128, false)]
    [InlineData(128, true)]
    public void A_temporary_name_of_a_long_database_name_stays_a_swept_and_locked_sibling(int length, bool encrypted)
    {
        var database = string.Concat(Enumerable.Repeat("şğü_数据", length))[..length];
        var file = ManagedBackupLayout.StagedFileName(database, DateTimeOffset.UnixEpoch, Guid.NewGuid()) + (encrypted ? ".bpe" : "");
        var scope = ManagedBackupLayout.AttemptScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var final = new StorageObjectKey($"{scope}/{file}");

        foreach (var name in new[] { TemporaryObjectName.Unique(file), TemporaryObjectName.Fixed(file) })
        {
            var temporary = new StorageObjectKey($"{scope}/{name}");

            Assert.True(ManagedBackupLayout.TryParseStorageKey(temporary.Value, out var parsed));
            Assert.True(parsed!.IsPartial);
            Assert.True(TemporaryObjectName.IsSibling(final.Value, temporary.Value));
            Assert.False(TemporaryObjectName.IsSibling($"{final.Value}x", temporary.Value));
            var connection = Guid.NewGuid();
            Assert.Equal(BackupTransferLock.Id(connection, final.Value), BackupTransferLock.Id(connection, temporary.Value));
        }
    }
}

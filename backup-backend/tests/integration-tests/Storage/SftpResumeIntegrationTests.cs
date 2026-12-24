using System.Security.Cryptography;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Sftp;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class SftpResumeIntegrationTests
{
    private static readonly string[] AllowedNetworks = ["127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];
    private static string Host => SftpServer.Current.Host;
    private static int Port => SftpServer.Current.Port;
    private static string Username => SftpServer.Current.User;
    private static string Password => SftpServer.Current.Password;
    private static string Fingerprint => SftpServer.Current.Fingerprint;
    private static string BaseDir => SftpServer.Current.BaseDirectory;
    private static readonly string? KeyFile = Environment.GetEnvironmentVariable("BACKUP_PLATFORM_TEST_SFTP_PRIVATE_KEY_FILE");

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly StorageObjectKey _key;
    private readonly StorageObjectKey _partial;
    private readonly SftpStorageProvider _provider;

    public SftpResumeIntegrationTests()
    {
        _key = new($"{_tenantId:N}/job/run/attempt/backup.bak");
        _partial = new($"{_tenantId:N}/job/run/attempt/{TemporaryObjectName.Fixed("backup.bak")}");
        var options = new SftpStorageOptions(Host, Port, Username, KeyFile is null ? "password" : "private-key", BaseDir, Fingerprint, _tenantId, Guid.NewGuid());
        var credential = KeyFile is null ? new SftpCredential(Password, null, null) : new SftpCredential(null, File.ReadAllText(KeyFile), null);
        _provider = new(options, _ => ValueTask.FromResult(credential), new SftpNetworkOptions(allowedPrivateNetworks: AllowedNetworks));
    }

    private async Task SeedPartial(byte[] prefix) =>
        await _provider.PutAsync(_partial, new MemoryStream(prefix), new(StorageOverwritePolicy.Fail), null, CancellationToken.None);

    private Task<StorageObjectMetadata> Resume(byte[] content, List<long> checkpoints, long retained, List<long>? progress = null) =>
        _provider.PutAsync(_key, new MemoryStream(content),
            new(StorageOverwritePolicy.Fail, ContentChecksum.Sha256(SHA256.HashData(content)), content.Length)
            {
                Checkpoint = new(retained, "sftp-v1"),
                RecordCheckpointAsync = (checkpoint, _) => { checkpoints.Add(checkpoint.VerifiedByteOffset); return Task.CompletedTask; }
            },
            progress is null ? null : new Progress<long>(progress.Add), CancellationToken.None);

    [Fact]
    public async Task Put_VerifiesRetainedPrefixThenContinuesFromItsEnd()
    {
        var content = RandomNumberGenerator.GetBytes(300_000);
        const int retained = 100_000;
        await SeedPartial(content[..retained]);
        var checkpoints = new List<long>();
        var progress = new List<long>();

        var stored = await Resume(content, checkpoints, retained, progress);

        Assert.Equal(content.Length, stored.SizeBytes);
        Assert.Equal(retained, checkpoints[0]);
        Assert.InRange(progress[0], retained + 1, retained + 64 * 1024);
        await using (var read = await _provider.OpenReadAsync(_key, CancellationToken.None))
        {
            using var copy = new MemoryStream();
            await read.CopyToAsync(copy);
            Assert.Equal(content, copy.ToArray());
        }
        Assert.False(await _provider.ExistsAsync(_partial, CancellationToken.None));
        await _provider.DeleteAsync(_key, CancellationToken.None);
    }

    [Fact]
    public async Task Put_RejectsCorruptedRetainedPrefix_AndKeepsPartial()
    {
        var content = RandomNumberGenerator.GetBytes(300_000);
        var corrupted = content[..100_000];
        corrupted[50_000] ^= 1;
        await SeedPartial(corrupted);

        var failure = await Assert.ThrowsAsync<StorageException>(() => Resume(content, [], corrupted.Length));

        Assert.Equal(StorageFailureKind.IntegrityMismatch, failure.Kind);
        Assert.False(await _provider.ExistsAsync(_key, CancellationToken.None));
        Assert.True(await _provider.ExistsAsync(_partial, CancellationToken.None));
        await _provider.DeleteAsync(_partial, CancellationToken.None);
    }

    [Fact]
    public async Task Put_RejectsRetainedPrefixLongerThanTheArtifact()
    {
        var content = RandomNumberGenerator.GetBytes(1_000);
        await SeedPartial(RandomNumberGenerator.GetBytes(2_000));

        var failure = await Assert.ThrowsAsync<StorageException>(() => Resume(content, [], 2_000));

        Assert.Equal(StorageFailureKind.IntegrityMismatch, failure.Kind);
        Assert.False(await _provider.ExistsAsync(_key, CancellationToken.None));
        await _provider.DeleteAsync(_partial, CancellationToken.None);
    }

    [Fact]
    public async Task Put_OfAnAlreadyVerifiedObjectReturnsItWithoutWritingAgain()
    {
        var content = RandomNumberGenerator.GetBytes(200_000);
        await Resume(content, [], 0);
        var progress = new List<long>();
        var checkpoints = new List<long>();

        var again = await Resume(content, checkpoints, content.Length, progress);

        Assert.Equal(content.Length, again.SizeBytes);
        Assert.Empty(progress);
        Assert.Empty(checkpoints);
        await _provider.DeleteAsync(_key, CancellationToken.None);
    }

    [Fact]
    public async Task Abort_OfAnUploadThatFailedBeforeTheFirstIntervalRemovesItsPartial()
    {
        var content = RandomNumberGenerator.GetBytes(300_000);
        string? state = null;

        await Assert.ThrowsAsync<StorageException>(() => _provider.PutAsync(_key, new BreakingStream(content[..100_000]),
            new(StorageOverwritePolicy.Fail, ContentChecksum.Sha256(SHA256.HashData(content)), content.Length)
            { RecordCheckpointAsync = (checkpoint, _) => { state = checkpoint.ProviderState; return Task.CompletedTask; } },
            null, CancellationToken.None));
        Assert.True(await _provider.ExistsAsync(_partial, CancellationToken.None));
        Assert.NotNull(state);

        await _provider.AbortTransferAsync(_key, state, CancellationToken.None);

        Assert.False(await _provider.ExistsAsync(_partial, CancellationToken.None));
        await _provider.AbortTransferAsync(_key, state, CancellationToken.None);
    }

    [Theory]
    [InlineData(48, false)]
    [InlineData(48, true)]
    [InlineData(128, false)]
    [InlineData(128, true)]
    public async Task Abort_RemovesThePartialOfALongDatabaseName(int length, bool encrypted)
    {
        var database = string.Concat(Enumerable.Repeat("şğü_数据", length))[..length];
        var name = BackupPlatform.Contracts.Backups.ManagedBackupLayout.StagedFileName(database, DateTimeOffset.UtcNow, Guid.NewGuid())
            + (encrypted ? ".bpe" : "");
        var key = new StorageObjectKey($"{_tenantId:N}/job/run/attempt/{name}");
        var partial = new StorageObjectKey($"{_tenantId:N}/job/run/attempt/{TemporaryObjectName.Fixed(name)}");
        var content = RandomNumberGenerator.GetBytes(300_000);
        string? state = null;

        await Assert.ThrowsAsync<StorageException>(() => _provider.PutAsync(key, new BreakingStream(content[..100_000]),
            new(StorageOverwritePolicy.Fail, ContentChecksum.Sha256(SHA256.HashData(content)), content.Length)
            { RecordCheckpointAsync = (checkpoint, _) => { state = checkpoint.ProviderState; return Task.CompletedTask; } },
            null, CancellationToken.None));
        Assert.True(await _provider.ExistsAsync(partial, CancellationToken.None));

        await _provider.AbortTransferAsync(key, state!, CancellationToken.None);

        Assert.False(await _provider.ExistsAsync(partial, CancellationToken.None));
    }

    private sealed class BreakingStream(byte[] content) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            return read > 0 ? read : throw new IOException("The source broke.");
        }
    }

    [Fact]
    public async Task Put_CheckpointsPerInterval_NotPerBuffer()
    {
        var content = RandomNumberGenerator.GetBytes(20 * 1024 * 1024);
        var checkpoints = new List<long>();

        await _provider.PutAsync(_key, new MemoryStream(content),
            new(StorageOverwritePolicy.Fail, ContentChecksum.Sha256(SHA256.HashData(content)), content.Length)
            { RecordCheckpointAsync = (checkpoint, _) => { checkpoints.Add(checkpoint.VerifiedByteOffset); return Task.CompletedTask; } },
            null, CancellationToken.None);

        Assert.Equal([0L, 8L * 1024 * 1024, 16L * 1024 * 1024], checkpoints);
        await _provider.DeleteAsync(_key, CancellationToken.None);
    }
}

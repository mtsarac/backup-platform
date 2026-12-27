using System.Buffers.Binary;
using System.Security.Cryptography;
using BackupPlatform.Encryption;

namespace BackupPlatform.UnitTests.Encryption;

public sealed class BpeSeekableStreamTests
{
    private static readonly RSA TenantKey = RSA.Create(4096);

    private static BpeRecipient[] Recipients() => [new(BpeRecipientType.TenantWrap, 1, TenantKey)];

    private static async Task<byte[]> EncryptAsync(byte[] data, int chunkSize = 1024)
    {
        using var output = new MemoryStream();
        await BpeEncryptor.EncryptAsync(new MemoryStream(data), output, data.Length, Recipients(), new BpeEncryptOptions(chunkSize));
        return output.ToArray();
    }

    private static Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>> UnwrapDek() =>
        (recipients, _) =>
        {
            var keyId = BpeFormat.KeyId(TenantKey);
            foreach (var recipient in recipients.Where(item => item.KeyId == keyId))
            {
                try
                {
                    var dek = TenantKey.Decrypt(recipient.WrappedDek, RSAEncryptionPadding.OaepSHA256);
                    if (dek.Length == BpeFormat.DekLength) return Task.FromResult(dek);
                }
                catch (CryptographicException)
                {
                    throw new BpeFormatException("The wrapped key is invalid.");
                }
            }
            throw new BpeFormatException("No recipient matches the supplied private key.");
        };

    [Theory]
    [InlineData(0, 64)]
    [InlineData(1, 64)]
    [InlineData(1024, 64)]
    [InlineData(3 * 1024 + 7, 64)]
    public async Task SequentialReadMatchesPlaintext(int size, int chunkSize)
    {
        var data = RandomNumberGenerator.GetBytes(size);
        var artifact = await EncryptAsync(data, chunkSize);
        await using var stream = await BpeSeekableStream.OpenAsync(new MemoryStream(artifact), UnwrapDek());
        Assert.True(stream.CanSeek);
        Assert.Equal(size, stream.Length);
        using var plain = new MemoryStream();
        await stream.CopyToAsync(plain);
        Assert.Equal(data, plain.ToArray());
    }

    [Fact]
    public async Task RandomSeeksReadOnlyTheTargetedChunks()
    {
        var data = RandomNumberGenerator.GetBytes(17 * 1024 + 13);
        var artifact = await EncryptAsync(data, 1024);
        await using var stream = await BpeSeekableStream.OpenAsync(new MemoryStream(artifact), UnwrapDek());
        var positions = new[] { 0, 1023, 1024, 4096, 8191, 16384, data.Length - 1, 2048, 0, data.Length - 13 };
        foreach (var position in positions)
        {
            stream.Position = position;
            var length = Math.Min(37, data.Length - position);
            var buffer = new byte[length];
            var read = await stream.ReadAsync(buffer);
            Assert.Equal(length, read);
            Assert.Equal(data.AsSpan(position, length).ToArray(), buffer);
            Assert.Equal(position + length, stream.Position);
        }
        stream.Seek(-10, SeekOrigin.End);
        var tail = new byte[10];
        Assert.Equal(10, await stream.ReadAsync(tail));
        Assert.Equal(data.AsSpan(data.Length - 10).ToArray(), tail);
    }

    [Fact]
    public async Task DamagedChunkFailsOnlyWhenThatChunkIsRead()
    {
        var data = RandomNumberGenerator.GetBytes(5 * 1024);
        var artifact = await EncryptAsync(data, 1024);
        var headerLength = (int)BinaryPrimitives.ReadUInt32BigEndian(artifact.AsSpan(8, 4));
        var chunk2Offset = 12 + headerLength + 2 * (1024 + BpeFormat.TagLength);
        artifact[chunk2Offset + 10] ^= 1;
        await using var stream = await BpeSeekableStream.OpenAsync(new MemoryStream(artifact), UnwrapDek());
        var first = new byte[1024];
        Assert.Equal(1024, await stream.ReadAsync(first));
        Assert.Equal(data.AsSpan(0, 1024).ToArray(), first);
        stream.Position = 2 * 1024;
        await Assert.ThrowsAsync<BpeFormatException>(async () => await stream.ReadExactlyAsync(new byte[64]));
    }

    [Fact]
    public async Task TruncatedCiphertextIsRejected()
    {
        var artifact = await EncryptAsync(RandomNumberGenerator.GetBytes(4 * 1024), 1024);
        await Assert.ThrowsAsync<BpeFormatException>(() => BpeSeekableStream.OpenAsync(new MemoryStream(artifact[..^1]), UnwrapDek()));
    }

    [Fact]
    public async Task HeaderMacMismatchIsRejected()
    {
        var artifact = await EncryptAsync(RandomNumberGenerator.GetBytes(1024), 1024);
        var headerLength = (int)BinaryPrimitives.ReadUInt32BigEndian(artifact.AsSpan(8, 4));
        artifact[12 + headerLength - 1] ^= 1;
        await Assert.ThrowsAsync<BpeFormatException>(() => BpeSeekableStream.OpenAsync(new MemoryStream(artifact), UnwrapDek()));
    }

    [Fact]
    public async Task ReadsAcrossChunkBoundariesWithSmallBuffers()
    {
        var data = RandomNumberGenerator.GetBytes(3 * 1024 + 5);
        var artifact = await EncryptAsync(data, 1024);
        await using var stream = await BpeSeekableStream.OpenAsync(new MemoryStream(artifact), UnwrapDek());
        using var output = new MemoryStream();
        var buffer = new byte[13];
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0) await output.WriteAsync(buffer.AsMemory(0, read));
        Assert.Equal(data, output.ToArray());
    }
}

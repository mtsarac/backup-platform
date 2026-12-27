using System.Security.Cryptography;
using BackupPlatform.Encryption;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupArchiveReader : IAsyncDisposable
{
    private readonly Stream _plain;
    private bool _disposed;

    internal BackupArchiveReader(Stream plain, BackupArchiveIndex index)
    {
        _plain = plain;
        Index = index;
    }

    public BackupArchiveIndex Index { get; }

    public async Task<Stream> OpenFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var file = Index.GetFileWithZip(path) ?? throw new BackupArchiveException("path_not_found");
        return await OpenFileAsync(_plain, file.Zip, file.SizeBytes, file.Sha256, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<Stream> OpenFileAsync(Stream plain, ZipRecord zip, long sizeBytes, string sha256, CancellationToken cancellationToken)
    {
        if (zip.UncompressedSize != sizeBytes) throw new BackupArchiveException("archive_damaged");
        try
        {
            var content = await ZipDirectory.OpenContentAsync(plain, zip, cancellationToken).ConfigureAwait(false);
            return new VerifiedContentStream(content, sizeBytes, sha256);
        }
        catch (BpeFormatException)
        {
            throw new BackupArchiveException("integrity_mismatch");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _plain.DisposeAsync().ConfigureAwait(false);
    }
}

public sealed class VerifiedContentStream : Stream
{
    private readonly Stream _inner;
    private readonly long _expectedSize;
    private readonly string _expectedSha256;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _read;
    private bool _verified;

    internal VerifiedContentStream(Stream inner, long expectedSize, string expectedSha256)
    {
        _inner = inner;
        _expectedSize = expectedSize;
        _expectedSha256 = expectedSha256;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _expectedSize;
    public override long Position { get => _read; set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_verified) return 0;
        if (_expectedSize == 0) { Verify(); return 0; }
        if (_read == _expectedSize) return 0;
        int read;
        try
        {
            read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (BpeFormatException)
        {
            throw new BackupArchiveException("integrity_mismatch");
        }
        if (read == 0)
        {
            Verify();
            return 0;
        }
        _read += read;
        if (_read > _expectedSize) throw new BackupArchiveException("archive_damaged");
        _hash.AppendData(buffer.Span[..read]);
        if (_read == _expectedSize) Verify();
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private void Verify()
    {
        var actual = Convert.ToHexStringLower(_hash.GetHashAndReset());
        if (_read != _expectedSize || !string.Equals(actual, _expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new BackupArchiveException("integrity_mismatch");
        _verified = true;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hash.Dispose();
            _inner.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        _hash.Dispose();
        await _inner.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}

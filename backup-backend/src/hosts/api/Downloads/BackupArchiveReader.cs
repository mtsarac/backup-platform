using System.IO.Compression;
using System.Security.Cryptography;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupArchiveReader : IAsyncDisposable
{
    private const string ContentPrefix = "content/";
    private readonly Stream _plain;
    private readonly ZipArchive _zip;
    private bool _disposed;

    internal BackupArchiveReader(Stream plain, ZipArchive zip, BackupArchiveIndex index)
    {
        _plain = plain;
        _zip = zip;
        Index = index;
    }

    public BackupArchiveIndex Index { get; }

    public Task<Stream> OpenFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = BackupArchiveIndex.ValidatePath(path);
        var file = Index.GetFile(normalized) ?? throw new BackupArchiveException("path_not_found");
        var entry = _zip.GetEntry(ContentPrefix + normalized) ?? throw new BackupArchiveException("archive_damaged");
        if (entry.Length != file.SizeBytes) throw new BackupArchiveException("archive_damaged");
        return Task.FromResult<Stream>(new VerifiedContentStream(entry.Open(), file.SizeBytes, file.Sha256));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _zip.Dispose();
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
        if (_verified || _read == _expectedSize) return 0;
        var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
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
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}

using System.Buffers;
using System.Security.Cryptography;

namespace BackupPlatform.Encryption;

public sealed class BpeSeekableStream : Stream
{
    private const long CacheLimitBytes = 2L * 1024 * 1024;
    private const int CacheLimitChunks = 8;

    private readonly Stream _ciphertext;
    private readonly BpeFormat.Core _core;
    private readonly byte[] _coreHash;
    private readonly byte[] _dek;
    private readonly AesGcm _aes;
    private readonly long _plaintextStart;
    private readonly long _chunkCount;
    private readonly Dictionary<long, byte[]> _cache = [];
    private readonly LinkedList<long> _order = new();
    private long _cachedBytes;
    private long _position;
    private bool _disposed;

    private BpeSeekableStream(Stream ciphertext, BpeFormat.Core core, byte[] coreHash, byte[] dek, long plaintextStart)
    {
        _ciphertext = ciphertext;
        _core = core;
        _coreHash = coreHash;
        _dek = dek;
        _plaintextStart = plaintextStart;
        _chunkCount = Math.Max(1, (core.SourceSize + core.ChunkSize - 1) / core.ChunkSize);
        var expectedLength = plaintextStart + core.SourceSize + _chunkCount * BpeFormat.TagLength;
        if (ciphertext.Length != expectedLength)
        {
            CryptographicOperations.ZeroMemory(dek);
            throw new BpeFormatException("Truncated artifact: ciphertext length does not match the header.");
        }
        _aes = new AesGcm(dek, BpeFormat.TagLength);
    }

    public static async Task<BpeSeekableStream> OpenAsync(Stream ciphertext,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>> unwrapDek, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        ArgumentNullException.ThrowIfNull(unwrapDek);
        if (!ciphertext.CanSeek) throw new ArgumentException("A seekable ciphertext stream is required.", nameof(ciphertext));
        ciphertext.Position = 0;
        var header = await BpeDecryptor.ReadHeaderAsync(ciphertext, cancellationToken).ConfigureAwait(false);
        var plaintextStart = ciphertext.Position;
        var dek = await unwrapDek(header.Recipients, cancellationToken).ConfigureAwait(false);
        try
        {
            if (dek.Length != BpeFormat.DekLength || !CryptographicOperations.FixedTimeEquals(header.Mac,
                BpeFormat.ComputeMac(dek, header.CoreHash, header.RecipientsJson)))
            {
                throw new BpeFormatException("Recipient list failed authentication.");
            }
            var stream = new BpeSeekableStream(ciphertext, header.Core, header.CoreHash, dek, plaintextStart);
            dek = [];
            return stream;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => false;
    public override long Length => _core.SourceSize;

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        ArgumentOutOfRangeException.ThrowIfNegative(target);
        _position = target;
        return _position;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (buffer.Length == 0 || _position >= Length) return 0;
        var total = 0;
        while (total < buffer.Length && _position < Length)
        {
            var chunkIndex = _position / _core.ChunkSize;
            var within = (int)(_position % _core.ChunkSize);
            var plainLength = (int)Math.Min(_core.ChunkSize, Length - chunkIndex * _core.ChunkSize);
            var sealedOffset = _plaintextStart + chunkIndex * ((long)_core.ChunkSize + BpeFormat.TagLength);
            var plain = await LoadChunkAsync(chunkIndex, plainLength, sealedOffset, cancellationToken).ConfigureAwait(false);
            var count = Math.Min(buffer.Length - total, plainLength - within);
            plain.AsSpan(within, count).CopyTo(buffer.Span[total..]);
            _position += count;
            total += count;
        }
        return total;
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

    private async Task<byte[]> LoadChunkAsync(long index, int plainLength, long sealedOffset, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(index, out var cached))
        {
            Touch(index);
            return cached;
        }
        var sealedLength = plainLength + BpeFormat.TagLength;
        var sealedBuffer = ArrayPool<byte>.Shared.Rent(sealedLength);
        var plain = new byte[plainLength];
        try
        {
            _ciphertext.Position = sealedOffset;
            var read = await ReadFullAsync(_ciphertext, sealedBuffer.AsMemory(0, sealedLength), cancellationToken).ConfigureAwait(false);
            if (read != sealedLength) throw new BpeFormatException($"Chunk {index} is truncated.");
            try
            {
                _aes.Decrypt(BpeFormat.ChunkNonce(_core.NoncePrefix, (ulong)index),
                    sealedBuffer.AsSpan(0, plainLength), sealedBuffer.AsSpan(plainLength, BpeFormat.TagLength),
                    plain, BpeFormat.ChunkAad(_coreHash, (ulong)index, index == _chunkCount - 1));
            }
            catch (CryptographicException)
            {
                throw new BpeFormatException($"Chunk {index} failed authentication (corrupt, reordered, or truncated).");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sealedBuffer.AsSpan(0, sealedLength));
            ArrayPool<byte>.Shared.Return(sealedBuffer);
        }
        if (plainLength <= CacheLimitBytes)
        {
            _cache.Add(index, plain);
            _order.AddFirst(index);
            _cachedBytes += plainLength;
            while (_cachedBytes > CacheLimitBytes || _order.Count > CacheLimitChunks)
            {
                var oldest = _order.Last!.Value;
                _order.RemoveLast();
                CryptographicOperations.ZeroMemory(_cache[oldest]);
                _cachedBytes -= _cache[oldest].Length;
                _cache.Remove(oldest);
            }
        }
        return plain;
    }

    private static async Task<int> ReadFullAsync(Stream input, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await input.ReadAsync(buffer[total..], cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
        }
        return total;
    }
    private void Touch(long index)
    {
        var node = _order.Find(index);
        if (node is not null && node != _order.First)
        {
            _order.Remove(node);
            _order.AddFirst(node);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public override void Flush() => ThrowIfDisposed();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            ClearCache();
            _aes.Dispose();
            CryptographicOperations.ZeroMemory(_dek);
            _ciphertext.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            ClearCache();
            _aes.Dispose();
            CryptographicOperations.ZeroMemory(_dek);
            await _ciphertext.DisposeAsync().ConfigureAwait(false);
        }
        GC.SuppressFinalize(this);
    }

    private void ClearCache()
    {
        foreach (var entry in _cache.Values) CryptographicOperations.ZeroMemory(entry);
        _cache.Clear();
        _order.Clear();
        _cachedBytes = 0;
    }
}

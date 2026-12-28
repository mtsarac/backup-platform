using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BackupPlatform.Api.Downloads;

internal static class ZipSignatures
{
    public const uint Local = 0x04034B50;
    public const uint Central = 0x02014B50;
    public const uint End = 0x06054B50;
    public const uint Zip64End = 0x06064B50;
    public const uint Zip64Locator = 0x07064B50;
    public const uint DataDescriptor = 0x08074B50;
}

internal readonly record struct ZipRecord(long LocalOffset, long CompressedSize, long UncompressedSize, ushort Method);

internal static class ZipDirectory
{
    private const int MaxDirectoryBytes = 64 * 1024 * 1024;

    public static async Task<Dictionary<string, ZipRecord>> ReadAsync(Stream plain, int maxEntries, CancellationToken cancellationToken)
    {
        if (!plain.CanSeek) throw new BackupArchiveException("archive_damaged");
        var tailLength = (int)Math.Min(plain.Length, 65557);
        if (tailLength < 22) throw new BackupArchiveException("archive_damaged");
        var tail = new byte[tailLength];
        plain.Position = plain.Length - tailLength;
        if (await ReadFullAsync(plain, tail, cancellationToken).ConfigureAwait(false) != tailLength)
            throw new BackupArchiveException("archive_damaged");

        var end = -1;
        for (var i = tailLength - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == ZipSignatures.End)
            {
                var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20));
                if (i + 22 + commentLen == tailLength)
                {
                    end = i;
                    break;
                }
            }
        }
        if (end < 0) throw new BackupArchiveException("archive_damaged");

        var disk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 4));
        var startDisk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 6));
        var diskEntries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 8));
        long entries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 10));
        long directorySize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 12));
        long directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        if (disk != 0 || startDisk != 0 || diskEntries != entries)
            throw new BackupArchiveException("archive_damaged");

        if (entries == 0xFFFF || directorySize == 0xFFFFFFFF || directoryOffset == 0xFFFFFFFF)
        {
            if (end < 20 || BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end - 20)) != ZipSignatures.Zip64Locator)
                throw new BackupArchiveException("archive_damaged");
            var zip64Offset = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(end - 12));
            if (zip64Offset < 0 || zip64Offset > plain.Length - 56)
                throw new BackupArchiveException("archive_damaged");
            var zip64 = new byte[56];
            plain.Position = zip64Offset;
            if (await ReadFullAsync(plain, zip64, cancellationToken).ConfigureAwait(false) != 56
                || BinaryPrimitives.ReadUInt32LittleEndian(zip64.AsSpan(0)) != ZipSignatures.Zip64End)
            {
                throw new BackupArchiveException("archive_damaged");
            }
            entries = BinaryPrimitives.ReadInt64LittleEndian(zip64.AsSpan(32));
            directorySize = BinaryPrimitives.ReadInt64LittleEndian(zip64.AsSpan(40));
            directoryOffset = BinaryPrimitives.ReadInt64LittleEndian(zip64.AsSpan(48));
        }

        if (entries < 0 || directorySize < 0 || directoryOffset < 0)
            throw new BackupArchiveException("archive_damaged");
        if (entries > maxEntries)
            throw new BackupArchiveException("backup_too_large_to_browse");
        if (directorySize > MaxDirectoryBytes || directoryOffset > plain.Length - directorySize)
            throw new BackupArchiveException("archive_damaged");

        var records = new Dictionary<string, ZipRecord>((int)entries, StringComparer.Ordinal);
        plain.Position = directoryOffset;
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            var remaining = directorySize;
            var buffered = 0;
            var offset = 0;

            async ValueTask EnsureBufferedAsync(int needed)
            {
                if (buffered - offset >= needed) return;
                if (offset > 0)
                {
                    Buffer.BlockCopy(buffer, offset, buffer, 0, buffered - offset);
                    buffered -= offset;
                    offset = 0;
                }
                while (buffered < needed && remaining > 0)
                {
                    var toRead = (int)Math.Min(buffer.Length - buffered, remaining);
                    var read = await plain.ReadAsync(buffer.AsMemory(buffered, toRead), cancellationToken).ConfigureAwait(false);
                    if (read <= 0) throw new BackupArchiveException("archive_damaged");
                    buffered += read;
                    remaining -= read;
                }
                if (buffered < needed) throw new BackupArchiveException("archive_damaged");
            }

            for (var i = 0; i < (int)entries; i++)
            {
                await EnsureBufferedAsync(46).ConfigureAwait(false);
                var header = buffer.AsSpan(offset, 46);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) != ZipSignatures.Central)
                    throw new BackupArchiveException("archive_damaged");
                var method = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(10));
                var compressed = (long)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20));
                var uncompressed = (long)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(24));
                var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(28));
                var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(30));
                var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(32));
                var localOffset = (long)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(42));
                var total = 46 + nameLength + extraLength + commentLength;
                if (method is not (0 or 8))
                    throw new BackupArchiveException("archive_damaged");
                await EnsureBufferedAsync(total).ConfigureAwait(false);
                if (uncompressed == 0xFFFFFFFF || compressed == 0xFFFFFFFF || localOffset == 0xFFFFFFFF)
                {
                    ReadZip64Extra(buffer.AsSpan(offset + 46 + nameLength, extraLength), ref compressed, ref uncompressed, ref localOffset);
                }
                if (compressed < 0 || uncompressed < 0 || localOffset < 0 || localOffset > directoryOffset - 30
                    || compressed > directoryOffset - localOffset - 30)
                {
                    throw new BackupArchiveException("archive_damaged");
                }
                var name = Encoding.UTF8.GetString(buffer, offset + 46, nameLength);
                if (!records.TryAdd(name, new ZipRecord(localOffset, compressed, uncompressed, method)))
                    throw new BackupArchiveException("archive_damaged");
                offset += total;
            }
            if (remaining != 0 || offset != buffered) throw new BackupArchiveException("archive_damaged");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return records;
    }

    private static void ReadZip64Extra(ReadOnlySpan<byte> extra, ref long compressed, ref long uncompressed, ref long localOffset)
    {
        var position = 0;
        while (position + 4 <= extra.Length)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(position));
            var size = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(position + 2));
            position += 4;
            if (position + size > extra.Length) throw new BackupArchiveException("archive_damaged");
            var data = extra.Slice(position, size);
            position += size;
            if (id != 0x0001) continue;
            var offset = 0;
            if (uncompressed == 0xFFFFFFFF)
            {
                if (offset + 8 > data.Length) throw new BackupArchiveException("archive_damaged");
                uncompressed = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(offset));
                offset += 8;
            }
            if (compressed == 0xFFFFFFFF)
            {
                if (offset + 8 > data.Length) throw new BackupArchiveException("archive_damaged");
                compressed = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(offset));
                offset += 8;
            }
            if (localOffset == 0xFFFFFFFF)
            {
                if (offset + 8 > data.Length) throw new BackupArchiveException("archive_damaged");
                localOffset = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(offset));
            }
            return;
        }
        throw new BackupArchiveException("archive_damaged");
    }

    public static async Task<Stream> OpenContentAsync(Stream plain, ZipRecord record, CancellationToken cancellationToken)
    {
        if (record.LocalOffset < 0 || record.LocalOffset > plain.Length - 30)
            throw new BackupArchiveException("archive_damaged");
        var header = new byte[30];
        plain.Position = record.LocalOffset;
        if (await ReadFullAsync(plain, header, cancellationToken).ConfigureAwait(false) != 30
            || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0)) != ZipSignatures.Local)
        {
            throw new BackupArchiveException("archive_damaged");
        }
        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26));
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
        var dataOffset = record.LocalOffset + 30 + nameLength + extraLength;
        if (dataOffset < 0 || record.CompressedSize < 0 || dataOffset > plain.Length - record.CompressedSize)
            throw new BackupArchiveException("archive_damaged");
        plain.Position = dataOffset;
        var bounded = new BoundedReadStream(plain, record.CompressedSize);
        return record.Method == 0 ? bounded : new DeflateIntegrityStream(new DeflateStream(bounded, CompressionMode.Decompress, leaveOpen: false));
    }

    private static async Task<int> ReadFullAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    private sealed class DeflateIntegrityStream(DeflateStream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            try { return inner.Read(buffer, offset, count); }
            catch (InvalidDataException) { throw new BackupArchiveException("integrity_mismatch"); }
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); }
            catch (InvalidDataException) { throw new BackupArchiveException("integrity_mismatch"); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class BoundedReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _length;
        private long _remaining;

        public BoundedReadStream(Stream inner, long length)
        {
            _inner = inner;
            _length = length;
            _remaining = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _length - _remaining; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining == 0) return 0;
            var read = await _inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

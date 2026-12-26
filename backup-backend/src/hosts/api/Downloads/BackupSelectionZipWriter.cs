using System.Buffers;
using System.Buffers.Binary;
using System.Text;
namespace BackupPlatform.Api.Downloads;

public sealed class BackupSelectionZipWriter(Stream output, CancellationToken cancellationToken)
{
    private const uint LocalHeaderSignature = 0x04034B50;
    private const uint CentralHeaderSignature = 0x02014B50;
    private const uint DataDescriptorSignature = 0x08074B50;
    private const uint EndOfCentralDirectorySignature = 0x06054B50;
    private const ushort VersionNeeded = 20;
    private const ushort DataDescriptorFlag = 0x0008;
    private const ushort Utf8Flag = 0x0800;
    private const int BufferSize = 64 * 1024;
    private readonly List<CentralRecord> _records = [];
    private long _offset;

    public async Task AddDirectoryAsync(string name)
    {
        var entryName = name.EndsWith('/') ? name : name + "/";
        var bytes = Encoding.UTF8.GetBytes(entryName);
        var header = new byte[30];
        WriteHeader(header, bytes.Length, flags: Utf8Flag, crc: 0, size: 0);
        await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        _offset += header.Length + bytes.Length;
        _records.Add(new CentralRecord(bytes, 0, 0, _offset - header.Length - bytes.Length, Utf8Flag));
    }

    public async Task AddFileAsync(string name, Stream content, long expectedSize)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        var localOffset = _offset;
        var header = new byte[30];
        WriteHeader(header, bytes.Length, flags: DataDescriptorFlag | Utf8Flag, crc: 0, size: 0);
        await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        _offset += header.Length + bytes.Length;

        var crc = new Crc32Calculator();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long size = 0;
        try
        {
            while (true)
            {
                var read = await content.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                size += read;
                if (size > expectedSize) throw new BackupArchiveException("archive_damaged");
                crc.Append(buffer.AsSpan(0, read));
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                _offset += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        var checksum = crc.Value;
        var descriptor = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(0), DataDescriptorSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(4), checksum);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(8), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(12), (uint)size);
        await output.WriteAsync(descriptor, cancellationToken).ConfigureAwait(false);
        _offset += descriptor.Length;
        _records.Add(new CentralRecord(bytes, checksum, size, localOffset, DataDescriptorFlag | Utf8Flag));
    }

    public async Task FinishAsync()
    {
        var centralOffset = _offset;
        foreach (var record in _records)
        {
            var header = new byte[46];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), CentralHeaderSignature);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), VersionNeeded);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), VersionNeeded);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), record.Flags);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), record.Crc);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)record.Size);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), (uint)record.Size);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), (ushort)record.Name.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(36), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(38), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(42), (uint)record.LocalOffset);
            await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(record.Name, cancellationToken).ConfigureAwait(false);
            _offset += header.Length + record.Name.Length;
        }
        var centralSize = _offset - centralOffset;
        var end = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(0), EndOfCentralDirectorySignature);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(4), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), (ushort)_records.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), (ushort)_records.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), (uint)centralSize);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16), (uint)centralOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(20), 0);
        await output.WriteAsync(end, cancellationToken).ConfigureAwait(false);
    }

    private static void WriteHeader(Span<byte> header, int nameLength, ushort flags, uint crc, long size)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(header, LocalHeaderSignature);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], VersionNeeded);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], flags);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[14..], crc);
        BinaryPrimitives.WriteUInt32LittleEndian(header[18..], (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(header[22..], (uint)size);
        BinaryPrimitives.WriteUInt16LittleEndian(header[26..], (ushort)nameLength);
        BinaryPrimitives.WriteUInt16LittleEndian(header[28..], 0);
    }

    private sealed record CentralRecord(byte[] Name, uint Crc, long Size, long LocalOffset, ushort Flags);

    private sealed class Crc32Calculator
    {
        private static readonly uint[] Table = CreateTable();
        private uint _value = 0xFFFFFFFF;

        public uint Value => ~_value;

        public void Append(ReadOnlySpan<byte> bytes)
        {
            foreach (var value in bytes) _value = Table[(_value ^ value) & 0xFF] ^ (_value >> 8);
        }

        private static uint[] CreateTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                var entry = i;
                for (var bit = 0; bit < 8; bit++) entry = (entry & 1) == 1 ? 0xEDB88320 ^ (entry >> 1) : entry >> 1;
                table[i] = entry;
            }
            return table;
        }
    }
}

using System.Buffers;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupSelectionStreamer
{
    private const int BufferSize = 64 * 1024;

    internal static async Task WriteAsync(Stream output, Stream plainZip, BackupSelection selection, CancellationToken cancellationToken)
    {
        if (IsSingleFile(selection))
        {
            await WriteSingleFileAsync(output, plainZip, selection.Files[0], cancellationToken).ConfigureAwait(false);
            return;
        }
        await WriteZipAsync(output, plainZip, selection, cancellationToken).ConfigureAwait(false);
    }

    public static bool IsSingleFile(BackupSelection selection) =>
        selection.Paths.Count == 1 && selection.Files.Count == 1 &&
        string.Equals(selection.Paths[0], selection.Files[0].Path, StringComparison.Ordinal);

    private static async Task WriteSingleFileAsync(Stream output, Stream plainZip, BackupSelectedFile file, CancellationToken cancellationToken)
    {
        await using var content = await BackupArchiveReader.OpenFileAsync(plainZip, file.Zip, file.SizeBytes, file.Sha256Checksum, cancellationToken).ConfigureAwait(false);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize * 2);
        try
        {
            var heldLength = 0;
            long written = 0;
            while (true)
            {
                var read = await content.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false);
                if (heldLength > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(BufferSize, heldLength), cancellationToken).ConfigureAwait(false);
                    written += heldLength;
                }
                if (read == 0) break;
                buffer.AsSpan(0, read).CopyTo(buffer.AsSpan(BufferSize));
                heldLength = read;
            }
            if (written != file.SizeBytes) throw new BackupArchiveException("integrity_mismatch");
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task WriteZipAsync(Stream output, Stream plainZip, BackupSelection selection, CancellationToken cancellationToken)
    {
        var writer = new BackupSelectionZipWriter(output, cancellationToken);
        long declared = 0;
        var limit = checked(selection.TotalSizeBytes + (long)(selection.Paths.Count + selection.Files.Count) * (BackupArchiveLimits.MaxPathLength + 128) + 65536);
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, modifiedUtc) in selection.Folders)
        {
            var safeDir = BackupArchiveIndex.SanitizeZipPath(path);
            if (seenDirectories.Add(safeDir))
                await writer.AddDirectoryAsync(safeDir, modifiedUtc).ConfigureAwait(false);
            ReserveParents(safeDir);
        }
        var safeFilePaths = selection.Files.Select(file => BackupArchiveIndex.SanitizeZipPath(file.Path)).ToArray();
        foreach (var path in safeFilePaths) ReserveParents(path);
        for (var i = 0; i < selection.Files.Count; i++)
        {
            var file = selection.Files[i];
            var safePath = MakeUniqueZipPath(safeFilePaths[i], seenDirectories);
            declared += file.SizeBytes + safePath.Length + 128;
            if (declared > limit) throw new BackupArchiveException("selection_too_large");
            await using var content = await BackupArchiveReader.OpenFileAsync(plainZip, file.Zip, file.SizeBytes, file.Sha256Checksum, cancellationToken).ConfigureAwait(false);
            await writer.AddFileAsync(safePath, content, file.SizeBytes, file.ModifiedUtc).ConfigureAwait(false);
        }
        await writer.FinishAsync().ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);

        void ReserveParents(string path)
        {
            for (var slash = path.LastIndexOf('/'); slash >= 0; slash = path.LastIndexOf('/', slash - 1))
                seenDirectories.Add(path[..slash]);
        }
    }

    private static string MakeUniqueZipPath(string candidate, HashSet<string> used)
    {
        if (used.Add(candidate)) return candidate;
        var slash = candidate.LastIndexOf('/');
        var dir = slash >= 0 ? candidate[..(slash + 1)] : string.Empty;
        var file = slash >= 0 ? candidate[(slash + 1)..] : candidate;
        var dot = file.LastIndexOf('.');
        var stem = dot > 0 ? file.AsSpan(0, dot) : file.AsSpan();
        var extension = dot > 0 ? file.AsSpan(dot) : [];
        for (var n = 2; ; n++)
        {
            var suffix = $" ({n})";
            var maxName = BackupArchiveLimits.MaxNameLength - suffix.Length;
            var ext = BackupArchiveIndex.TruncateSegment(extension, maxName - 1).TrimEnd(" .");
            var shortStem = BackupArchiveIndex.TruncateSegment(stem, maxName - ext.Length);
            var next = $"{dir}{shortStem}{suffix}{ext}";
            if (used.Add(next)) return next;
        }
    }
}

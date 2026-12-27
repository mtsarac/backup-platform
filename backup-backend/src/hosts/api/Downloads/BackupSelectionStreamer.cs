using System.Buffers;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupSelectionStreamer
{
    private const int BufferSize = 64 * 1024;

    public static Task WriteAsync(HttpContext context, BackupArchiveReader reader, BackupSelection selection, CancellationToken cancellationToken) =>
        WriteAsync(context.Response.Body, reader, selection, cancellationToken);

    public static async Task WriteAsync(Stream output, BackupArchiveReader reader, BackupSelection selection, CancellationToken cancellationToken)
    {
        if (IsSingleFile(selection))
        {
            await WriteSingleFileAsync(output, reader, selection.Files[0], cancellationToken).ConfigureAwait(false);
            return;
        }
        await WriteZipAsync(output, reader, selection, cancellationToken).ConfigureAwait(false);
    }

    public static bool IsSingleFile(BackupSelection selection) =>
        selection.Paths.Count == 1 && selection.Files.Count == 1 &&
        string.Equals(selection.Paths[0], selection.Files[0].Path, StringComparison.Ordinal);

    private static async Task WriteSingleFileAsync(Stream output, BackupArchiveReader reader, BackupSelectedFile file, CancellationToken cancellationToken)
    {
        await using var content = await reader.OpenFileAsync(file.Path, cancellationToken).ConfigureAwait(false);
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

    private static async Task WriteZipAsync(Stream output, BackupArchiveReader reader, BackupSelection selection, CancellationToken cancellationToken)
    {
        var writer = new BackupSelectionZipWriter(output, cancellationToken);
        long declared = 0;
        var limit = checked(selection.TotalSizeBytes + (long)(selection.Paths.Count + selection.Files.Count) * (BackupArchiveLimits.MaxPathLength + 128) + 65536);
        foreach (var path in reader.Index.FolderPaths(selection.Paths))
        {
            BackupArchiveIndex.ValidatePath(path);
            await writer.AddDirectoryAsync(path, reader.Index.GetModifiedUtc(path)).ConfigureAwait(false);
        }
        foreach (var file in selection.Files)
        {
            BackupArchiveIndex.ValidatePath(file.Path);
            declared += file.SizeBytes + file.Path.Length + 128;
            if (declared > limit) throw new BackupArchiveException("selection_too_large");
            await using var content = await reader.OpenFileAsync(file.Path, cancellationToken).ConfigureAwait(false);
            await writer.AddFileAsync(file.Path, content, file.SizeBytes, file.ModifiedUtc).ConfigureAwait(false);
        }
        await writer.FinishAsync().ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

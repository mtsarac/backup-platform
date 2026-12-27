using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Encryption;

namespace BackupPlatform.Api.Downloads;

public static class BackupArchiveLimits
{
    public const int MaxEntries = 500_000;
    public const int MaxSelectionPaths = 5_000;
    public const int MaxSelectedFiles = 10_000;
    public const int MaxDepth = 64;
    public const int MaxNameLength = 255;
    public const int MaxPathLength = 1024;
    public const int MaxManifestBytes = 64 * 1024 * 1024;
    public const int MaxPageSize = 200;
    public const int MaxSearchLength = 200;
    public const long MaxFileSizeBytes = 100L * 1024 * 1024 * 1024;
    public const long MaxTotalDeclaredBytes = (4L << 30) - (64L << 20);
    public const long CacheBytes = 128L * 1024 * 1024;
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);
}

public sealed class BackupArchiveException(string code) : Exception($"Backup archive request failed: {code}")
{
    public string Code { get; } = code;
}

public sealed record BackupFileListRequest(string Path = "", string? Search = null, int Page = 1, int PageSize = 100);
public sealed record BackupFileEntry(string Name, string Path, bool IsFolder, long SizeBytes, DateTimeOffset ModifiedUtc);
public sealed record BackupFileListResult(string Path, IReadOnlyList<BackupFileEntry> Items, int Page, int PageSize, int TotalCount, int SkippedEntries = 0);
public sealed record BackupSelectedFile(string Path, long SizeBytes, string Sha256Checksum, DateTimeOffset ModifiedUtc);
public sealed record BackupSelection(IReadOnlyList<string> Paths, IReadOnlyList<BackupSelectedFile> Files, long TotalSizeBytes, string Filename, string DisplayName);

public static class BackupArchive
{
    private const string ManifestName = "manifest.json";
    private const string ContentPrefix = "content/";

    public static async Task<BackupArchiveIndex> LoadIndexAsync(Stream ciphertext, bool encrypted,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var plain = encrypted ? await BpeSeekableStream.OpenAsync(ciphertext, unwrapDek!, cancellationToken).ConfigureAwait(false) : ciphertext;
            var directory = await ZipDirectory.ReadAsync(plain, BackupArchiveLimits.MaxEntries, cancellationToken).ConfigureAwait(false);
            return await BuildIndex(plain, directory, BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (BpeFormatException)
        {
            throw new BackupArchiveException("integrity_mismatch");
        }
    }

    public static Task<BackupArchiveReader> OpenAsync(Stream ciphertext, bool encrypted,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek, CancellationToken cancellationToken = default) =>
        OpenAsync(ciphertext, encrypted, unwrapDek, null, cancellationToken);

    public static Task<BackupArchiveReader> OpenWithIndexAsync(Stream ciphertext, bool encrypted,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek, BackupArchiveIndex index, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        return OpenAsync(ciphertext, encrypted, unwrapDek, index, cancellationToken);
    }

    public static async Task<BackupArchiveReader> OpenAsync(Stream ciphertext, bool encrypted,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek, BackupArchiveIndex? cachedIndex, CancellationToken cancellationToken = default)
    {
        if (encrypted && unwrapDek is null) throw new BackupArchiveException("key_unavailable");
        Stream plain;
        try
        {
            plain = encrypted ? await BpeSeekableStream.OpenAsync(ciphertext, unwrapDek!, cancellationToken).ConfigureAwait(false) : ciphertext;
        }
        catch (BpeFormatException)
        {
            throw new BackupArchiveException("integrity_mismatch");
        }
        try
        {
            var index = cachedIndex ?? await BuildIndex(plain, await ZipDirectory.ReadAsync(plain, BackupArchiveLimits.MaxEntries, cancellationToken).ConfigureAwait(false),
                BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes, cancellationToken).ConfigureAwait(false);
            return new BackupArchiveReader(plain, index);
        }
        catch (BpeFormatException)
        {
            await plain.DisposeAsync().ConfigureAwait(false);
            throw new BackupArchiveException("integrity_mismatch");
        }
        catch
        {
            await plain.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
    private static JsonDocument ParseManifest(byte[] bytes)
    {
        try { return JsonDocument.Parse(bytes); }
        catch (JsonException) { throw new BackupArchiveException("archive_damaged"); }
    }


    public static async Task<BackupArchiveIndex> BuildIndexAsync(Stream plainZip, string? archiveName, int maxEntries, long maxCacheBytes,
        CancellationToken cancellationToken = default)
    {
        var directory = await ZipDirectory.ReadAsync(plainZip, maxEntries, cancellationToken).ConfigureAwait(false);
        return await BuildIndex(plainZip, directory, maxEntries, maxCacheBytes, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<BackupArchiveIndex> BuildIndex(Stream plain, Dictionary<string, ZipRecord> zip, int maxEntries, long maxCacheBytes,
        CancellationToken cancellationToken)
    {
        if (!zip.TryGetValue(ManifestName, out var manifestRecord)) throw new BackupArchiveException("archive_damaged");
        if (manifestRecord.UncompressedSize > BackupArchiveLimits.MaxManifestBytes) throw new BackupArchiveException("backup_too_large_to_browse");
        using var document = await ReadManifestDocumentAsync(plain, manifestRecord, cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("Version", out var version) || !version.TryGetInt32(out var versionNumber) || versionNumber != 1
            || !document.RootElement.TryGetProperty("Files", out var filesElement) || filesElement.ValueKind != JsonValueKind.Array)
        {
            throw new BackupArchiveException("archive_damaged");
        }
        if (filesElement.GetArrayLength() > maxEntries) throw new BackupArchiveException("backup_too_large_to_browse");

        var zipNames = new HashSet<string>(zip.Keys, StringComparer.Ordinal);
        foreach (var name in zipNames)
            if (name != ManifestName && !name.StartsWith(ContentPrefix, StringComparison.Ordinal)) throw new BackupArchiveException("archive_damaged");
        var records = new List<BackupArchiveIndex.Record>(filesElement.GetArrayLength());
        var hashes = new List<byte>(filesElement.GetArrayLength() * 32);
        var byPath = new Dictionary<string, int>(filesElement.GetArrayLength(), StringComparer.Ordinal);
        var seenSkippedPaths = new HashSet<string>(StringComparer.Ordinal);
        var skipped = 0;
        Span<byte> hashBuffer = stackalloc byte[32];
        foreach (var item in filesElement.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("RelativePath", out var pathProperty) || pathProperty.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("SizeBytes", out var sizeProperty) || sizeProperty.ValueKind != JsonValueKind.Number
                || !item.TryGetProperty("Sha256Checksum", out var checksumProperty) || checksumProperty.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("LastWriteTimeUtc", out var modifiedProperty) || modifiedProperty.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("IsDirectory", out var directoryProperty) || directoryProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !item.TryGetProperty("IsSymlink", out var symlinkProperty) || symlinkProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new BackupArchiveException("archive_damaged");
            }
            var rawPath = pathProperty.GetString()!;
            string path;
            bool withinDisplayBounds;
            try
            {
                path = BackupArchiveIndex.ValidateStructure(rawPath);
                withinDisplayBounds = BackupArchiveIndex.IsWithinDisplayBounds(path);
            }
            catch (BackupArchiveException)
            {
                throw new BackupArchiveException("archive_damaged");
            }
            var isDirectory = directoryProperty.GetBoolean();
            var isSymlink = symlinkProperty.GetBoolean();
            if (!sizeProperty.TryGetInt64(out var size) || size < 0 || size > BackupArchiveLimits.MaxFileSizeBytes)
                throw new BackupArchiveException("archive_damaged");
            if (!DateTimeOffset.TryParse(modifiedProperty.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var modified))
                throw new BackupArchiveException("archive_damaged");
            var checksum = checksumProperty.GetString()!;
            if (!isSymlink && (byPath.ContainsKey(path) || seenSkippedPaths.Contains(path)))
                throw new BackupArchiveException("archive_damaged");
            ZipRecord zipRecord = default;
            if (!isDirectory && !isSymlink)
            {
                if (checksum.Length != 64 || !checksum.All(char.IsAsciiHexDigit)) throw new BackupArchiveException("archive_damaged");
                var zipName = ContentPrefix + path;
                if (!zip.TryGetValue(zipName, out zipRecord) || zipRecord.UncompressedSize != size)
                    throw new BackupArchiveException("archive_damaged");
                zipNames.Remove(zipName);
            }
            else if (isDirectory && size != 0)
            {
                throw new BackupArchiveException("archive_damaged");
            }
            if (isSymlink || !withinDisplayBounds)
            {
                if (!isSymlink) seenSkippedPaths.Add(path);
                skipped++;
                continue;
            }
            byPath.Add(path, records.Count);
            if (isDirectory)
            {
                hashBuffer.Clear();
            }
            else
            {
                Convert.FromHexString(checksum, hashBuffer, out _, out _);
            }
            hashes.AddRange(hashBuffer);
            records.Add(new BackupArchiveIndex.Record(path, isDirectory, isDirectory ? 0 : size, modified, zipRecord));
        }
        if (zipNames.Count != 1 || !zipNames.Contains(ManifestName)) throw new BackupArchiveException("archive_damaged");
        document.Dispose();
        zip.Clear();
        var index = new BackupArchiveIndex(records, hashes, byPath, skipped);
        if (index.MemoryBytes > maxCacheBytes) throw new BackupArchiveException("backup_too_large_to_browse");
        return index;
    }

    private static async Task<JsonDocument> ReadManifestDocumentAsync(Stream plain, ZipRecord manifestRecord, CancellationToken cancellationToken)
    {
        byte[] manifestBytes;
        await using (var stream = await ZipDirectory.OpenContentAsync(plain, manifestRecord, cancellationToken).ConfigureAwait(false))
        using (var buffer = new MemoryStream())
        {
            var chunk = new byte[64 * 1024];
            long total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
                if (total > BackupArchiveLimits.MaxManifestBytes) throw new BackupArchiveException("backup_too_large_to_browse");
                await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
            manifestBytes = buffer.ToArray();
        }
        return ParseManifest(manifestBytes);
    }
}

public sealed class BackupArchiveIndex
{
    private static readonly CompareInfo TurkishCompare = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
    private readonly Record[] _records;
    private readonly byte[] _hashes;
    private readonly Dictionary<string, int> _byPath;
    private readonly Dictionary<string, int[]> _children;

    internal BackupArchiveIndex(List<Record> records, List<byte> hashes, Dictionary<string, int> byPath, int skippedEntries = 0)
    {
        SkippedEntries = skippedEntries;
        _records = [.. records];
        _hashes = [.. hashes];
        _byPath = byPath;
        var buckets = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var index = 0; index < _records.Length; index++)
        {
            var parent = ParentPath(_records[index].Path);
            if (!buckets.TryGetValue(parent, out var list)) buckets[parent] = list = [];
            list.Add(index);
        }
        _children = new Dictionary<string, int[]>(buckets.Count, StringComparer.Ordinal);
        foreach (var (parent, list) in buckets)
        {
            list.Sort((left, right) =>
            {
                var a = _records[left];
                var b = _records[right];
                if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
                return CompareNames(RecordName(a.Path), RecordName(b.Path));
            });
            _children.Add(parent, [.. list]);
        }
        var byDepth = new List<int>[BackupArchiveLimits.MaxDepth + 1];
        var maxDepth = 0;
        for (var i = 0; i < _records.Length; i++)
        {
            var depth = _records[i].Path.Count(character => character == '/');
            byDepth[depth] ??= [];
            byDepth[depth].Add(i);
            if (depth > maxDepth) maxDepth = depth;
        }
        for (var depth = maxDepth; depth >= 0; depth--)
        {
            if (byDepth[depth] is not { } level) continue;
            foreach (var i in level)
            {
                var parent = ParentPath(_records[i].Path);
                if (parent.Length == 0 || !_byPath.TryGetValue(parent, out var parentIndex)) continue;
                var current = _records[parentIndex];
                var child = _records[i];
                _records[parentIndex] = current with
                {
                    SizeBytes = current.SizeBytes + child.SizeBytes,
                    ModifiedUtc = current.ModifiedUtc > child.ModifiedUtc ? current.ModifiedUtc : child.ModifiedUtc
                };
            }
        }
        long bytes = 160L * _records.Length + _hashes.Length + 128L * _byPath.Count + 96L * _children.Count;
        foreach (var record in _records) bytes += 48L + record.Path.Length * 4L;
        foreach (var list in _children.Values) bytes += 32L + 4L * list.Length;
        MemoryBytes = bytes;
    }

    public long MemoryBytes { get; }
    public int EntryCount => _records.Length;
    public int SkippedEntries { get; internal set; }

    internal DateTimeOffset GetModifiedUtc(string path) =>
        _byPath.TryGetValue(path, out var position) ? _records[position].ModifiedUtc : DateTimeOffset.UnixEpoch;

    internal IEnumerable<string> FolderPaths(IReadOnlyList<string> selectedPaths)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in selectedPaths)
        {
            if (!IsFolder(path) || !visited.Add(path)) continue;
            yield return path;
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.TryPop(out var folder))
            {
                if (!_children.TryGetValue(folder, out var children)) continue;
                foreach (var index in children)
                {
                    var child = _records[index];
                    if (!child.IsDirectory || !visited.Add(child.Path)) continue;
                    yield return child.Path;
                    stack.Push(child.Path);
                }
            }
        }
    }

    internal (long SizeBytes, string Sha256, DateTimeOffset ModifiedUtc, ZipRecord Zip)? GetFileWithZip(string path)
    {
        var normalized = ValidatePath(path);
        if (!_byPath.TryGetValue(normalized, out var position)) return null;
        var record = _records[position];
        return record.IsDirectory ? null : (record.SizeBytes, HashHex(position), record.ModifiedUtc, record.Zip);
    }

    internal (long SizeBytes, string Sha256, DateTimeOffset ModifiedUtc)? GetFile(string path)
    {
        var normalized = ValidatePath(path);
        if (!_byPath.TryGetValue(normalized, out var position)) return null;
        var record = _records[position];
        return record.IsDirectory ? null : (record.SizeBytes, HashHex(position), record.ModifiedUtc);
    }

    private string HashHex(int position) => Convert.ToHexStringLower(_hashes.AsSpan(position * 32, 32));

    private static string RecordName(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    internal bool HasPath(string path) => _byPath.ContainsKey(path);
    internal bool IsFolder(string path) => _byPath.TryGetValue(path, out var i) && _records[i].IsDirectory;

    public BackupFileListResult List(BackupFileListRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Page < 1 || request.PageSize is < 1 or > BackupArchiveLimits.MaxPageSize) throw new BackupArchiveException("invalid_request");
        var path = NormalizeFolderPath(request.Path);
        if (path.Length != 0 && !IsFolder(path)) throw new BackupArchiveException("path_not_found");
        var search = request.Search?.Trim();
        if (search is { Length: > BackupArchiveLimits.MaxSearchLength }) throw new BackupArchiveException("invalid_request");
        List<Record> matches;
        if (!string.IsNullOrEmpty(search))
        {
            var prefix = path.Length == 0 ? "" : path + "/";
            var foldedSearch = FoldTurkishI(search);
            matches = [];
            foreach (var record in _records)
            {
                if (prefix.Length != 0 && !record.Path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (FoldTurkishI(RecordName(record.Path)).Contains(foldedSearch, StringComparison.OrdinalIgnoreCase)) matches.Add(record);
            }
            matches.Sort((left, right) =>
            {
                if (left.IsDirectory != right.IsDirectory) return left.IsDirectory ? -1 : 1;
                var names = CompareNames(RecordName(left.Path), RecordName(right.Path));
                return names != 0 ? names : string.CompareOrdinal(left.Path, right.Path);
            });
        }
        else
        {
            var children = _children.TryGetValue(path, out var list) ? list : [];
            matches = [.. children.Select(i => _records[i])];
        }
        var items = matches.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)
            .Select(record => new BackupFileEntry(RecordName(record.Path), record.Path, record.IsDirectory, record.SizeBytes, record.ModifiedUtc)).ToArray();
        return new BackupFileListResult(path, items, request.Page, request.PageSize, matches.Count, SkippedEntries);
    }

    public BackupSelection Resolve(IReadOnlyList<string> paths, string zipDisplayName)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) throw new BackupArchiveException("invalid_request");
        if (paths.Count > BackupArchiveLimits.MaxSelectionPaths) throw new BackupArchiveException("selection_too_large");
        var normalized = new List<string>(paths.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in paths)
        {
            var path = NormalizePath(raw);
            if (!HasPath(path)) throw new BackupArchiveException("path_not_found");
            if (seen.Add(path)) normalized.Add(path);
        }
        var files = new List<BackupSelectedFile>();
        var filePaths = new HashSet<string>(StringComparer.Ordinal);
        var visitedFolders = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        void EnsureWithinLimits()
        {
            if (files.Count + visitedFolders.Count > BackupArchiveLimits.MaxSelectedFiles || total > BackupArchiveLimits.MaxTotalDeclaredBytes)
                throw new BackupArchiveException("selection_too_large");
        }
        void AddFile(int position, Record record)
        {
            if (!filePaths.Add(record.Path)) return;
            files.Add(new BackupSelectedFile(record.Path, record.SizeBytes, HashHex(position), record.ModifiedUtc));
            total = checked(total + record.SizeBytes);
            EnsureWithinLimits();
        }
        foreach (var path in normalized)
        {
            if (!IsFolder(path))
            {
                var pos = _byPath[path];
                AddFile(pos, _records[pos]);
                continue;
            }
            if (!visitedFolders.Add(path)) continue;
            EnsureWithinLimits();
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.TryPop(out var folder))
            {
                if (!_children.TryGetValue(folder, out var childIndices)) continue;
                foreach (var index in childIndices)
                {
                    var record = _records[index];
                    if (record.IsDirectory)
                    {
                        if (visitedFolders.Add(record.Path))
                        {
                            EnsureWithinLimits();
                            stack.Push(record.Path);
                        }
                    }
                    else
                    {
                        AddFile(index, record);
                    }
                }
            }
        }
        normalized.Sort(ComparePaths);
        files.Sort((left, right) => ComparePaths(left.Path, right.Path));
        var singleFile = normalized.Count == 1 && !IsFolder(normalized[0]);
        var singleFolder = normalized.Count == 1 && IsFolder(normalized[0]);
        var displayName = singleFile
            ? RecordName(_records[_byPath[normalized[0]]].Path)
            : singleFolder ? SafeDisplayName(RecordName(_records[_byPath[normalized[0]]].Path)) + ".zip" : SafeDisplayName(zipDisplayName) + ".zip";
        var filename = SafeFileName(displayName);
        return new BackupSelection(normalized, files, total, filename, displayName);
    }

    public static string ValidatePath(string path)
    {
        var validated = ValidateStructure(path);
        if (!IsWithinDisplayBounds(validated)) throw new BackupArchiveException("path_too_long");
        return validated;
    }

    internal static string ValidateStructure(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] == '/' || path.Contains('\\') || path.Contains(':') || path.Any(character => char.IsControl(character) || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.Format))
        {
            throw new BackupArchiveException("invalid_path");
        }
        var start = 0;
        for (var i = 0; i <= path.Length; i++)
        {
            if (i != path.Length && path[i] != '/') continue;
            var length = i - start;
            if (length == 0 || (length == 1 && path[start] == '.') || (length == 2 && path[start] == '.' && path[start + 1] == '.'))
            {
                throw new BackupArchiveException("invalid_path");
            }
            start = i + 1;
        }
        return path;
    }

    internal static bool IsWithinDisplayBounds(string path)
    {
        if (path.Length > BackupArchiveLimits.MaxPathLength) return false;
        var depth = 1;
        var start = 0;
        for (var i = 0; i <= path.Length; i++)
        {
            if (i != path.Length && path[i] != '/') continue;
            var length = i - start;
            if (length > BackupArchiveLimits.MaxNameLength || depth > BackupArchiveLimits.MaxDepth) return false;
            start = i + 1;
            depth++;
        }
        return true;
    }

    private static string NormalizePath(string path) => ValidatePath((path ?? "").TrimEnd('/'));

    private static string NormalizeFolderPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path is ".") return "";
        return NormalizePath(path);
    }

    private static string ParentPath(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    private static string FoldTurkishI(string value) => value.Replace('İ', 'i').Replace('I', 'i').Replace('ı', 'i');

    private static int CompareNames(string left, string right)
    {
        var result = TurkishCompare.Compare(left, right, CompareOptions.IgnoreCase);
        return result != 0 ? result : string.CompareOrdinal(left, right);
    }
    private static int ComparePaths(string left, string right)
    {
        var leftParts = left.Split('/');
        var rightParts = right.Split('/');
        var count = Math.Min(leftParts.Length, rightParts.Length);
        for (var i = 0; i < count; i++)
        {
            var result = CompareNames(leftParts[i], rightParts[i]);
            if (result != 0) return result;
        }
        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static string SafeDisplayName(string name)
    {
        var builder = new StringBuilder(Math.Min(name.Length, 160));
        foreach (var character in name)
        {
            if (builder.Length >= 160) break;
            builder.Append(char.IsControl(character) || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.Format
                || character is '/' or '\\' or ':' or '"' or '\'' or ';' or ',' ? '_' : character);
        }
        var result = builder.ToString().Trim();
        return result.Length == 0 ? "backup" : result;
    }

    private static string SafeFileName(string name)
    {
        var builder = new StringBuilder(Math.Min(name.Length, 180));
        foreach (var character in name)
        {
            if (builder.Length >= 180) break;
            builder.Append(character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_' or ' ' ? character : '_');
        }
        var result = builder.ToString().Trim();
        return result.Length == 0 ? "file" : result;
    }

    internal readonly record struct Record(string Path, bool IsDirectory, long SizeBytes, DateTimeOffset ModifiedUtc, ZipRecord Zip);
}

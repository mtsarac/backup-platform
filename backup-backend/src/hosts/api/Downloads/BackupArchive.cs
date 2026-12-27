using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.IO.Pipelines;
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
    public const long CacheBytes = 64L * 1024 * 1024;
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);
}

public sealed class BackupArchiveException(string code) : Exception($"Backup archive request failed: {code}")
{
    public string Code { get; } = code;
}

public sealed record BackupFileListRequest(string Path = "", string? Search = null, int Page = 1, int PageSize = 100);
public sealed record BackupFileEntry(string Name, string Path, bool IsFolder, long SizeBytes, DateTimeOffset ModifiedUtc);
public sealed record BackupFileListResult(string Path, IReadOnlyList<BackupFileEntry> Items, int Page, int PageSize, int TotalCount, int SkippedEntries = 0);
public sealed record BackupSelectedFile(string Path, long SizeBytes, string Sha256Checksum, DateTimeOffset ModifiedUtc)
{
    internal ZipRecord Zip { get; init; }
}

public sealed record BackupSelection(IReadOnlyList<string> Paths, IReadOnlyList<BackupSelectedFile> Files, long TotalSizeBytes, string Filename, string DisplayName)
{
    internal IReadOnlyList<(string Path, DateTimeOffset ModifiedUtc)> Folders { get; init; } = [];
}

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

    public static async Task<BackupArchiveReader> OpenAsync(Stream ciphertext, bool encrypted,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek, CancellationToken cancellationToken = default)
    {
        var plain = await OpenPlainAsync(ciphertext, encrypted, unwrapDek, cancellationToken).ConfigureAwait(false);
        try
        {
            var index = await BuildIndex(plain, await ZipDirectory.ReadAsync(plain, BackupArchiveLimits.MaxEntries, cancellationToken).ConfigureAwait(false),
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

    internal static async Task<Stream> OpenPlainAsync(Stream ciphertext, bool encrypted,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek, CancellationToken cancellationToken)
    {
        if (!encrypted) return ciphertext;
        if (unwrapDek is null) throw new BackupArchiveException("key_unavailable");
        try
        {
            return await BpeSeekableStream.OpenAsync(ciphertext, unwrapDek, cancellationToken).ConfigureAwait(false);
        }
        catch (BpeFormatException)
        {
            throw new BackupArchiveException("integrity_mismatch");
        }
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

        foreach (var name in zip.Keys)
            if (name != ManifestName && !name.StartsWith(ContentPrefix, StringComparison.Ordinal)) throw new BackupArchiveException("archive_damaged");

        var capacityHint = Math.Min(maxEntries, zip.Count);
        var records = new List<BackupArchiveIndex.Record>(capacityHint);
        var hashes = new List<byte>(capacityHint * 32);
        var byPath = new Dictionary<string, int>(capacityHint, StringComparer.Ordinal);
        HashSet<string>? seenSkippedPaths = null;
        var skipped = 0;

        await using var manifestStream = await ZipDirectory.OpenContentAsync(plain, manifestRecord, cancellationToken).ConfigureAwait(false);
        await ReadManifestEntriesAsync(manifestStream, maxEntries, entry =>
        {
            string path;
            try
            {
                path = BackupArchiveIndex.ValidateStructure(entry.RelativePath);
            }
            catch (BackupArchiveException)
            {
                throw new BackupArchiveException("archive_damaged");
            }
            var withinDisplayBounds = BackupArchiveIndex.IsWithinDisplayBounds(path);
            if (entry.SizeBytes < 0 || entry.SizeBytes > BackupArchiveLimits.MaxFileSizeBytes)
                throw new BackupArchiveException("archive_damaged");
            if (!DateTimeOffset.TryParse(entry.LastWriteTimeUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var modified))
                throw new BackupArchiveException("archive_damaged");
            if (!entry.IsSymlink && (byPath.ContainsKey(path) || (seenSkippedPaths?.Contains(path) ?? false)))
                throw new BackupArchiveException("archive_damaged");
            ZipRecord zipRecord = default;
            if (!entry.IsDirectory && !entry.IsSymlink)
            {
                if (entry.Sha256Checksum.Length != 64 || !entry.Sha256Checksum.All(char.IsAsciiHexDigit))
                    throw new BackupArchiveException("archive_damaged");
                var zipName = ContentPrefix + path;
                if (!zip.Remove(zipName, out zipRecord) || zipRecord.UncompressedSize != entry.SizeBytes)
                    throw new BackupArchiveException("archive_damaged");
            }
            else if (entry.IsDirectory && entry.SizeBytes != 0)
            {
                throw new BackupArchiveException("archive_damaged");
            }
            if (entry.IsSymlink || !withinDisplayBounds)
            {
                if (!entry.IsSymlink) (seenSkippedPaths ??= new HashSet<string>(StringComparer.Ordinal)).Add(path);
                skipped++;
                return;
            }
            byPath.Add(path, records.Count);
            Span<byte> hashBuffer = stackalloc byte[32];
            if (entry.IsDirectory) hashBuffer.Clear();
            else Convert.FromHexString(entry.Sha256Checksum, hashBuffer, out _, out _);
            hashes.AddRange(hashBuffer);
            records.Add(new BackupArchiveIndex.Record(path, entry.IsDirectory, entry.IsDirectory ? 0 : entry.SizeBytes, modified, zipRecord));
        }, cancellationToken).ConfigureAwait(false);

        if (zip.Count != 1 || !zip.ContainsKey(ManifestName)) throw new BackupArchiveException("archive_damaged");
        zip.Clear();
        var index = new BackupArchiveIndex(records, hashes, byPath, skipped);
        if (index.MemoryBytes > maxCacheBytes) throw new BackupArchiveException("backup_too_large_to_browse");
        return index;
    }

    private readonly record struct ManifestEntry(string RelativePath, long SizeBytes, string Sha256Checksum, string LastWriteTimeUtc, bool IsDirectory, bool IsSymlink);

    private enum ManifestParsePhase { ExpectRoot, InRoot, InVersion, InFiles, InFilesArray, InEntry, InEntryValue, SkipValue }

    private sealed class ManifestParseState
    {
        public ManifestParsePhase Phase = ManifestParsePhase.ExpectRoot;
        public string? RootProperty;
        public string? EntryProperty;
        public ManifestParsePhase ResumeAfterSkip;
        public int SkipDepth;
        public bool HasVersion;
        public bool HasFiles;
        public int EntryCount;
        public string? RelativePath;
        public long? SizeBytes;
        public string? Sha256Checksum;
        public string? LastWriteTimeUtc;
        public bool? IsDirectory;
        public bool? IsSymlink;

        public void ResetEntry()
        {
            EntryProperty = null;
            RelativePath = null;
            SizeBytes = null;
            Sha256Checksum = null;
            LastWriteTimeUtc = null;
            IsDirectory = null;
            IsSymlink = null;
        }
    }

    private static async Task ReadManifestEntriesAsync(Stream stream, int maxEntries, Action<ManifestEntry> onEntry, CancellationToken cancellationToken)
    {
        var reader = PipeReader.Create(stream, new StreamPipeReaderOptions(bufferSize: 64 * 1024, leaveOpen: true));
        var jsonState = new JsonReaderState();
        var parse = new ManifestParseState();
        long totalBytes = 0;
        try
        {
            while (true)
            {
                var result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                var buffer = result.Buffer;
                if (buffer.Length > BackupArchiveLimits.MaxManifestBytes - totalBytes)
                    throw new BackupArchiveException("backup_too_large_to_browse");
                var initialLength = buffer.Length;
                ParseManifestChunk(ref buffer, result.IsCompleted, ref jsonState, parse, maxEntries, onEntry);
                totalBytes += initialLength - buffer.Length;
                reader.AdvanceTo(buffer.Start, buffer.End);
                if (result.IsCompleted) break;
            }
            if (!parse.HasVersion || !parse.HasFiles) throw new BackupArchiveException("archive_damaged");
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }

    private static void ParseManifestChunk(ref ReadOnlySequence<byte> buffer, bool isFinalBlock, ref JsonReaderState jsonState,
        ManifestParseState state, int maxEntries, Action<ManifestEntry> onEntry)
    {
        try
        {
            var json = new Utf8JsonReader(buffer, isFinalBlock, jsonState);
            while (json.Read())
            {
                switch (state.Phase)
                {
                    case ManifestParsePhase.ExpectRoot:
                        if (json.TokenType != JsonTokenType.StartObject) throw new BackupArchiveException("archive_damaged");
                        state.Phase = ManifestParsePhase.InRoot;
                        break;
                    case ManifestParsePhase.InRoot:
                        if (json.TokenType == JsonTokenType.EndObject) { state.Phase = ManifestParsePhase.ExpectRoot; break; }
                        if (json.TokenType != JsonTokenType.PropertyName) throw new BackupArchiveException("archive_damaged");
                        state.RootProperty = json.GetString();
                        state.ResumeAfterSkip = ManifestParsePhase.InRoot;
                        state.Phase = state.RootProperty == "Version" ? ManifestParsePhase.InVersion
                            : state.RootProperty == "Files" ? ManifestParsePhase.InFiles
                            : ManifestParsePhase.SkipValue;
                        break;
                    case ManifestParsePhase.InVersion:
                        if (json.TokenType != JsonTokenType.Number || !json.TryGetInt32(out var versionNumber) || versionNumber != 1)
                            throw new BackupArchiveException("archive_damaged");
                        state.HasVersion = true;
                        state.Phase = ManifestParsePhase.InRoot;
                        break;
                    case ManifestParsePhase.InFiles:
                        if (json.TokenType != JsonTokenType.StartArray) throw new BackupArchiveException("archive_damaged");
                        state.Phase = ManifestParsePhase.InFilesArray;
                        break;
                    case ManifestParsePhase.InFilesArray:
                        if (json.TokenType == JsonTokenType.EndArray)
                        {
                            state.HasFiles = true;
                            state.Phase = ManifestParsePhase.InRoot;
                            break;
                        }
                        if (json.TokenType != JsonTokenType.StartObject) throw new BackupArchiveException("archive_damaged");
                        state.EntryCount++;
                        if (state.EntryCount > maxEntries) throw new BackupArchiveException("backup_too_large_to_browse");
                        state.ResetEntry();
                        state.Phase = ManifestParsePhase.InEntry;
                        break;
                    case ManifestParsePhase.InEntry:
                        if (json.TokenType == JsonTokenType.EndObject)
                        {
                            if (state.RelativePath is null || state.SizeBytes is not { } sz || state.Sha256Checksum is null
                                || state.LastWriteTimeUtc is null || state.IsDirectory is not { } isDir)
                            {
                                throw new BackupArchiveException("archive_damaged");
                            }
                            onEntry(new ManifestEntry(state.RelativePath, sz, state.Sha256Checksum, state.LastWriteTimeUtc, isDir, state.IsSymlink ?? false));
                            state.Phase = ManifestParsePhase.InFilesArray;
                            break;
                        }
                        if (json.TokenType != JsonTokenType.PropertyName) throw new BackupArchiveException("archive_damaged");
                        state.EntryProperty = json.GetString();
                        state.Phase = ManifestParsePhase.InEntryValue;
                        break;
                    case ManifestParsePhase.InEntryValue:
                        switch (state.EntryProperty)
                        {
                            case "RelativePath":
                                if (json.TokenType != JsonTokenType.String) throw new BackupArchiveException("archive_damaged");
                                state.RelativePath = json.GetString();
                                state.Phase = ManifestParsePhase.InEntry;
                                break;
                            case "SizeBytes":
                                if (json.TokenType != JsonTokenType.Number || !json.TryGetInt64(out var size)) throw new BackupArchiveException("archive_damaged");
                                state.SizeBytes = size;
                                state.Phase = ManifestParsePhase.InEntry;
                                break;
                            case "Sha256Checksum":
                                if (json.TokenType != JsonTokenType.String) throw new BackupArchiveException("archive_damaged");
                                state.Sha256Checksum = json.GetString();
                                state.Phase = ManifestParsePhase.InEntry;
                                break;
                            case "LastWriteTimeUtc":
                                if (json.TokenType != JsonTokenType.String) throw new BackupArchiveException("archive_damaged");
                                state.LastWriteTimeUtc = json.GetString();
                                state.Phase = ManifestParsePhase.InEntry;
                                break;
                            case "IsDirectory":
                                if (json.TokenType is not (JsonTokenType.True or JsonTokenType.False)) throw new BackupArchiveException("archive_damaged");
                                state.IsDirectory = json.GetBoolean();
                                state.Phase = ManifestParsePhase.InEntry;
                                break;
                            case "IsSymlink":
                                if (json.TokenType is not (JsonTokenType.True or JsonTokenType.False)) throw new BackupArchiveException("archive_damaged");
                                state.IsSymlink = json.GetBoolean();
                                state.Phase = ManifestParsePhase.InEntry;
                                break;
                            default:
                                if (json.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                                {
                                    state.SkipDepth = 1;
                                    state.ResumeAfterSkip = ManifestParsePhase.InEntry;
                                    state.Phase = ManifestParsePhase.SkipValue;
                                }
                                else
                                {
                                    state.Phase = ManifestParsePhase.InEntry;
                                }
                                break;
                        }
                        break;
                    case ManifestParsePhase.SkipValue:
                        if (json.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                        {
                            state.SkipDepth++;
                        }
                        else if (json.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                        {
                            state.SkipDepth--;
                        }
                        if (state.SkipDepth <= 0)
                        {
                            state.SkipDepth = 0;
                            state.Phase = state.ResumeAfterSkip;
                        }
                        break;
                }
            }
            jsonState = json.CurrentState;
            buffer = buffer.Slice(json.BytesConsumed);
        }
        catch (JsonException)
        {
            throw new BackupArchiveException("archive_damaged");
        }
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
        long bytes = 72L * _records.Length + _hashes.Length + 36L * _byPath.Count + 36L * _children.Count;
        foreach (var record in _records) bytes += 32L + record.Path.Length * 2L;
        foreach (var list in _children.Values) bytes += 32L + 4L * list.Length;
        MemoryBytes = bytes;
    }

    public long MemoryBytes { get; }
    public int EntryCount => _records.Length;
    public int SkippedEntries { get; internal set; }

    private DateTimeOffset GetModifiedUtc(string path) => _records[_byPath[path]].ModifiedUtc;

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
            .Select(record => new BackupFileEntry(SanitizeEntryName(RecordName(record.Path)), record.Path, record.IsDirectory, record.SizeBytes, record.ModifiedUtc)).ToArray();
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
            files.Add(new BackupSelectedFile(record.Path, record.SizeBytes, HashHex(position), record.ModifiedUtc) { Zip = record.Zip });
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
            ? SanitizeWindowsSegment(RecordName(_records[_byPath[normalized[0]]].Path))
            : singleFolder ? SanitizeWindowsSegment(SafeDisplayName(RecordName(_records[_byPath[normalized[0]]].Path)) + ".zip")
                : SanitizeWindowsSegment(SafeDisplayName(zipDisplayName) + ".zip");
        var filename = SafeFileName(displayName);
        return new BackupSelection(normalized, files, total, filename, displayName)
        {
            Folders = visitedFolders.Order(StringComparer.Ordinal).Select(path => (path, GetModifiedUtc(path))).ToArray()
        };
    }

    public static string ValidatePath(string path)
    {
        var validated = ValidateStructure(path);
        if (!IsWithinDisplayBounds(validated)) throw new BackupArchiveException("path_too_long");
        return validated;
    }

    internal static string ValidateStructure(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] == '/' || path.Contains('\\') || path.Any(char.IsControl))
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

    private static bool IsBidiOverride(char character) =>
        character is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    private static string SanitizeEntryName(string name)
    {
        if (!name.Any(IsBidiOverride)) return name;
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (!IsBidiOverride(ch)) builder.Append(ch);
        }
        return builder.Length == 0 ? "file" : builder.ToString();
    }

    internal static string SanitizeWindowsSegment(string segment)
    {
        var builder = new StringBuilder(segment.Length);
        foreach (var ch in segment)
        {
            if (IsBidiOverride(ch)) continue;
            builder.Append(char.IsControl(ch) || ch is ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : ch);
        }
        for (var i = builder.Length - 1; i >= 0 && (builder[i] == '.' || builder[i] == ' '); i--)
        {
            builder[i] = '_';
        }
        if (builder.Length == 0) return "file";
        var name = builder.ToString();
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name.AsSpan() : name.AsSpan(0, dot)).TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            (stem.Length == 4 && stem[3] is (>= '1' and <= '9') or '¹' or '²' or '³' &&
                (stem[..3].Equals("COM", StringComparison.OrdinalIgnoreCase) || stem[..3].Equals("LPT", StringComparison.OrdinalIgnoreCase))))
            return "_" + TruncateSegment(name, BackupArchiveLimits.MaxNameLength - 1).TrimEnd(" .").ToString();
        return name;
    }

    internal static ReadOnlySpan<char> TruncateSegment(ReadOnlySpan<char> name, int maxLength) =>
        name.Length <= maxLength ? name : name[..(char.IsHighSurrogate(name[maxLength - 1]) ? maxLength - 1 : maxLength)];

    internal static string SanitizeZipPath(string path)
    {
        var parts = path.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = SanitizeWindowsSegment(parts[i]);
        }
        return string.Join('/', parts);
    }

    private static string SafeDisplayName(string name)
    {
        var builder = new StringBuilder(Math.Min(name.Length, 160));
        foreach (var character in name)
        {
            if (builder.Length >= 160) break;
            if (IsBidiOverride(character)) continue;
            builder.Append(char.IsControl(character) || character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '\'' or ';' or ',' ? '_' : character);
        }
        for (var i = builder.Length - 1; i >= 0 && (builder[i] == '.' || builder[i] == ' '); i--)
        {
            builder[i] = '_';
        }
        var result = builder.ToString();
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
        for (var i = builder.Length - 1; i >= 0 && (builder[i] == '.' || builder[i] == ' '); i--)
        {
            builder[i] = '_';
        }
        return builder.Length == 0 ? "file" : builder.ToString();
    }

    internal readonly record struct Record(string Path, bool IsDirectory, long SizeBytes, DateTimeOffset ModifiedUtc, ZipRecord Zip);
}

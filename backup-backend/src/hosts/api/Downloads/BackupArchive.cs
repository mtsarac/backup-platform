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
    public const long MaxTotalDeclaredBytes = 500L * 1024 * 1024 * 1024;
    public const long CacheBytes = 64L * 1024 * 1024;
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);
}

public sealed class BackupArchiveException(string code) : Exception($"Backup archive request failed: {code}")
{
    public string Code { get; } = code;
}

public sealed record BackupFileListRequest(string Path = "", string? Search = null, int Page = 1, int PageSize = 100);
public sealed record BackupFileEntry(string Name, string Path, bool IsFolder, long SizeBytes, DateTimeOffset ModifiedUtc);
public sealed record BackupFileListResult(string Path, IReadOnlyList<BackupFileEntry> Items, int Page, int PageSize, int TotalCount);
public sealed record BackupSelectedFile(string Path, long SizeBytes, string Sha256Checksum);
public sealed record BackupSelection(IReadOnlyList<string> Paths, IReadOnlyList<BackupSelectedFile> Files, long TotalSizeBytes, string Filename, string DisplayName);

public static class BackupArchive
{
    private const string ManifestName = "manifest.json";
    private const string ContentPrefix = "content/";

    public static async Task<BackupArchiveIndex> LoadIndexAsync(Stream ciphertext, bool encrypted,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek, CancellationToken cancellationToken = default)
    {
        await using var plain = encrypted ? await BpeSeekableStream.OpenAsync(ciphertext, unwrapDek!, cancellationToken).ConfigureAwait(false) : ciphertext;
        using var archive = new ZipArchive(plain, ZipArchiveMode.Read, leaveOpen: true);
        return BuildIndex(archive, BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes, cancellationToken);
    }

    public static async Task<BackupArchiveReader> OpenAsync(Stream ciphertext, bool encrypted,
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek, CancellationToken cancellationToken = default)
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
            var zip = new ZipArchive(plain, ZipArchiveMode.Read, leaveOpen: true);
            try
            {
                var index = BuildIndex(zip, BackupArchiveLimits.MaxEntries, BackupArchiveLimits.CacheBytes, cancellationToken);
                return new BackupArchiveReader(plain, zip, index);
            }
            catch
            {
                zip.Dispose();
                throw;
            }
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

    public static async Task<BackupArchiveIndex> BuildIndexAsync(Stream plainZip, string? archiveName, int maxEntries, long maxCacheBytes,
        CancellationToken cancellationToken = default)
    {
        using var archive = new ZipArchive(plainZip, ZipArchiveMode.Read, leaveOpen: true);
        return BuildIndex(archive, maxEntries, maxCacheBytes, cancellationToken);
    }

    internal static BackupArchiveIndex BuildIndex(ZipArchive archive, int maxEntries, long maxCacheBytes, CancellationToken cancellationToken)
    {
        var manifestEntry = archive.GetEntry(ManifestName) ?? throw new BackupArchiveException("archive_damaged");
        if (manifestEntry.Length > BackupArchiveLimits.MaxManifestBytes) throw new BackupArchiveException("backup_too_large_to_browse");
        byte[] manifestBytes;
        using (var stream = manifestEntry.Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            manifestBytes = buffer.ToArray();
        }
        using var document = JsonDocument.Parse(manifestBytes);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("version", out var version) || version.GetInt32() != 1
            || !document.RootElement.TryGetProperty("files", out var filesElement) || filesElement.ValueKind != JsonValueKind.Array)
        {
            throw new BackupArchiveException("archive_damaged");
        }
        if (filesElement.GetArrayLength() > maxEntries) throw new BackupArchiveException("backup_too_large_to_browse");

        var zipNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var zipEntry in archive.Entries)
        {
            if (!zipNames.Add(zipEntry.FullName)) throw new BackupArchiveException("archive_damaged");
            if (zipEntry.FullName != ManifestName && !zipEntry.FullName.StartsWith(ContentPrefix, StringComparison.Ordinal))
                throw new BackupArchiveException("archive_damaged");
        }
        var records = new List<BackupArchiveIndex.Record>(filesElement.GetArrayLength());
        var byPath = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in filesElement.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("relative_path", out var pathProperty) || pathProperty.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("size_bytes", out var sizeProperty) || sizeProperty.ValueKind != JsonValueKind.Number
                || !item.TryGetProperty("sha256_checksum", out var checksumProperty) || checksumProperty.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("last_write_time_utc", out var modifiedProperty) || modifiedProperty.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("is_directory", out var directoryProperty) || directoryProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !item.TryGetProperty("is_symlink", out var symlinkProperty) || symlinkProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new BackupArchiveException("archive_damaged");
            }
            var path = BackupArchiveIndex.ValidatePath(pathProperty.GetString()!);
            var isDirectory = directoryProperty.GetBoolean();
            var isSymlink = symlinkProperty.GetBoolean();
            if (!sizeProperty.TryGetInt64(out var size) || size < 0 || size > BackupArchiveLimits.MaxFileSizeBytes)
                throw new BackupArchiveException("archive_damaged");
            if (!DateTimeOffset.TryParse(modifiedProperty.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var modified))
                throw new BackupArchiveException("archive_damaged");
            var checksum = checksumProperty.GetString()!;
            if (!isSymlink && !byPath.TryAdd(path, records.Count)) throw new BackupArchiveException("archive_damaged");
            if (!isDirectory && !isSymlink)
            {
                if (checksum.Length != 64 || !checksum.All(char.IsAsciiHexDigit)) throw new BackupArchiveException("archive_damaged");
                var zipName = ContentPrefix + path;
                var content = archive.GetEntry(zipName);
                if (content is null || content.Length != size) throw new BackupArchiveException("archive_damaged");
                zipNames.Remove(zipName);
            }
            else if (isDirectory && size != 0)
            {
                throw new BackupArchiveException("archive_damaged");
            }
            if (!isSymlink)
            {
                var slash = path.LastIndexOf('/');
                records.Add(new BackupArchiveIndex.Record(path, slash < 0 ? path : path[(slash + 1)..], isDirectory,
                    isDirectory ? 0 : size, isDirectory ? "" : checksum, modified));
            }
        }
        if (zipNames.Count != 1 || !zipNames.Contains(ManifestName)) throw new BackupArchiveException("archive_damaged");
        var index = new BackupArchiveIndex(records, byPath);
        if (index.MemoryBytes > maxCacheBytes) throw new BackupArchiveException("backup_too_large_to_browse");
        return index;
    }
}

public sealed class BackupArchiveIndex
{
    private static readonly CompareInfo TurkishCompare = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
    private readonly Record[] _records;
    private readonly Dictionary<string, int> _byPath;
    private readonly Dictionary<string, int[]> _children;

    internal BackupArchiveIndex(List<Record> records, Dictionary<string, int> byPath)
    {
        _records = [.. records];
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
                return CompareNames(a.Name, b.Name);
            });
            _children.Add(parent, [.. list]);
        }
        var order = Enumerable.Range(0, _records.Length).OrderByDescending(i => _records[i].Path.Length).ToArray();
        foreach (var i in order)
        {
            var record = _records[i];
            var parent = ParentPath(record.Path);
            if (parent.Length != 0 && _byPath.TryGetValue(parent, out var parentIndex))
            {
                var current = _records[parentIndex];
                _records[parentIndex] = current with
                {
                    SizeBytes = current.SizeBytes + record.SizeBytes,
                    ModifiedUtc = current.ModifiedUtc > record.ModifiedUtc ? current.ModifiedUtc : record.ModifiedUtc
                };
            }
        }
        long bytes = 128L * _records.Length;
        foreach (var record in _records) bytes += (record.Path.Length + record.Name.Length) * 2L + 64;
        foreach (var list in _children.Values) bytes += 8L * list.Length + 32;
        MemoryBytes = bytes;
    }

    public long MemoryBytes { get; }
    public int EntryCount => _records.Length;

    internal (long SizeBytes, string Sha256, DateTimeOffset ModifiedUtc)? GetFile(string path)
    {
        var normalized = ValidatePath(path);
        if (!_byPath.TryGetValue(normalized, out var position)) return null;
        var record = _records[position];
        return record.IsDirectory ? null : (record.SizeBytes, record.Sha256, record.ModifiedUtc);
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
            matches = [];
            foreach (var record in _records)
            {
                if (prefix.Length != 0 && !record.Path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (record.Path.Contains(search, StringComparison.OrdinalIgnoreCase)) matches.Add(record);
            }
            matches.Sort((left, right) =>
            {
                if (left.IsDirectory != right.IsDirectory) return left.IsDirectory ? -1 : 1;
                var names = CompareNames(left.Name, right.Name);
                return names != 0 ? names : string.CompareOrdinal(left.Path, right.Path);
            });
        }
        else
        {
            var children = _children.TryGetValue(path, out var list) ? list : [];
            matches = [.. children.Select(i => _records[i])];
        }
        var items = matches.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)
            .Select(record => new BackupFileEntry(record.Name, record.Path, record.IsDirectory, record.SizeBytes, record.ModifiedUtc)).ToArray();
        return new BackupFileListResult(path, items, request.Page, request.PageSize, matches.Count);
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
        long total = 0;
        void AddFile(Record record)
        {
            if (!filePaths.Add(record.Path)) return;
            files.Add(new BackupSelectedFile(record.Path, record.SizeBytes, record.Sha256));
            total = checked(total + record.SizeBytes);
            if (files.Count > BackupArchiveLimits.MaxSelectedFiles || total > BackupArchiveLimits.MaxTotalDeclaredBytes)
                throw new BackupArchiveException("selection_too_large");
        }
        foreach (var path in normalized)
        {
            if (!IsFolder(path))
            {
                AddFile(_records[_byPath[path]]);
                continue;
            }
            var prefix = path + "/";
            foreach (var record in _records)
                if (record.Path.StartsWith(prefix, StringComparison.Ordinal) && !record.IsDirectory) AddFile(record);
        }
        var singleFile = normalized.Count == 1 && !IsFolder(normalized[0]);
        var singleFolder = normalized.Count == 1 && IsFolder(normalized[0]);
        var displayName = singleFile
            ? _records[_byPath[normalized[0]]].Name
            : singleFolder ? SafeDisplayName(_records[_byPath[normalized[0]]].Name) + ".zip" : SafeDisplayName(zipDisplayName) + ".zip";
        var filename = singleFile ? SafeFileName(displayName) : SafeFileName(displayName);
        return new BackupSelection(normalized, files, total, filename, displayName);
    }

    public static string ValidatePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > BackupArchiveLimits.MaxPathLength
            || path[0] == '/' || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl))
        {
            throw new BackupArchiveException("invalid_path");
        }
        var depth = 0;
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment.Length > BackupArchiveLimits.MaxNameLength || segment is "." or "..")
                throw new BackupArchiveException("invalid_path");
            depth++;
            if (depth > BackupArchiveLimits.MaxDepth) throw new BackupArchiveException("invalid_path");
        }
        return path;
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

    private static int CompareNames(string left, string right)
    {
        var result = TurkishCompare.Compare(left, right, CompareOptions.IgnoreCase);
        return result != 0 ? result : string.CompareOrdinal(left, right);
    }

    private static string SafeDisplayName(string name)
    {
        var builder = new StringBuilder(Math.Min(name.Length, 160));
        foreach (var character in name)
        {
            if (builder.Length >= 160) break;
            builder.Append(char.IsControl(character) || character is '/' or '\\' or ':' or '"' or '\'' or ';' or ',' ? '_' : character);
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

    internal readonly record struct Record(string Path, string Name, bool IsDirectory, long SizeBytes, string Sha256, DateTimeOffset ModifiedUtc);
}

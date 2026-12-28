using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BackupPlatform.BackupProviders.Abstractions;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.SnapshotProviders.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace BackupPlatform.BackupProviders.FileSystem;

public enum FileSymlinkPolicy { Skip, Preserve }

public sealed record FileSystemBackupSource(string RootDirectory, IReadOnlyList<string> Includes, IReadOnlyList<string> Excludes,
    FileSymlinkPolicy SymlinkPolicy = FileSymlinkPolicy.Skip, IReadOnlyList<string>? SelectedPaths = null,
    SnapshotKind? SnapshotKind = null, string? SnapshotSource = null, string SnapshotRelativePath = ".", string? LvmSize = null,
    string SourceReference = "default", bool Compress = true, IReadOnlyList<string>? ExcludedPaths = null);

public sealed record FileManifestEntry(string RelativePath, long SizeBytes, string Sha256Checksum, DateTimeOffset LastWriteTimeUtc,
    UnixFileMode? UnixMode = null, bool IsSymlink = false, string? SymlinkTarget = null, bool IsDirectory = false,
    string? WindowsAccessControl = null);

public sealed record FileSkippedEntry(string RelativePath, string Reason);

public sealed record FileBackupManifest(int Version, DateTimeOffset CreatedAt, string SourceReference, IReadOnlyList<FileManifestEntry> Files,
    IReadOnlyList<FileSkippedEntry>? Skipped = null);

public sealed class FileSystemBackupProvider(IEnumerable<ISnapshotProvider> snapshots, IWindowsFilePermissions? windowsPermissions,
    Func<string, string, FileStream>? openSourceFile = null)
{
    private readonly Func<string, string, FileStream> _openSourceFile = openSourceFile ?? ((path, _) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan));
    private const string ManifestName = "manifest.json";
    private const string ContentPrefix = "content/";
    private const string InternalWriteCheckPrefix = ".bp-write-check-";
    private const string InternalRestorePrefix = ".bp-restore-";
    private const int MaximumRestoreFoldersToCheck = 1000;
    private static StringComparer Paths => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private const UnixFileMode SafeModes = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
    public long EstimateSize(string sourceDirectory, BackupPlatform.BackupProviders.Abstractions.Database.FileBackupSelection selection, CancellationToken cancellationToken) =>
        EstimateStaging(sourceDirectory, selection, cancellationToken).TotalBytes;

    public (long TotalBytes, long LargeFileBytes) EstimateStaging(string sourceDirectory,
        BackupPlatform.BackupProviders.Abstractions.Database.FileBackupSelection selection, CancellationToken cancellationToken)
    {
        var root = ExistingRoot(sourceDirectory);
        var policy = new FileSourcePolicy(excludedPaths);
        policy.EnsureVerified();
        var includes = CompileGlobs(selection.Includes.Count == 0 ? ["**"] : selection.Includes);
        var excludes = CompileGlobs(selection.Excludes);
        var selected = (selection.Paths.Count > 0 ? selection.Paths : ["."]).Select(path => Normalize(path, allowRoot: true)).Distinct(Paths).ToArray();
        CheckSelectedPaths(root, selected);
        var queue = new Queue<(string Relative, string FullPath)>();
        queue.Enqueue(("", root));
        long total = 0;
        long large = 0;
        while (queue.TryDequeue(out var entry))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var items = TryEnumerate(entry.FullPath, out var folderError);
            if (folderError is not null) continue;
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = entry.Relative.Length == 0 ? item.Name : entry.Relative + "/" + item.Name;
                if (!IsValidArchiveName(relative)) continue;
                if (IsInternalTemp(relative)) continue;
                var isDirectory = (item.Attributes & FileAttributes.Directory) != 0;
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0 || Excluded(relative, excludes) ||
                    !selected.Any(path => Covers(path, relative) || isDirectory && Covers(relative, path))) continue;
                var path = Path.Combine(entry.FullPath, item.Name);
                try
                {
                    if (isDirectory) queue.Enqueue((relative, path));
                    else if (IsSpecialFile(path).Special is false && Included(relative, includes) && selected.Any(selectionPath => Covers(selectionPath, relative)))
                    {
                        var size = new FileInfo(path).Length;
                        total = checked(total + size);
                        if (size > InMemoryFileLimit) large = Math.Max(large, size);
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidDataException) { }
            }
        }
        return (total, large);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static long EstimateSizeLinux(string root, FileSourcePolicy policy, Regex[] includes, Regex[] excludes, string[] selected, CancellationToken cancellationToken)
    {
        var stack = new Stack<(string Relative, string DirectoryPath, SafeFileHandle Handle)>();
        try
        {
            try
            {
                stack.Push(("", root, policy.OpenDirectoryRoot(root)));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && ex is not FileAccessFailureException)
            {
                throw WrapFileAccessFailure(ex, null, "A source folder could not be read.");
            }
            long bytes = 0;
            while (stack.TryPop(out var frame))
            {
                using (frame.Handle)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (var item in EnumerateDirectory(frame.DirectoryPath, frame.Relative))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var relative = frame.Relative.Length == 0 ? item.Name : frame.Relative + "/" + item.Name;
                        _ = Normalize(relative);
                        if (IsInternalTemp(relative)) continue;
                        var isDirectory = (item.Attributes & FileAttributes.Directory) != 0;
                        if ((item.Attributes & FileAttributes.ReparsePoint) != 0 || Excluded(relative, excludes) ||
                            !AnyCovers(selected, relative, isDirectory)) continue;
                        var fullPath = Path.Combine(frame.DirectoryPath, item.Name);
                        try
                        {
                            if (isDirectory)
                            {
                                if (policy.TryOpenSubdirectory(frame.Handle, item.Name, fullPath, out var childHandle, out _))
                                    stack.Push((relative, fullPath, childHandle!));
                            }
                            else if (Included(relative, includes) && AnyExactCovers(selected, relative)
                                && policy.IsEntryAllowed(frame.Handle, item.Name, fullPath))
                            {
                                try
                                {
                                    var (stream, stat) = policy.OpenReadAt(frame.Handle, item.Name, fullPath);
                                    using (stream) bytes = checked(bytes + stat.SizeBytes);
                                }
                                catch (NonRegularFileException) { }
                            }
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && ex is not FileAccessFailureException)
                        {
                            throw WrapFileAccessFailure(ex, relative, "A source file could not be read.");
                        }
                    }
                }
            }
            return bytes;
        }
        finally
        {
            while (stack.TryPop(out var remaining)) remaining.Handle.Dispose();
        }
    }

    private static bool AnyCovers(string[] selected, string relative, bool isDirectory)
    {
        for (var i = 0; i < selected.Length; i++)
        {
            var path = selected[i];
            if (Covers(path, relative) || (isDirectory && Covers(relative, path))) return true;
        }
        return false;
    }

    private static bool AnyExactCovers(string[] selected, string relative)
    {
        for (var i = 0; i < selected.Length; i++)
            if (Covers(selected[i], relative)) return true;
        return false;
    }


    public Task<(FileBackupManifest Manifest, string StagedArchivePath)> CreateBackupAsync(FileSystemBackupSource source,
        string stagingDirectory, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        return OperatingSystem.IsWindows()
            ? FileSourcePolicy.WithBackupPrivilegeAsync(() => CreateBackupCoreAsync(source, stagingDirectory, progress, cancellationToken))
            : CreateBackupCoreAsync(source, stagingDirectory, progress, cancellationToken);
    }

    private async Task<(FileBackupManifest Manifest, string StagedArchivePath)> CreateBackupCoreAsync(FileSystemBackupSource source,
        string stagingDirectory, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        RequirePlatformPermissions();
        var root = ExistingRoot(source.RootDirectory);
        var staging = ExistingRoot(stagingDirectory);
        if (IsWithin(root, staging)) throw new ArgumentException("Staging must be outside the backup source.");
        if (!Enum.IsDefined(source.SymlinkPolicy)) throw new ArgumentException("Unknown symbolic link policy.");
        var excluded = (source.ExcludedPaths ?? []).Concat([staging]).Distinct(Paths).ToArray();
        var policy = new FileSourcePolicy(excluded);
        policy.EnsureVerified();
        var includes = CompileGlobs(source.Includes.Count == 0 ? ["**"] : source.Includes);
        var excludes = CompileGlobs(source.Excludes);
        var selected = (source.SelectedPaths is { Count: > 0 } ? source.SelectedPaths : ["."]).Select(path => Normalize(path, allowRoot: true)).Distinct(Paths).ToArray();
        CheckSelectedPaths(root, selected, policy, source.SymlinkPolicy == FileSymlinkPolicy.Preserve);
        SnapshotLease? lease = null;
        var archivePath = Path.Combine(staging, "files_" + Guid.NewGuid().ToString("N") + ".zip");
        var succeeded = false;
        try
        {
            if (source.SnapshotKind is { } kind)
            {
                var provider = snapshots.SingleOrDefault(candidate => candidate.Kind == kind) ?? throw new InvalidOperationException("The configured snapshot provider is unavailable.");
                var nativeSource = source.SnapshotSource ?? (kind == SnapshotKind.Vss ? Path.GetPathRoot(root)! : root);
                var relative = kind == SnapshotKind.Vss ? Path.GetRelativePath(nativeSource, root).Replace('\\', '/') : source.SnapshotRelativePath;
                lease = await provider.CreateAsync(new SnapshotRequest(nativeSource, staging, "bp_" + Guid.NewGuid().ToString("N"), source.LvmSize), cancellationToken).ConfigureAwait(false);
                root = CheckedPath(lease.Path, Normalize(relative, allowRoot: true));
            }
            var entries = new List<FileManifestEntry>();
            var skipped = new List<FileSkippedEntry>();
            var selectedPaths = selected.Where(path => path.Length > 0).ToHashSet(Paths);
            var selectedAncestors = new HashSet<string>(Paths);
            foreach (var path in selectedPaths)
                for (var index = path.IndexOf('/'); index >= 0; index = path.LastIndexOf('/', index - 1))
                    selectedAncestors.Add(path[..index]);
            bool Allowed(string relative, bool isDirectory)
            {
                if (selectedPaths.Count == 0) return true;
                for (var index = relative.IndexOf('/'); index >= 0; index = relative.IndexOf('/', index + 1))
                    if (selectedPaths.Contains(relative[..index])) return true;
                return selectedPaths.Contains(relative) || isDirectory && selectedAncestors.Contains(relative);
            }
            var covered = new HashSet<string>(Paths);
            void MarkCovered(string relative)
            {
                if (selectedAncestors.Contains(relative))
                {
                    covered.Add(relative);
                    foreach (var path in selectedPaths)
                        if (path.StartsWith(relative + "/", PathComparison)) covered.Add(path);
                }
                else if (selectedPaths.Contains(relative)) covered.Add(relative);
            }
            long transferred = 0;
            var copiedFiles = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                await using var output = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(archivePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                await using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                var queue = new Queue<(string Relative, string FullPath)>();
                queue.Enqueue(("", root));
                while (queue.TryDequeue(out var directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var directoryPath = directory.FullPath;
                        var items = TryEnumerate(directoryPath, out var folderError);
                        if (folderError is not null)
                        {
                            skipped.Add(new(directory.Relative, folderError));
                            MarkCovered(directory.Relative);
                            continue;
                        }
                        if (directory.Relative.Length > 0)
                        {
                            var directoryInfo = new DirectoryInfo(directoryPath);
                            if ((directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                skipped.Add(new(directory.Relative, "Other"));
                                MarkCovered(directory.Relative);
                                continue;
                            }
                            var directoryMode = Mode(directoryPath);
                            var directoryAcl = windowsPermissions?.CaptureAccessControl(directoryPath, isDirectory: true);
                            entries.Add(new(directory.Relative, 0, "", directoryInfo.LastWriteTimeUtc, directoryMode, IsDirectory: true,
                                WindowsAccessControl: directoryAcl));
                            covered.Add(directory.Relative);
                        }
                        foreach (var item in items)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var relative = directory.Relative.Length == 0 ? item.Name : directory.Relative + "/" + item.Name;
                            if (!IsValidArchiveName(relative))
                            {
                                skipped.Add(new(relative, "InvalidName"));
                                MarkCovered(relative);
                                continue;
                            }
                            if (IsInternalTemp(relative)) continue;
                            var isDirectory = (item.Attributes & FileAttributes.Directory) != 0;
                            if (Excluded(relative, excludes) || !Allowed(relative, isDirectory)) continue;
                            var outcome = await ProcessEntryAsync(item, relative, Path.Combine(directoryPath, item.Name),
                                root, staging, source, includes, archive, buffer, transferred, progress, queue, cancellationToken).ConfigureAwait(false);
                            transferred = outcome.Transferred;
                            if (outcome.Skipped is { } skip) { skipped.Add(skip); MarkCovered(relative); }
                            else if (outcome.Entry is { } entry)
                            {
                                entries.Add(entry);
                                covered.Add(relative);
                                if (!entry.IsDirectory && !entry.IsSymlink) copiedFiles++;
                            }
                        }
                    }
                    catch (StagingOrArchiveException ex)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException!).Throw();
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && ex is not FileAccessFailureException)
                    {
                        skipped.Add(new(directory.Relative, "FolderAccessDenied"));
                        MarkCovered(directory.Relative);
                    }
                    catch (InvalidDataException)
                    {
                        skipped.Add(new(directory.Relative, "FolderAccessDenied"));
                        MarkCovered(directory.Relative);
                    }
                }
                foreach (var selection in selectedPaths)
                    if (!covered.Contains(selection))
                        throw new FileNotFoundException("A selected source does not exist or matches no included entries.");
                if (copiedFiles == 0 && skipped.Count > 0 || skipped.Count > copiedFiles)
                {
                    var dominant = DominantReason(skipped);
                    var failureKind = copiedFiles > 0 ? FileFailureKind.Other : dominant switch
                    {
                        "Locked" => FileFailureKind.Locked,
                        "AccessDenied" => FileFailureKind.AccessDenied,
                        _ => FileFailureKind.Other
                    };
                    throw new FileAccessFailureException(failureKind, skipped[0].RelativePath,
                        (copiedFiles == 0 ? "No source files could be read: " : "More files were left out of the backup than were read: ") + dominant);
                }
                var manifest = new FileBackupManifest(1, DateTimeOffset.UtcNow, source.SourceReference, entries, skipped);
                await using (var stream = archive.CreateEntry(ManifestName, CompressionLevel.Optimal).Open())
                    await JsonSerializer.SerializeAsync(stream, manifest, FileBackupJsonContext.Default.FileBackupManifest, cancellationToken).ConfigureAwait(false);
                await archive.DisposeAsync().ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
                succeeded = true;
                if (lease is not null) lease.Succeeded = true;
                return (manifest, archivePath);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        finally
        {
            if (lease is not null) await lease.DisposeAsync().ConfigureAwait(false);
            if (!succeeded && File.Exists(archivePath)) File.Delete(archivePath);
        }
    }

    public async Task<FileBackupManifest> InspectAsync(string archivePath, CancellationToken cancellationToken, bool verifyContents = true)
    {
        await using var input = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        var manifest = await ReadManifestAsync(archive, cancellationToken).ConfigureAwait(false);
        if (verifyContents)
        {
            foreach (var entry in manifest.Files.Where(entry => !entry.IsDirectory && !entry.IsSymlink))
            {
                await using var content = archive.GetEntry(ContentPrefix + entry.RelativePath)!.Open();
                var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken).ConfigureAwait(false));
                if (!string.Equals(checksum, entry.Sha256Checksum, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("An archive entry does not match its manifest checksum.");
            }
        }
        return manifest;
    }

    public void CheckTargetWritable(string targetDirectory, string relativeDirectory = "", string? failureRelativePath = null)
    {
        var root = ExistingRoot(targetDirectory);
        if (!OperatingSystem.IsWindows() && FileBrowseDefaults.IsForbiddenTarget(FileSourceBrowser.RealPath(root)))
            throw new FileAccessFailureException(FileFailureKind.AccessDenied, null, "The agent's own folders cannot be used as a restore target.");
        var (probeDir, existingRelative) = NearestExistingFolder(root, relativeDirectory);
        var detail = failureRelativePath ?? (existingRelative.Length == 0 ? null : existingRelative);
        var probe = Path.Combine(probeDir, InternalWriteCheckPrefix + Guid.NewGuid().ToString("N"));
        var directoryProbe = Path.Combine(probeDir, InternalWriteCheckPrefix + "dir-" + Guid.NewGuid().ToString("N"));
        Exception? failure = null;
        try
        {
            using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
            CreatePrivateDirectory(directoryProbe);
            Directory.Delete(directoryProbe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && ex is not FileAccessFailureException)
        {
            failure = WrapFileAccessFailure(ex, detail, "The restore target folder is not writable.");
        }
        if (Directory.Exists(directoryProbe))
        {
            try { Directory.Delete(directoryProbe); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                failure ??= WrapFileAccessFailure(ex, detail, "The restore target folder is not writable.");
            }
        }
        if (failure is not null) throw failure;
    }

    public void CheckRestoreTargetFoldersWritable(string targetDirectory, string relativeDirectory, IReadOnlyList<string> folders, int maxFolders = MaximumRestoreFoldersToCheck)
    {
        var root = ExistingRoot(targetDirectory);
        var (_, prefix) = NearestExistingFolder(root, relativeDirectory);
        var checkedCount = 0;
        var seen = new HashSet<string>(Paths);
        foreach (var folder in folders)
        {
            if (checkedCount >= maxFolders) break;
            var combined = prefix.Length == 0 ? Normalize(folder) : prefix + "/" + Normalize(folder);
            if (!seen.Add(combined)) continue;
            var (full, existingRelative) = NearestExistingFolder(root, combined);
            if (!Directory.Exists(full)) continue;
            checkedCount++;
            CheckTargetWritable(full, "", existingRelative.Length == 0 ? null : existingRelative);
        }
    }

    public void CheckRestoreTargetPathsWritable(string targetDirectory, string relativeDirectory,
        IReadOnlyList<string> chosenPaths, IReadOnlyList<string>? manifestFolders, int maxFolders = MaximumRestoreFoldersToCheck, bool allowOverwriteFile = false)
    {
        var root = ExistingRoot(targetDirectory);
        var (_, prefix) = NearestExistingFolder(root, relativeDirectory);
        var checkedCount = 0;
        var seen = new HashSet<string>(Paths);
        if (OperatingSystem.IsWindows())
        {
            var invalid = chosenPaths.Where(path => path.Contains(':') || path.Contains('\\')).ToArray();
            if (invalid.Length > 0)
                throw new FileAccessFailureException(FileFailureKind.Other, invalid[0].Replace(':', '_').Replace('\\', '_'),
                    $"{invalid.Length} files in this backup cannot be restored on Windows (first: {invalid[0]}). Choose other files to restore.");
        }
        void Probe(string relativeFolder, bool allowFinalFile)
        {
            if (checkedCount >= maxFolders) return;
            var combined = prefix.Length == 0 ? relativeFolder : relativeFolder.Length == 0 ? prefix : prefix + "/" + relativeFolder;
            if (!seen.Add(combined)) return;
            var (full, existingRelative) = NearestExistingFolder(root, combined, allowFinalFile);
            if (!Directory.Exists(full)) return;
            checkedCount++;
            CheckTargetWritable(full, "", existingRelative.Length == 0 ? null : existingRelative);
        }
        foreach (var path in chosenPaths) Probe(Normalize(path), allowOverwriteFile);
        if (manifestFolders is not null)
            foreach (var folder in manifestFolders) Probe(Normalize(folder), false);
        if (relativeDirectory.Length > 0) Probe("", false);
        else if (chosenPaths.Count == 0 && manifestFolders is null) Probe("", false);
    }

    private static (string Full, string Relative) NearestExistingFolder(string root, string relative, bool allowFinalFile = false)
    {
        var normalized = Normalize(relative, allowRoot: true);
        var current = root;
        var prefix = "";
        var existingPrefix = "";
        if (normalized.Length == 0) return (current, prefix);
        var parts = normalized.Split('/');
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            prefix = prefix.Length == 0 ? part : prefix + "/" + part;
            var next = Path.Combine(current, part);
            try
            {
                var attributes = File.GetAttributes(next);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("A path contains a symbolic link or reparse point.");
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    if (allowFinalFile && index == parts.Length - 1) break;
                    throw new FileAccessFailureException(FileFailureKind.TargetExists, prefix, "A restore target path conflicts with an existing file.");
                }
                current = next;
                existingPrefix = prefix;
            }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && ex is not FileAccessFailureException)
            {
                throw WrapFileAccessFailure(ex, prefix, "The restore target folder could not be accessed.");
            }
        }
        return (current, existingPrefix);
    }

    public async Task RestoreAsync(string stagedArchivePath, string targetDirectory, bool overwrite, IReadOnlyList<string>? selectedFiles,
        IProgress<long>? progress, CancellationToken cancellationToken, string relativeDirectory = "")
    {
        RequirePlatformPermissions();
        var root = ExistingRoot(targetDirectory);
        var checkedRoot = CheckedPath(root, Normalize(relativeDirectory, allowRoot: true));
        if (selectedFiles is { Count: 0 }) throw new ArgumentException("An explicit restore selection cannot be empty.", nameof(selectedFiles));
        await using var input = new FileStream(stagedArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        var manifest = await ReadManifestAsync(archive, cancellationToken).ConfigureAwait(false);
        var selection = selectedFiles?.Select(path => Normalize(path, allowRoot: true)).Distinct(Paths).ToArray();
        var entries = manifest.Files.Where(entry => selection is null || selection.Any(path => Covers(path, entry.RelativePath))).ToArray();
        if (selection is not null && selection.Any(path => !entries.Any(entry => Covers(path, entry.RelativePath))))
            throw new ArgumentException("A restore selection is not present in the manifest.", nameof(selectedFiles));
        if (OperatingSystem.IsWindows())
        {
            var invalid = entries.Where(entry => entry.RelativePath.Contains(':') || entry.RelativePath.Contains('\\')).Select(entry => entry.RelativePath).ToArray();
            if (invalid.Length > 0)
                throw new FileAccessFailureException(FileFailureKind.Other, invalid[0].Replace(':', '_').Replace('\\', '_'),
                    $"{invalid.Length} files in this backup cannot be restored on Windows (first: {invalid[0]}). Choose other files to restore.");
        }
        var plannedLinks = entries.Where(entry => entry.IsSymlink).Select(entry => entry.RelativePath).ToHashSet(Paths);
        foreach (var entry in entries)
        {
            if (entry.WindowsAccessControl is { } descriptor)
            {
                if (windowsPermissions is null)
                    throw new PlatformNotSupportedException("Restoring Windows access restrictions requires the Windows platform adapter.");
                windowsPermissions.ValidateAccessControl(descriptor);
            }
            if (entry.IsSymlink) ValidateLink(checkedRoot, entry.RelativePath, entry.SymlinkTarget!, plannedLinks);
            session.CheckTarget(entry.RelativePath, entry.IsDirectory, entry.IsSymlink, overwrite);
        }
        var mounts = LoadMounts();
        var stagingByVolume = new Dictionary<string, string>(Paths);
        string VolumeOf(string path) => VolumeKey(path, mounts);
        string StagingFor(string targetPath)
        {
            var volume = VolumeOf(targetPath);
            if (stagingByVolume.TryGetValue(volume, out var existing)) return existing;
            var volumeTargets = entries.Where(entry => !entry.IsDirectory && !entry.IsSymlink)
                .Select(entry => CheckedPath(root, entry.RelativePath))
                .Where(path => Paths.Equals(VolumeOf(path), volume)).ToArray();
            var baseDirectory = ChooseStagingBase(volume, volumeTargets);
            var stagingDirectory = Path.Combine(baseDirectory, InternalRestorePrefix + Guid.NewGuid().ToString("N"));
            CreatePrivateDirectory(stagingDirectory);
            stagingByVolume[volume] = stagingDirectory;
            return stagingDirectory;
        }
        var applied = new List<(string Target, string? Backup, bool Installed)>();
        var createdDirectories = new List<string>();
        var removeStaging = false;
        try
        {
            long transferred = 0;
            var stagedTokens = new List<string>();
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                foreach (var entry in entries.Where(entry => !entry.IsDirectory && !entry.IsSymlink))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var zipEntry = archive.GetEntry(ContentPrefix + entry.RelativePath)!;
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using var from = zipEntry.Open();
                    await using var to = session.OpenStageWrite(entry.RelativePath, out var stagedToken);
                    stagedTokens.Add(stagedToken);
                    long copied = 0;
                    int count;
                    while ((count = await from.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
                    {
                        copied = checked(copied + count);
                        if (copied > entry.SizeBytes) throw new InvalidDataException("An archive entry exceeds its manifest size.");
                        hash.AppendData(buffer, 0, count);
                        await to.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                        transferred += count;
                        progress?.Report(transferred);
                    }
                    if (copied != entry.SizeBytes || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), entry.Sha256Checksum, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("An archive entry does not match its manifest checksum.");
                    await to.FlushAsync(cancellationToken).ConfigureAwait(false);
                    to.Flush(flushToDisk: true);
                    await to.DisposeAsync().ConfigureAwait(false);
                    session.FinalizeStagedFile(stagedToken, entry.LastWriteTimeUtc, entry.UnixMode, entry.WindowsAccessControl);
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
            foreach (var entry in entries.Where(entry => entry.IsDirectory && !entry.IsSymlink).OrderBy(entry => entry.RelativePath.Length))
                session.EnsureDirectories(entry.RelativePath, createdDirectories);
            var fileIndex = 0;
            foreach (var entry in entries.Where(entry => !entry.IsDirectory && !entry.IsSymlink).Concat(entries.Where(entry => entry.IsSymlink)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var slash = entry.RelativePath.LastIndexOf('/');
                if (slash >= 0) session.EnsureDirectories(entry.RelativePath[..slash], createdDirectories);
                if (entry.IsSymlink) ValidateLink(checkedRoot, entry.RelativePath, entry.SymlinkTarget!, plannedLinks);
                var appliedIndex = applied.Count;
                applied.Add(new(entry.RelativePath, entry.IsDirectory, entry.IsSymlink, null, false));
                string? backup;
                if (entry.IsSymlink)
                {
                    session.InstallSymbolicLink(entry.RelativePath, entry.SymlinkTarget!, entry.IsDirectory, overwrite, out backup);
                }
                else
                {
                    session.InstallFile(stagedTokens[fileIndex++], entry.RelativePath, overwrite,
                        entry.LastWriteTimeUtc, entry.UnixMode, entry.WindowsAccessControl, out backup);
                }
                applied[appliedIndex] = new(entry.RelativePath, entry.IsDirectory, entry.IsSymlink, backup, true);
            }
            foreach (var entry in entries.Where(entry => entry.IsDirectory && !entry.IsSymlink).OrderByDescending(entry => entry.RelativePath.Length))
            {
                if (!createdDirectories.Contains(entry.RelativePath, Paths)) continue;
                session.SetDirectoryMetadata(entry.RelativePath, entry.LastWriteTimeUtc, entry.UnixMode, entry.WindowsAccessControl);
            }
            removeStaging = true;
        }
        catch (Exception original)
        {
            var errors = new List<Exception> { original };
            try { session.Rollback(applied, createdDirectories); }
            catch (AggregateException rollbackErrors) { errors.AddRange(rollbackErrors.InnerExceptions); }
            catch (Exception rollbackError) { errors.Add(rollbackError); }
            removeStaging = errors.Count == 1;
            if (!removeStaging) throw new AggregateException("Restore failed and rollback is incomplete; the owned staging directory retains original files.", errors);
            throw;
        }
        finally { if (removeStaging) session.CleanupStaging(); }
    }

    private IRestoreTargetSession CreateRestoreSession(RestoreTargetSessionOptions options)
    {
        if (_createRestoreSession is not null) return _createRestoreSession(options);
        return OperatingSystem.IsLinux() && options.WindowsPermissions is null
            ? new LinuxRestoreTargetSession(options)
            : new WindowsRestoreTargetSession(options, ChooseStagingBase);
    }

    internal static IReadOnlyList<string> LoadMounts()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/proc/self/mountinfo")) return [];
        var mounts = new List<string>();
        try
        {
            foreach (var line in File.ReadLines("/proc/self/mountinfo"))
            {
                var fields = line.Split(' ');
                if (fields.Length >= 5) mounts.Add(UnescapeMountField(fields[4]));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return mounts.OrderByDescending(point => point.Length).ToArray();
    }

    internal static string VolumeKey(string path, IReadOnlyList<string>? mounts = null)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return Path.GetPathRoot(full) ?? full;
        foreach (var point in mounts ?? LoadMounts())
        {
            var prefix = Path.EndsInDirectorySeparator(point) ? point : point + Path.DirectorySeparatorChar;
            if (full.Equals(Path.TrimEndingDirectorySeparator(point)) || full.StartsWith(prefix, PathComparison)) return point;
        }
        return Path.GetPathRoot(full) ?? full;
    }

    private static string UnescapeMountField(string field)
    {
        if (!field.Contains('\\')) return field;
        var builder = new System.Text.StringBuilder(field.Length);
        for (var index = 0; index < field.Length; index++)
        {
            if (field[index] == '\\' && index + 3 < field.Length
                && field[index + 1] is >= '0' and <= '7' && field[index + 2] is >= '0' and <= '7' && field[index + 3] is >= '0' and <= '7')
            {
                builder.Append((char)Convert.ToInt32(field.Substring(index + 1, 3), 8));
                index += 3;
            }
            else builder.Append(field[index]);
        }
        return builder.ToString();
    }

    internal string ChooseStagingBase(string volume, IReadOnlyList<string> targetPaths, int maxCandidates = 100)
    {
        var attempts = 0;
        foreach (var start in targetPaths.Select(path => Path.GetDirectoryName(Path.GetFullPath(path)))
            .Where(dir => dir is not null).Distinct(Paths).OrderByDescending(dir => dir!.Length).Take(maxCandidates))
        {
            for (var dir = start; dir is not null && dir.Length >= volume.Length && attempts < maxCandidates; dir = Path.GetDirectoryName(dir))
            {
                if (!Directory.Exists(dir)) continue;
                attempts++;
                try { CheckTargetWritable(dir); return dir; }
                catch (FileAccessFailureException) { }
            }
        }
        throw new FileAccessFailureException(FileFailureKind.AccessDenied, null, "No writable restore staging folder was found on the target volume.");
    }

    private static async Task<FileBackupManifest> ReadManifestAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var names = new HashSet<string>(Paths);
        foreach (var entry in archive.Entries)
        {
            _ = ValidateManifestPath(entry.FullName);
            if (!names.Add(entry.FullName)) throw new InvalidDataException("Duplicate archive entries are not allowed.");
        }
        var manifestEntry = archive.GetEntry(ManifestName) ?? throw new InvalidDataException("The file manifest is missing.");
        await using var stream = manifestEntry.Open();
        var manifest = await JsonSerializer.DeserializeAsync(stream, FileBackupJsonContext.Default.FileBackupManifest, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The file manifest is invalid.");
        if (manifest.Version != 1 || manifest.Files is null) throw new InvalidDataException("The file manifest version is unsupported.");
        var files = new Dictionary<string, FileManifestEntry>(Paths);
        foreach (var entry in manifest.Files)
        {
            _ = ValidateManifestPath(entry.RelativePath);
            if (!files.TryAdd(entry.RelativePath, entry) || entry.SizeBytes < 0 || entry.UnixMode is { } mode && (mode & ~SafeModes) != 0)
                throw new InvalidDataException("The file manifest contains invalid or duplicate entries.");
            if (entry.IsSymlink && string.IsNullOrEmpty(entry.SymlinkTarget)) throw new InvalidDataException("A symbolic link target is missing.");
            if (entry.WindowsAccessControl is { } descriptor
                && (entry.IsSymlink || descriptor.Length is 0 or > 65536 || entry.UnixMode is not null))
                throw new InvalidDataException("The file manifest contains invalid Windows access metadata.");
            if (!entry.IsDirectory && !entry.IsSymlink)
            {
                if (entry.Sha256Checksum is not { Length: 64 } || !entry.Sha256Checksum.All(char.IsAsciiHexDigit)) throw new InvalidDataException("A file checksum is invalid.");
                var content = archive.GetEntry(ContentPrefix + entry.RelativePath);
                if (content is null || content.Length != entry.SizeBytes) throw new InvalidDataException("Archive content disagrees with the manifest.");
            }
        }
        foreach (var entry in files.Values)
        {
            var parent = entry.RelativePath;
            while (parent.LastIndexOf('/') is var slash && slash >= 0)
            {
                parent = parent[..slash];
                if (files.TryGetValue(parent, out var ancestor) && (!ancestor.IsDirectory || ancestor.IsSymlink))
                    throw new InvalidDataException("An archive entry is nested below a file or link.");
            }
        }
        if (archive.Entries.Count != files.Values.Count(entry => !entry.IsDirectory && !entry.IsSymlink) + 1)
            throw new InvalidDataException("The archive contains content not declared in its manifest.");
        return manifest;
    }

    private static Regex[] CompileGlobs(IReadOnlyList<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        return patterns.Select(pattern =>
        {
            if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 1024 || pattern.StartsWith('/') || pattern.Split('/').Any(segment => segment == ".."))
                throw new ArgumentException("Filters must be relative forward-slash wildcard patterns.");
            var expression = new StringBuilder("^");
            for (var index = 0; index < pattern.Length; index++)
            {
                var character = pattern[index];
                if (character == '\\')
                {
                    if (index + 1 >= pattern.Length || pattern[index + 1] is not ('*' or '?' or '[' or ']' or '\\'))
                        throw new ArgumentException("Filters may only escape *, ?, [, ] and \\.");
                    expression.Append(Regex.Escape(pattern[++index].ToString()));
                }
                else if (character == '*' && index + 1 < pattern.Length && pattern[index + 1] == '*')
                {
                    index++;
                    if (index + 1 < pattern.Length && pattern[index + 1] == '/') { index++; expression.Append("(?:.*/)?"); }
                    else expression.Append(".*");
                }
                else if (character == '*') expression.Append("[^/]*");
                else if (character == '?') expression.Append("[^/]");
                else expression.Append(Regex.Escape(character.ToString()));
            }
            expression.Append('$');
            return new Regex(expression.ToString(), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
                | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None));
        }).ToArray();
    }

    private static bool Included(string path, Regex[] patterns) => patterns.Any(pattern => pattern.IsMatch(path));
    private static bool Excluded(string path, Regex[] patterns)
    {
        while (true)
        {
            if (patterns.Any(pattern => pattern.IsMatch(path) || pattern.IsMatch(path + "/"))) return true;
            var slash = path.LastIndexOf('/');
            if (slash < 0) return false;
            path = path[..slash];
        }
    }

    private static bool Covers(string selection, string path) => selection.Length == 0 || Paths.Equals(selection, path) || path.StartsWith(selection + "/", PathComparison);
    internal static readonly AsyncLocal<bool?> WindowsNameRulesOverride = new();
    private static bool ConfinedNamesAllowSpecialChars => !(WindowsNameRulesOverride.Value ?? OperatingSystem.IsWindows());
    private static string Normalize(string path, bool allowRoot = false)
    {
        if (allowRoot && path is "" or ".") return "";
        var forbidden = ConfinedNamesAllowSpecialChars ? "" : ":\\";
        if (string.IsNullOrEmpty(path) || path.IndexOfAny(forbidden.ToCharArray()) >= 0 || path.Any(char.IsControl) || Path.IsPathRooted(path)
            || path.Split('/').Any(segment => segment is "" or "." or "..")) throw new InvalidDataException("A confined relative path is required.");
        return path;
    }

    private static string ValidateManifestPath(string path)
    {
        if (!BackupEntryNames.IsValid(path)) throw new InvalidDataException("A confined relative path is required.");
        return path;
    }
    private static string ExistingRoot(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("An existing absolute non-link directory is required.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool IsWithin(string root, string path) => Path.GetPathRoot(root) != root && path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, PathComparison);
    private static string CheckedPath(string root, string relative, bool allowFinalLink = false)
    {
        var result = root;
        if (relative.Length == 0) return result;
        var parts = Normalize(relative).Split('/');
        for (var index = 0; index < parts.Length; index++)
        {
            result = Path.Combine(result, parts[index]);
            try
            {
                if ((File.GetAttributes(result) & FileAttributes.ReparsePoint) != 0 && !(allowFinalLink && index == parts.Length - 1))
                    throw new IOException("A path contains a symbolic link or reparse point.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return result;
    }

    private static void ValidateLink(string root, string relative, string target, HashSet<string>? plannedLinks = null)
    {
        if (string.IsNullOrEmpty(target) || Path.IsPathRooted(target) || target.Any(char.IsControl) || !ConfinedNamesAllowSpecialChars && (target.Contains('\\') || target.Contains(':')))
            throw new InvalidDataException("Only confined relative symbolic links can be preserved.");
        var resolved = Path.GetDirectoryName(Path.Combine(root, relative))!;
        foreach (var part in target.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..")
            {
                if (Paths.Equals(root, resolved)) throw new InvalidDataException("A symbolic link escapes the source or target root.");
                resolved = Path.GetDirectoryName(resolved)!;
                continue;
            }
            resolved = CheckedPath(resolved, part);
            if (plannedLinks?.Contains(Path.GetRelativePath(root, resolved).Replace('\\', '/')) == true)
                throw new InvalidDataException("A symbolic link target traverses another symbolic link or reparse point.");
        }
    }

    private void RequirePlatformPermissions()
    {
        if (OperatingSystem.IsWindows() && windowsPermissions is null)
            throw new InvalidOperationException("Windows file backups require the Windows permissions adapter.");
    }

    private UnixFileMode? Mode(string path) => OperatingSystem.IsWindows() || windowsPermissions is not null ? null : File.GetUnixFileMode(path) & SafeModes;
    private void CreatePrivateDirectory(string path)
    {
        if (windowsPermissions is not null) windowsPermissions.CreatePrivateDirectory(path);
        else if (!OperatingSystem.IsWindows()) Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else throw new InvalidOperationException("Windows file restores require the Windows permissions adapter.");
    }
    private static FileAccessFailureException WrapFileAccessFailure(Exception error, string? relativePath, string message) =>
        new(FileErrorClassification.Classify(error), relativePath, message, error);
    private static bool IsInternalTemp(string relative) => relative.Split('/').Any(segment =>
        segment.StartsWith(InternalWriteCheckPrefix, StringComparison.Ordinal) || segment.StartsWith(InternalRestorePrefix, StringComparison.Ordinal));

    private static void CheckSelectedPaths(string root, IEnumerable<string> selected, FileSourcePolicy policy, bool preserveLinks = false)
    {
        foreach (var path in selected)
        {
            try
            {
                if (path.Length == 0) continue;
                var full = CheckedPath(root, path, allowFinalLink: preserveLinks);
                if (!policy.IsAllowed(full)) throw new UnauthorizedAccessException("A selected source is excluded from the file source.");
                if (preserveLinks && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                {
                    var target = (Directory.Exists(full) ? new DirectoryInfo(full).LinkTarget : new FileInfo(full).LinkTarget)
                        ?? throw new IOException("An unsupported reparse point was encountered.");
                    ValidateLink(root, path, target);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidDataException && ex is not FileAccessFailureException)
            {
                throw WrapFileAccessFailure(ex, path.Length == 0 ? null : path, "A selected source could not be read.");
            }
        }
    }

    private static IReadOnlyList<FileSystemInfo> TryEnumerate(string directoryPath, out string? error)
    {
        error = null;
        try { return [.. new DirectoryInfo(directoryPath).EnumerateFileSystemInfos()]; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            error = "FolderAccessDenied";
            return [];
        }
    }

    private static bool IsValidArchiveName(string relative) =>
        relative.Length > 0 && relative.Length <= 1024 && System.Text.Encoding.UTF8.GetByteCount(relative) <= 65535
        && BackupEntryNames.IsValid(relative) && (ConfinedNamesAllowSpecialChars || !relative.Any(ch => ch is '\\' or ':'));

    private static string ClassifyReadFailure(Exception error) => error switch
    {
        FileNotFoundException or DirectoryNotFoundException => "Vanished",
        _ when FileErrorClassification.IsFileLocked(error) => "Locked",
        _ when FileErrorClassification.IsAccessDenied(error) => "AccessDenied",
        _ => "Other"
    };

    private static string DominantReason(IReadOnlyList<FileSkippedEntry> skipped) =>
        skipped.GroupBy(entry => entry.Reason).MaxBy(group => group.Count())?.Key ?? "Other";

    private static (bool Special, string? Reason) IsSpecialFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            try { return ((File.GetAttributes(path) & FileAttributes.Device) != 0, null); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return (true, ClassifyReadFailure(ex)); }
        }
        if (!OperatingSystem.IsLinux()) return (false, null);
        if (Native.Statx(Native.AT_FDCWD, path, Native.AtSymlinkNoFollow, Native.StatxMode, out var info) != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            return (true, errno == 2 ? "Vanished" : errno is 1 or 13 ? "AccessDenied" : "Other");
        }
        return ((info.Mode & 0xF000) is not (0x8000 or 0x4000), null);
    }

    private async Task<(long Transferred, FileManifestEntry? Entry, FileSkippedEntry? Skipped)> ProcessEntryAsync(
        FileSystemInfo item, string relative, string itemPath, string root, string staging, FileSystemBackupSource source,
        Regex[] includes, ZipArchive archive, byte[] buffer, long transferred,
        IProgress<long>? progress, Queue<(string Relative, string FullPath)> queue, CancellationToken cancellationToken)
    {
        var isDirectory = (item.Attributes & FileAttributes.Directory) != 0;
        try
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (source.SymlinkPolicy == FileSymlinkPolicy.Skip || !Included(relative, includes)) return (transferred, null, null);
                var target = item.LinkTarget;
                if (target is null) return (transferred, null, new(relative, "Other"));
                try { ValidateLink(root, relative, target); }
                catch (InvalidDataException) { return (transferred, null, new(relative, "Other")); }
                return (transferred, new(relative, 0, "", item.LastWriteTimeUtc, null, true, target, isDirectory), null);
            }
            if (isDirectory)
            {
                queue.Enqueue((relative, itemPath));
                return (transferred, null, null);
            }
            if (!Included(relative, includes)) return (transferred, null, null);
            var special = IsSpecialFile(itemPath);
            if (special.Special) return (transferred, null, special.Reason is null ? null : new(relative, special.Reason));
            return await CopyStableFileAsync(itemPath, relative, root, staging, archive, source.Compress, buffer,
                transferred, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && ex is not FileAccessFailureException)
        {
            return (transferred, null, new(relative, ClassifyReadFailure(ex)));
        }
        catch (InvalidDataException)
        {
            return (transferred, null, new(relative, "InvalidName"));
        }
    }

    private static Exception StagingOrArchiveError(Exception ex)
    {
        if (FileErrorClassification.IsDiskFull(ex))
            return new FileAccessFailureException(FileFailureKind.DiskFull, null, "Not enough free space to write the backup archive.", ex);
        var wrapped = ex is DirectoryNotFoundException or FileNotFoundException
            ? new IOException("The staging directory is unavailable.", ex)
            : ex;
        return new StagingOrArchiveException(wrapped);
    }

    private sealed class StagingOrArchiveException(Exception inner) : Exception(inner.Message, inner);

    private const int InMemoryFileLimit = 1024 * 1024;

    private async Task<(long Transferred, FileManifestEntry? Entry, FileSkippedEntry? Skipped)> CopyStableFileAsync(string path, string relative,
        string root, string staging, ZipArchive archive, bool compress, byte[] buffer, long transferred,
        IProgress<long>? progress, CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var before = new FileInfo(path);
            long length;
            DateTime modified;
            try { length = before.Length; modified = before.LastWriteTimeUtc; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return (transferred, null, new(relative, ClassifyReadFailure(ex))); }

            var small = length <= InMemoryFileLimit;
            var temporary = small ? null : Path.Combine(staging, "read-" + Guid.NewGuid().ToString("N"));
            byte[] content = [];
            byte[] hash;
            long copied = 0;
            var grew = false;
            try
            {
                using var hashCalculator = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var memory = small ? new MemoryStream() : null;
                Stream input;
                try { CheckedPath(root, relative); input = _openSourceFile(path, root); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return (transferred, null, new(relative, ClassifyReadFailure(ex))); }
                await using (input.ConfigureAwait(false))
                {
                    FileStream? tempStream = null;
                    if (temporary is not null)
                    {
                        try
                        {
                            tempStream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            throw StagingOrArchiveError(ex);
                        }
                    }
                    try
                    {
                        while (true)
                        {
                            int count;
                            try { count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); }
                            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return (transferred, null, new(relative, ClassifyReadFailure(ex))); }
                            if (count == 0) break;
                            copied += count;
                            if (copied > length)
                            {
                                grew = true;
                                break;
                            }
                            try
                            {
                                if (tempStream is not null) await tempStream.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                                else await memory!.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                if (FileErrorClassification.IsDiskFull(ex))
                                    throw new FileAccessFailureException(FileFailureKind.DiskFull, null, "Not enough free space to write the backup archive.", ex);
                                throw new StagingOrArchiveException(ex);
                            }
                            hashCalculator.AppendData(buffer, 0, count);
                        }
                    }
                    finally
                    {
                        if (tempStream is not null)
                        {
                            try { await tempStream.DisposeAsync().ConfigureAwait(false); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                if (FileErrorClassification.IsDiskFull(ex))
                                    throw new FileAccessFailureException(FileFailureKind.DiskFull, null, "Not enough free space to write the backup archive.", ex);
                                throw new StagingOrArchiveException(ex);
                            }
                        }
                    }
                }
                content = memory?.ToArray() ?? [];
                hash = hashCalculator.GetHashAndReset();

                transferred += copied;
                progress?.Report(transferred);
                if (grew || copied != length)
                {
                    if (attempt < maxAttempts - 1) { await Task.Delay(25, cancellationToken).ConfigureAwait(false); continue; }
                    return (transferred, null, new(relative, "Changed"));
                }
                try { before.Refresh(); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return (transferred, null, new(relative, ClassifyReadFailure(ex))); }
                if (before.Length != length || before.LastWriteTimeUtc != modified)
                {
                    if (attempt < maxAttempts - 1) { await Task.Delay(25, cancellationToken).ConfigureAwait(false); continue; }
                    return (transferred, null, new(relative, "Changed"));
                }
                UnixFileMode? mode;
                string? accessControl;
                try { mode = Mode(path); accessControl = windowsPermissions?.CaptureAccessControl(path, isDirectory: false); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return (transferred, null, new(relative, ClassifyReadFailure(ex))); }

                await WriteArchiveEntryAsync(content, temporary, relative, archive, compress, buffer, cancellationToken).ConfigureAwait(false);
                return (transferred, new(relative, copied, Convert.ToHexStringLower(hash), modified, mode,
                    WindowsAccessControl: accessControl), null);
            }
            finally { if (temporary is not null && File.Exists(temporary)) File.Delete(temporary); }
        }
        return (transferred, null, new(relative, "Changed"));
    }

    private async Task WriteArchiveEntryAsync(byte[] memoryContent, string? temporary, string relative,
        ZipArchive archive, bool compress, byte[] buffer, CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(ContentPrefix + relative, compress ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
        try
        {
            await using Stream sourceStream = temporary is null
                ? new MemoryStream(memoryContent, writable: false)
                : new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
            await using var compressed = entry.Open();
            int chunk;
            while ((chunk = await sourceStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
                await compressed.WriteAsync(buffer.AsMemory(0, chunk), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FileAccessFailureException(FileErrorClassification.IsDiskFull(ex) ? FileFailureKind.DiskFull : FileFailureKind.Other,
                null, "The backup archive could not be written.", ex);
        }
    }

    private static class Native
    {
        public const int AT_FDCWD = -100;
        public const int AtSymlinkNoFollow = 0x100;
        public const uint StatxMode = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        public struct StatxTimestamp
        {
            public long Sec;
            public uint Nsec;
            public int Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct StatxBuf
        {
            public uint Mask, Blksize;
            public ulong Attributes;
            public uint Nlink, Uid, Gid;
            public ushort Mode;
            public ushort Spare0;
            public ulong Ino, Size, Blocks, AttributesMask;
            public StatxTimestamp Atime, Btime, Ctime, Mtime;
            public uint RdevMajor, RdevMinor, DevMajor, DevMinor;
            public ulong MntId;
            public uint DioMemAlign, DioOffsetAlign;
            public ulong S0, S1, S2, S3, S4, S5, S6, S7, S8, S9, S10, S11;
        }

        [DllImport("libc", SetLastError = true, EntryPoint = "statx")]
        public static extern int Statx(int dirfd, string pathname, int flags, uint mask, out StatxBuf statxbuf);
    }

    private void EnsureDirectories(string root, string relative, List<string> created)
    {
        var prefix = "";
        foreach (var part in Normalize(relative).Split('/'))
        {
            prefix = prefix.Length == 0 ? part : prefix + "/" + part;
            var path = CheckedPath(root, prefix);
            if (Directory.Exists(path)) continue;
            CreatePrivateDirectory(path);
            created.Add(path);
        }
    }
}

[JsonSerializable(typeof(FileBackupManifest))]
internal partial class FileBackupJsonContext : JsonSerializerContext;

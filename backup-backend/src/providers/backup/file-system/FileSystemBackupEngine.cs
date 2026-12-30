using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.SnapshotProviders.Abstractions;

namespace BackupPlatform.BackupProviders.FileSystem;

public sealed record FileSystemRoot(string RootDirectory, SnapshotKind? SnapshotKind = null, string? SnapshotSource = null,
    IReadOnlyList<string>? ExcludedPaths = null);

public sealed class FileSystemBackupEngine(IReadOnlyDictionary<string, FileSystemRoot> roots, FileSystemBackupProvider archives, TimeProvider time, double stagingSpaceMultiplier = 2.0, string? readyRestoreDirectory = null)
    : IDatabaseBackupProvider, IDatabaseRestoreProvider
{
    public DatabaseEngineId Engine { get; } = new("file-system");
    private DatabaseInstanceInfo Instance => new(Engine, Environment.MachineName, null, "1", "File archive", OperatingSystem.IsWindows() ? "Windows" : "Linux");
    private static readonly DatabaseCapabilitySet Capabilities = new(new[] { "file-system.backup.full", "file-system.restore.full", "file-system.restore.precheck", "file-system.restore.discovery" }
        .Select(id => new DatabaseCapability(new(id), DatabaseCapabilitySupport.Supported, "supported", "Configured file-source archives are supported.")));

    public Task<DatabaseInstanceDiscovery> DiscoverAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, CancellationToken cancellationToken)
    {
        RequireLocal(connection, credential);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new DatabaseInstanceDiscovery(Instance, Capabilities, roots.Select(pair => new DatabaseInfo(pair.Key, false,
            Directory.Exists(pair.Value.RootDirectory) ? DatabaseAvailability.Online : DatabaseAvailability.Unavailable, Capabilities)).ToArray()));
    }

    public Task<BackupPreCheckReport> PreCheckFullBackupAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, FullBackupPreCheckRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var report = CheckSource(connection, credential, request.DatabaseName);
        var items = report.Items.ToList();
        if (!HasBackupReadCapability() && (OperatingSystem.IsWindows() || Environment.UserName.StartsWith("backup-agent", StringComparison.Ordinal)))
            items.Add(new("file-system.capability", BackupPreCheckStatus.Failed, "agent-capability-missing",
                "This agent cannot read every file on the computer. Remove it with its identity and install it again.", BackupFailureCause.InvalidConfiguration));
        if (request.Staging is not { Kind: StagingMappingKind.SameHost } staging || !new AgentStagingDirectory(staging.AgentDirectory).Inspect().CanWrite)
            items.Add(new("file-system.staging", BackupPreCheckStatus.Failed, "staging-invalid", "File backups require writable same-host staging.", BackupFailureCause.StagingInvalid));
        else if (report.CanProceed && request.Files is { } selection)
        {
            try
            {
                var access = new AgentStagingDirectory(staging.AgentDirectory).Inspect();
                var (size, largeFileBytes) = archives.EstimateStaging(roots[request.DatabaseName].RootDirectory, selection, cancellationToken, roots[request.DatabaseName].ExcludedPaths);
                var needed = Math.Ceiling(size * stagingSpaceMultiplier) + largeFileBytes;
                if (access.FreeBytes is { } free && free < needed)
                    items.Add(new(BackupPreCheckIds.StagingDiskSpace, BackupPreCheckStatus.Failed, "staging-insufficient-space",
                        $"The staging directory has {free} bytes free but the backup needs at least {needed:0} bytes ({stagingSpaceMultiplier}x the {size} byte selection). No backup was started.",
                        BackupFailureCause.StagingInvalid) { StagingNeededBytes = needed >= long.MaxValue ? long.MaxValue : (long)needed, StagingAvailableBytes = free });
            }
            catch (FileAccessFailureException error)
            {
                var (reason, cause) = FailureOf(error);
                items.Add(new(BackupPreCheckIds.StagingDiskSpace, BackupPreCheckStatus.Failed, reason,
                    "The selected files could not be inspected before backup.", cause)
                {
                    FailureDetail = FileErrorClassification.SanitizeRelativePath(error.RelativePath)
                });
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException or ArgumentException or System.IO.InvalidDataException or OverflowException)
            {
                var (reason, cause) = FailureOf(error);
                items.Add(new(BackupPreCheckIds.StagingDiskSpace, BackupPreCheckStatus.Failed, reason,
                    "The selected files could not be inspected before backup.", cause));
            }
        }
        foreach (var capability in request.RequestedCapabilities)
            if (Capabilities.SupportOf(capability) != DatabaseCapabilitySupport.Supported)
                items.Add(new(BackupPreCheckIds.RequestedCapability(capability), BackupPreCheckStatus.Failed, "unsupported", "The requested file-backup capability is unavailable.", BackupFailureCause.Unsupported));
        return Task.FromResult(new BackupPreCheckReport(items));
    }

    public async Task<FullBackupResult> ExecuteFullBackupAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, FullBackupRequest request,
        IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        var clock = request.Clock ?? time;
        var started = clock.GetUtcNow();
        string? archivePath = null;
        try
        {
            RequireLocal(connection, credential);
            if (request.Staging.Kind != StagingMappingKind.SameHost || !roots.TryGetValue(request.DatabaseName, out var root)) throw new ArgumentException("Unknown file source or staging mapping.");
            var selection = request.Options.Files ?? throw new ArgumentException("File selection is required.");
            if (!Enum.TryParse<FileSymlinkPolicy>(selection.SymlinkPolicy, out var links) || !Enum.IsDefined(links)) throw new ArgumentException("Invalid symbolic link policy.");
            var source = new FileSystemBackupSource(root.RootDirectory, selection.Includes, selection.Excludes, links, selection.Paths,
                root.SnapshotKind, root.SnapshotSource, request.DatabaseName, request.Options.Compression != BackupOptionMode.Off, root.ExcludedPaths);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(request.BackupTimeout);
            var (manifest, temporary) = await archives.CreateBackupAsync(source, request.Staging.AgentDirectory.Value,
                new InlineProgress<long>(bytes => progress?.Report(new(BackupExecutionStage.BackingUp, null, bytes, null, clock.GetUtcNow()))), deadline.Token).ConfigureAwait(false);
            archivePath = temporary;
            var finalPath = Path.Combine(request.Staging.AgentDirectory.Value, request.StagedFileName);
            File.Move(archivePath, finalPath);
            archivePath = finalPath;
            var backedUp = clock.GetUtcNow();
            progress?.Report(new(BackupExecutionStage.Verifying, null, null, null, backedUp));
            deadline.CancelAfter(request.VerifyTimeout);
            await archives.InspectAsync(archivePath, deadline.Token).ConfigureAwait(false);
            var finished = clock.GetUtcNow();
            var staged = new StagedBackupFile(request.Staging.ServerDirectory.Combine(request.StagedFileName), new(archivePath), request.StagedFileName, new FileInfo(archivePath).Length);
            return new(FullBackupStatus.Succeeded, null, new(Instance, request.DatabaseName, new Dictionary<string, string>
            {
                ["archive-format"] = "file-manifest-zip-v1", ["source-kind"] = "file-system", ["file-count"] = manifest.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["symlink-policy"] = selection.SymlinkPolicy, ["snapshot"] = root.SnapshotKind?.ToString() ?? "None"
            }), new(request.Options, new(true, true, source.Compress)), started, finished, started, backedUp, staged,
                new(BackupVerificationStatus.Passed, "manifest-sha256-readback", backedUp, finished),
                root.SnapshotKind is null ? [new("file-system.live-source", "Live files are checked for changes; select a configured snapshot source for a point-in-time view.")] : [], StagingCleanup.NotNeeded)
        {
            SkippedFiles = ToSkippedFiles(manifest.Skipped)
        };
        }

        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException or InvalidOperationException or PlatformNotSupportedException or System.Text.Json.JsonException or System.IO.InvalidDataException)
        {
            var cancelled = error is OperationCanceledException && cancellationToken.IsCancellationRequested;
            var cleanup = Cleanup(archivePath, cancelled || request.OnFailure == StagingFailurePolicy.Delete);
            var (reason, cause) = FailureOf(error);
            var failure = new BackupFailure(cancelled ? BackupFailureKind.Cancelled : BackupFailureKind.VerificationFailed,
                BackupExecutionStage.BackingUp, cancelled ? "cancelled" : reason, "The file backup did not complete; original source files were not changed.", cause)
            {
                FailureDetail = cancelled ? null : FileErrorClassification.SanitizeRelativePath((error as FileAccessFailureException)?.RelativePath)
            };
            return new(cancelled ? FullBackupStatus.Cancelled : FullBackupStatus.Failed, failure, null, null, started, clock.GetUtcNow(), started, null, null, BackupVerification.NotRun, [], cleanup);
        }
    }

    private static SkippedFilesReport? ToSkippedFiles(IReadOnlyList<FileSkippedEntry>? skipped)
    {
        if (skipped is null || skipped.Count == 0) return null;
        var items = skipped.Select(entry => (Path: CleanSkippedPath(entry.RelativePath), entry.Reason))
            .Where(entry => entry.Path is not null).Take(100)
            .Select(entry => new SkippedFileEntry(entry.Path!, entry.Reason)).ToArray();
        return new(skipped.Count, items);
    }
    private static string? CleanSkippedPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Length > 1024 || !BackupEntryNames.IsValid(relativePath)) return null;
        var windows = OperatingSystem.IsWindows();
        if (windows && (relativePath.StartsWith('\\') || relativePath.Contains(':'))) return null;
        var segments = (windows ? relativePath.Replace('\\', '/') : relativePath).Split('/');
        return segments.Any(segment => segment is "" or "." or "..") ? null : relativePath;
    }
    public Task<BackupPreCheckReport> PreCheckRestoreAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, RestorePreCheckRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Mode == DatabaseRestoreMode.IsolatedVerification)
            return Task.FromResult(Failed("unsupported", "File archives are verified by their manifest; database verification mode does not apply."));
        return Task.FromResult(CheckRestoreTarget(CheckSource(connection, credential, request.DatabaseName, forRestore: true),
            request.Files, null));
    }

    public async Task<RestoreInspectionResult> InspectBackupAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, RestoreInspectionRequest request, CancellationToken cancellationToken)
    {
        var clock = request.Clock ?? time;
        var started = clock.GetUtcNow();
        try
        {
            RequireLocal(connection, credential);
            var path = request.AgentFile?.Value ?? throw new ArgumentException("Agent staging is required.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(request.VerifyTimeout);
            var manifest = await archives.InspectAsync(path, deadline.Token, request.RunVerifyOnly).ConfigureAwait(false);
            var header = new RestoreBackupHeader(manifest.SourceReference, RestoreBackupKind.Database, null, null, null, null, manifest.CreatedAt.UtcDateTime,
                manifest.CreatedAt.UtcDateTime, 1, manifest.Files.Sum(entry => entry.SizeBytes), true, true, true, false, null);
            var folders = manifest.Files.Where(entry => !entry.IsDirectory)
                .Select(entry => DirectParentFolder(entry.RelativePath))
                .Where(folder => folder.Length > 0).Distinct(StringComparer.Ordinal).Take(1000).ToArray();
            var metadata = new Dictionary<string, string>
            {
                ["archive-format"] = "file-manifest-zip-v1",
                ["file-count"] = manifest.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            };
            if (OperatingSystem.IsWindows())
            {
                var invalid = manifest.Files.Select(entry => entry.RelativePath)
                    .Where(path => path.Contains(':') || path.Contains('\\')).ToArray();
                if (invalid.Length > 0)
                {
                    metadata["windows-invalid-count"] = invalid.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    metadata["windows-invalid-paths"] = string.Join('\n', invalid);
                }
            }
            return new(new(header, [], request.RunVerifyOnly, request.RunVerifyOnly ? started : null, request.RunVerifyOnly ? clock.GetUtcNow() : null,
                metadata, folders), null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Text.Json.JsonException)
        {
            return new(null, new(RestoreFailureKind.BackupInvalid, RestoreExecutionStage.InspectingBackup, "file-archive-invalid", "The file archive or its manifest is invalid."));
        }
    }

    public Task<RestorePlanResult> PlanRestoreAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, RestorePlanRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var report = request.Mode == DatabaseRestoreMode.IsolatedVerification ? Failed("unsupported", "Database verification mode is unavailable for file archives.")
            : CheckRestoreTarget(CheckSource(connection, credential, request.DatabaseName, forRestore: true),
                request.Files, request.Inspection.EngineDetails);
        return Task.FromResult(new RestorePlanResult(report, report.CanProceed ? new([], new(Instance, null, null, false, null)) : null));
    }

    public async Task<DatabaseRestoreResult> ExecuteRestoreAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, DatabaseRestoreRequest request,
        IProgress<RestoreProgress>? progress, CancellationToken cancellationToken)
    {
        string? restoredFolder = null;
        var clock = request.Clock ?? time;
        var started = clock.GetUtcNow();
        try
        {
            RequireLocal(connection, credential);
            if (request.Mode == DatabaseRestoreMode.IsolatedVerification || !roots.TryGetValue(request.DatabaseName, out var root)) throw new ArgumentException("Unknown restore source reference.");
            var path = request.Steps[0].AgentFile?.Value ?? throw new ArgumentException("Agent staging is required.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(request.RestoreTimeout);
            var folder = ReadyRestoreSubfolder(request.Clock ?? time, request.DatabaseName);
            var readyRoot = readyRestoreDirectory ?? throw new InvalidOperationException("The agent has no ready restore folder; install the agent again.");
            restoredFolder = Path.Combine(readyRoot, folder);
            await archives.RestoreAsync(path, readyRoot, request.Files?.Paths,
                new InlineProgress<long>(bytes => progress?.Report(new(RestoreExecutionStage.Restoring, null, bytes, null, clock.GetUtcNow()))), deadline.Token,
                folder).ConfigureAwait(false);
            return new(DatabaseRestoreStatus.Succeeded, null, DatabaseRestoreTargetState.Online, "Restored", started, clock.GetUtcNow(), started, clock.GetUtcNow(), [],
                [new BackupWarning("ready-restore", restoredFolder)]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException or InvalidOperationException or PlatformNotSupportedException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            var cancelled = error is OperationCanceledException && cancellationToken.IsCancellationRequested;
            var (kind, reason, cause) = cancelled
                ? (RestoreFailureKind.Cancelled, "cancelled", BackupFailureCause.Unclassified)
                : RestoreFailureOf(error);
            var message = "File restore did not complete." + CleanupRestoredFolder(restoredFolder);
            return new(cancelled ? DatabaseRestoreStatus.Cancelled : DatabaseRestoreStatus.Failed,
                new(kind, RestoreExecutionStage.Restoring, reason, message, cause),
                DatabaseRestoreTargetState.NotModified, null, started, clock.GetUtcNow(), started, null, [], []);
        }
        catch
        {
            _ = CleanupRestoredFolder(restoredFolder);
            throw;
        }
    }

    private static string CleanupRestoredFolder(string? folder)
    {
        if (folder is null || !Directory.Exists(folder)) return string.Empty;
        try
        {
            MakeRestoredFoldersWritable(folder);
            Directory.Delete(folder, recursive: true);
            return string.Empty;
        }
        catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
        {
            return $" The ready folder '{folder}' could not be removed.";
        }
    }

    private static void MakeRestoredFoldersWritable(string folder)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.TryPop(out var current))
        {
            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (OperatingSystem.IsWindows())
            {
                if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(current, attributes & ~FileAttributes.ReadOnly);
            }
            else File.SetUnixFileMode(current, File.GetUnixFileMode(current) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var child in new DirectoryInfo(current).EnumerateDirectories())
                if ((child.Attributes & FileAttributes.ReparsePoint) == 0) pending.Push(child.FullName);
        }
    }

    private BackupPreCheckReport CheckRestoreTarget(BackupPreCheckReport report, FileRestoreSelection? files,
        IReadOnlyDictionary<string, string>? inspectionMetadata = null)
    {
        if (!report.CanProceed) return report;
        var items = report.Items.ToList();
        var chosen = files?.Paths is { Count: > 0 } paths ? paths : files?.SourcePaths ?? [];
        if (OperatingSystem.IsWindows() && inspectionMetadata?.TryGetValue("windows-invalid-paths", out var invalid) == true)
        {
            var invalidPaths = invalid.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var relevant = chosen.Count == 0 ? invalidPaths
                : invalidPaths.Where(path => chosen.Any(name => path.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase))).ToArray();
            if (relevant.Length > 0)
            {
                var first = relevant[0];
                items.Add(new("file-system.target-writable", BackupPreCheckStatus.Failed, "file-restore-failed",
                    $"{relevant.Length} files in this backup cannot be restored on Windows (first: {first}). Choose other files to restore.",
                    BackupFailureCause.Unclassified) { FailureDetail = first.Replace(':', '_').Replace('\\', '_') });
                return new(items);
            }
        }
        try
        {
            if (readyRestoreDirectory is not null)
            {
                archives.CheckTargetWritable(readyRestoreDirectory);
                items.Add(new("file-system.target-writable", BackupPreCheckStatus.Passed, "target-writable", "The ready restore folder is writable."));
            }
            else items.Add(new("file-system.target-writable", BackupPreCheckStatus.Failed, RestoreReasonCodes.FileTargetNotWritable,
                "The agent has no ready restore folder; install the agent again.", BackupFailureCause.InvalidConfiguration));
        }
        catch (FileAccessFailureException error)
        {
            var kind = error.Kind;
            var folder = FileErrorClassification.SanitizeRelativePath(error.RelativePath);
            var message = folder is not null ? $"The ready restore folder '{folder}' cannot be written to." : RestoreMessageOf(kind);
            items.Add(new("file-system.target-writable", BackupPreCheckStatus.Failed, RestoreReasonCodeOf(kind), message)
            {
                FailureDetail = folder
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            var (reasonCode, message) = RestorePreCheckFailureOf(error);
            items.Add(new("file-system.target-writable", BackupPreCheckStatus.Failed, reasonCode, message));
        }
        return new(items);
    }

    internal static string ReadyRestoreSubfolder(TimeProvider clock, string jobName)
    {
        var name = new string(jobName.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_').Take(60).ToArray());
        return $"{clock.GetUtcNow():yyyyMMdd-HHmmss}-{name}-{Guid.NewGuid().ToString("N")[..6]}";
    }

    public static bool HasBackupReadCapability()
    {
        if (OperatingSystem.IsWindows()) return WindowsBackupAccess.HasPrivilege();
        try { return HasBackupReadCapability(File.ReadAllText("/proc/self/status")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException) { return false; }
    }

    public static bool HasBackupReadCapability(string procSelfStatus)
    {
        foreach (var line in procSelfStatus.Split('\n'))
        {
            if (!line.StartsWith("CapEff:", StringComparison.Ordinal)) continue;
            return (Convert.ToUInt64(line["CapEff:".Length..].Trim(), 16) & (1UL << 2)) != 0;
        }
        return false;
    }

    private static string DirectParentFolder(string relativePath)
    {
        var slash = relativePath.LastIndexOf('/');
        return slash < 0 ? "" : relativePath[..slash];
    }

    private BackupPreCheckReport CheckSource(DatabaseConnectionSettings connection, DatabaseCredential credential, string reference, bool forRestore = false)
    {
        try
        {
            RequireLocal(connection, credential);
            if (!roots.TryGetValue(reference, out var root) || !Path.IsPathFullyQualified(root.RootDirectory) || !Directory.Exists(root.RootDirectory))
                return Failed("file-source-unavailable", "The configured file source is unavailable.");
            using var entries = Directory.EnumerateFileSystemEntries(root.RootDirectory).GetEnumerator();
            _ = entries.MoveNext();
            return new([new("file-system.source", BackupPreCheckStatus.Passed, "available", "The configured file source is available.")]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (forRestore)
            {
                var (reasonCode, message) = RestorePreCheckFailureOf(error);
                return new([new("file-system.source", BackupPreCheckStatus.Failed, reasonCode, message)]);
            }
            var sourceError = new FileAccessFailureException(FileErrorClassification.Classify(error), null, "The configured file source cannot be accessed.", error);
            var (reason, cause) = FailureOf(sourceError);
            return new([new("file-system.source", BackupPreCheckStatus.Failed, reason, "The configured file source cannot be accessed.", cause)]);
        }
        catch (ArgumentException)
        {
            return Failed("file-source-unavailable", "The configured file source cannot be accessed.");
        }
    }

    private static void RequireLocal(DatabaseConnectionSettings connection, DatabaseCredential credential)
    {
        if (connection.Endpoint.Host != "localhost" || connection.Endpoint.Port is not null || credential is not IntegratedDatabaseCredential)
            throw new ArgumentException("File sources use local agent references without database credentials.");
    }
    private static BackupPreCheckReport Failed(string code, string message) => new([new("file-system.source", BackupPreCheckStatus.Failed, code, message, BackupFailureCause.InvalidConfiguration)]);
    public static (string Reason, BackupFailureCause Cause) FailureOf(Exception error) => error switch
    {
        SnapshotException { Kind: SnapshotFailureKind.AccessDenied } => ("snapshot-access-denied", BackupFailureCause.PermissionDenied),
        SnapshotException { Kind: SnapshotFailureKind.InvalidConfiguration } => ("snapshot-invalid-configuration", BackupFailureCause.InvalidConfiguration),
        SnapshotException => ("snapshot-failed", BackupFailureCause.SnapshotFailed),
        FileAccessFailureException { Kind: FileFailureKind.AccessDenied } => ("file-access-denied", BackupFailureCause.FileAccessDenied),
        FileAccessFailureException { Kind: FileFailureKind.Locked } => ("file-locked", BackupFailureCause.FileLocked),
        FileAccessFailureException { Kind: FileFailureKind.DiskFull } => ("staging-disk-full", BackupFailureCause.StagingDiskFull),
        FileAccessFailureException => ("file-backup-failed", BackupFailureCause.FileBackupFailed),
        ArgumentException or FileNotFoundException or DirectoryNotFoundException or System.IO.InvalidDataException => ("file-backup-failed", BackupFailureCause.InvalidConfiguration),
        OperationCanceledException => ("file-backup-failed", BackupFailureCause.Timeout),
        IOException e when FileErrorClassification.IsDiskFull(e) => ("staging-disk-full", BackupFailureCause.StagingDiskFull),
        _ => ("file-backup-failed", BackupFailureCause.StagingInvalid)
    };

    private static string RestoreReasonCodeOf(FileFailureKind kind) => kind switch
    {
        FileFailureKind.AccessDenied => RestoreReasonCodes.FileTargetNotWritable,
        FileFailureKind.Locked => RestoreReasonCodes.FileLocked,
        FileFailureKind.DiskFull => RestoreReasonCodes.FileDiskFull,
        FileFailureKind.TargetExists => RestoreReasonCodes.FileTargetExists,
        _ => RestoreReasonCodes.FileRestoreFailed
    };

    private static (RestoreFailureKind Kind, string Reason, BackupFailureCause Cause) RestoreFailureOf(Exception error) =>
        error is OperationCanceledException
            ? (RestoreFailureKind.FileRestoreFailed, "timeout", BackupFailureCause.Timeout)
            : (RestoreFailureKind.FileRestoreFailed, RestoreReasonCodeOf(FileErrorClassification.Classify(error)), BackupFailureCause.Unclassified);

    private static string RestoreMessageOf(FileFailureKind kind) => kind switch
    {
        FileFailureKind.AccessDenied => "The restore target folder is not writable.",
        FileFailureKind.Locked => "The restore target is locked by another program.",
        FileFailureKind.DiskFull => "There is not enough free disk space on the restore target.",
        FileFailureKind.TargetExists => "A file already exists at the restore target path.",
        _ => "The restore target could not be verified."
    };

    private static (string ReasonCode, string Message) RestorePreCheckFailureOf(Exception error)
    {
        var kind = FileErrorClassification.Classify(error);
        return (RestoreReasonCodeOf(kind), RestoreMessageOf(kind));
    }

    private static StagingCleanup Cleanup(string? path, bool delete)
    {
        if (path is null || !File.Exists(path)) return StagingCleanup.NotNeeded;
        if (!delete) return new(StagingCleanupStatus.Kept);
        try { File.Delete(path); return new(StagingCleanupStatus.Deleted); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(StagingCleanupStatus.Failed, "staging-delete-failed"); }
    }
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}

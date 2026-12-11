namespace BackupPlatform.BackupProviders.Abstractions.Database;

public sealed record AgentPath
{
    public AgentPath(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Any(char.IsControl))
        {
            throw new ArgumentException("Agent paths must not contain control characters.", nameof(value));
        }

        if (!Path.IsPathFullyQualified(value))
        {
            throw new ArgumentException("Agent paths must be absolute.", nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

public enum StagingMappingKind
{
    SameHost = 1,

    Mapped
}

public sealed record StagingArea
{
    private StagingArea(StagingMappingKind kind, DatabaseServerPath serverDirectory, AgentPath agentDirectory)
    {
        Kind = kind;
        ServerDirectory = serverDirectory;
        AgentDirectory = agentDirectory;
    }

    public StagingMappingKind Kind { get; }

    public DatabaseServerPath ServerDirectory { get; }

    public AgentPath AgentDirectory { get; }

    public static StagingArea SameHost(string directory) =>
        new(StagingMappingKind.SameHost, new DatabaseServerPath(directory), new AgentPath(directory));

    public static StagingArea Mapped(DatabaseServerPath serverDirectory, AgentPath agentDirectory)
    {
        ArgumentNullException.ThrowIfNull(serverDirectory);
        ArgumentNullException.ThrowIfNull(agentDirectory);
        return new(StagingMappingKind.Mapped, serverDirectory, agentDirectory);
    }
}

public sealed record StagingAgentAccess(bool DirectoryExists, bool CanList, bool CanWrite, long? FreeBytes);

public sealed record StagingFileEntry(string Name, long SizeBytes, DateTimeOffset LastWriteUtc);

public enum StagingDeleteOutcome
{
    Deleted = 1,

    NotFound,

    InUse,

    AccessDenied,

    Failed
}

public sealed class AgentStagingDirectory
{
    private readonly string _root;

    public AgentStagingDirectory(AgentPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Path = path;
        _root = System.IO.Path.GetFullPath(path.Value);
    }

    public AgentPath Path { get; }

    public StagingAgentAccess Inspect()
    {
        if (!Directory.Exists(_root))
        {
            return new StagingAgentAccess(false, false, false, null);
        }

        var canList = false;
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(_root).GetEnumerator();
            entries.MoveNext();
            canList = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        var canWrite = false;
        var probe = System.IO.Path.Combine(_root, $".bp-agent-probe-{Guid.NewGuid():N}");
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            canWrite = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            try
            {
                File.Delete(probe);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                canWrite = false;
            }
        }

        long? free = null;
        try
        {
            free = new DriveInfo(_root).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return new StagingAgentAccess(true, canList, canWrite, free);
    }

    public string FilePath(string fileName) => System.IO.Path.Combine(_root, RequireSimpleName(fileName));

    public bool FileExists(string fileName) => File.Exists(FilePath(fileName));

    public long? FileLength(string fileName)
    {
        try
        {
            var info = new FileInfo(FilePath(fileName));
            return info.Exists ? info.Length : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool EntryExists(string name)
    {
        var path = System.IO.Path.Combine(_root, RequireSimpleName(name));
        return File.Exists(path) || Directory.Exists(path);
    }

    public void CreateMarkerFile(string fileName)
    {
        using var stream = new FileStream(FilePath(fileName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.WriteByte(0x42);
    }

    public bool TryDeleteFile(string fileName)
    {
        try
        {
            File.Delete(FilePath(fileName));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool TryDeleteEmptyDirectory(string name)
    {
        try
        {
            var path = System.IO.Path.Combine(_root, RequireSimpleName(name));
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: false);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public IReadOnlyList<StagingFileEntry> ListFiles()
    {
        var files = new List<StagingFileEntry>();
        foreach (var info in new DirectoryInfo(_root).EnumerateFiles())
        {
            if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                continue;
            }

            files.Add(new StagingFileEntry(info.Name, info.Length, new DateTimeOffset(info.LastWriteTimeUtc)));
        }

        return files;
    }

    public StagingDeleteOutcome TryDeleteIdleFile(string name)
    {
        var path = FilePath(name);
        try
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(path);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return StagingDeleteOutcome.NotFound;
            }

            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                return StagingDeleteOutcome.Failed;
            }

            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                }
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return StagingDeleteOutcome.NotFound;
            }
            catch (UnauthorizedAccessException)
            {
                return StagingDeleteOutcome.AccessDenied;
            }
            catch (IOException exception)
            {
                return IsSharingViolation(exception) ? StagingDeleteOutcome.InUse : StagingDeleteOutcome.Failed;
            }

            File.Delete(path);
            return StagingDeleteOutcome.Deleted;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return StagingDeleteOutcome.NotFound;
        }
        catch (UnauthorizedAccessException)
        {
            return StagingDeleteOutcome.AccessDenied;
        }
        catch (IOException exception)
        {
            return IsSharingViolation(exception) ? StagingDeleteOutcome.InUse : StagingDeleteOutcome.Failed;
        }
    }

    private static bool IsSharingViolation(IOException exception) =>
        !OperatingSystem.IsWindows() || (exception.HResult & 0xFFFF) is 32 or 33;

    private static string RequireSimpleName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name is "." or ".."
            || name.Any(char.IsControl)
            || name.IndexOfAny(['/', '\\', ':']) >= 0
            || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("Staging file names are simple names without directory components.", nameof(name));
        }

        return name;
    }
}

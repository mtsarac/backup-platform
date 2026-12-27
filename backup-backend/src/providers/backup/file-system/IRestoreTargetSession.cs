using BackupPlatform.BackupProviders.Abstractions;

namespace BackupPlatform.BackupProviders.FileSystem;

public sealed record RestoreTargetSessionOptions(
    string TargetDirectory,
    string RelativeDirectory,
    string? AgentStagingDirectory,
    IWindowsFilePermissions? WindowsPermissions);

public sealed record RestoreAppliedEntry(
    string RelativePath,
    bool IsDirectory,
    bool IsSymlink,
    string? BackupToken,
    bool Installed);

public interface IRestoreTargetSession : IDisposable
{
    void CheckTarget(string relativePath, bool isDirectory, bool isSymlink, bool overwrite);
    FileStream OpenStageWrite(string relativeTargetPath, out string stagedToken);
    void FinalizeStagedFile(string stagedToken, DateTimeOffset lastWriteTimeUtc, UnixFileMode? unixMode, string? windowsAccessControl);
    void EnsureDirectories(string relativeDirectory, IList<string> createdDirectories);
    void InstallFile(string stagedToken, string relativeTargetPath, bool overwrite, DateTimeOffset lastWriteTimeUtc, UnixFileMode? unixMode, string? windowsAccessControl, out string? backupToken);
    void InstallSymbolicLink(string relativeTargetPath, string linkTarget, bool isDirectory, bool overwrite, out string? backupToken);
    void SetDirectoryMetadata(string relativePath, DateTimeOffset lastWriteTimeUtc, UnixFileMode? unixMode, string? windowsAccessControl);
    void Rollback(IReadOnlyList<RestoreAppliedEntry> applied, IReadOnlyList<string> createdDirectories);
    void CleanupStaging();
}

namespace BackupPlatform.BackupProviders.FileSystem;

public interface IBackupFileReader
{
    Task<T> WithBackupPrivilegeAsync<T>(Func<Task<T>> operation);
    IReadOnlyList<FileSystemInfo> ListDirectory(string directoryPath);
    FileStream OpenForRead(string path, string allowedRoot);
}

public sealed class BclBackupFileReader : IBackupFileReader
{
    public Task<T> WithBackupPrivilegeAsync<T>(Func<Task<T>> operation) => operation();

    public IReadOnlyList<FileSystemInfo> ListDirectory(string directoryPath) =>
        new DirectoryInfo(directoryPath).EnumerateFileSystemInfos().ToArray();

    public FileStream OpenForRead(string path, string allowedRoot) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
}

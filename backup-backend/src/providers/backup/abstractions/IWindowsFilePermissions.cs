namespace BackupPlatform.BackupProviders.Abstractions;

public interface IWindowsFilePermissions
{
    string CaptureAccessControl(string path, bool isDirectory);

    void ValidateAccessControl(string descriptor);

    void ApplyAccessControl(string path, bool isDirectory, string descriptor);

    void CreatePrivateDirectory(string path);
}

public static class BackupPrivilegeScope
{
    private static Func<IntPtr, Func<Task>, Task>? _runAsync;

    public static void Register(Func<IntPtr, Func<Task>, Task> runner) =>
        _runAsync = runner ?? throw new ArgumentNullException(nameof(runner));

    public static async Task<T> RunImpersonatedAsync<T>(IntPtr tokenHandle, Func<Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (_runAsync is null) return await operation().ConfigureAwait(false);
        T? result = default;
        await _runAsync(tokenHandle, async () => { result = await operation().ConfigureAwait(false); }).ConfigureAwait(false);
        return result!;
    }
}

using System.Diagnostics;
using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;

namespace BackupPlatform.UnitTests.Backup;

public sealed class LocalStorageConfinementTests
{
    private sealed class GuardedProvider(string root, Func<Action> beginWriteGuard)
        : FileSystemStorageProvider(StorageProviderId.Local, StorageTopology.AgentDirect, root, beginWriteGuard: beginWriteGuard);

    private static (string Parent, string Root, string Outside) Directories()
    {
        var parent = Path.Combine(Path.GetTempPath(), "confinement-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "allowed");
        var outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        return (parent, root, outside);
    }

    private static async Task<Exception?> WriteAsync(IStorageProvider provider, string key)
    {
        try
        {
            await using var content = new MemoryStream("payload"u8.ToArray());
            await provider.PutAsync(new StorageObjectKey(key), content, new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None);
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    [LinuxFact]
    public async Task A_root_replaced_by_a_symlink_after_approval_is_refused_at_write_time()
    {
        var (parent, root, outside) = Directories();
        try
        {
            var roots = new Dictionary<string, FileSystemRoot> { ["files"] = new FileSystemRoot(root) };
            var approved = FileSourceBrowser.ResolveAllowed(roots, root);
            Assert.NotNull(approved);

            var provider = new GuardedProvider(approved!, () =>
            {
                Directory.Delete(root);
                Directory.CreateSymbolicLink(root, outside);
                return () => { };
            });

            var error = await WriteAsync(provider, "sub/object.bin");

            var storage = Assert.IsType<StorageException>(error);
            Assert.Equal(StorageFailureKind.FolderIsLink, storage.Kind);
            Assert.False(File.Exists(Path.Combine(outside, "sub", "object.bin")));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    [LinuxFact]
    public async Task A_parent_folder_that_can_only_be_traversed_is_opened_for_a_confined_write()
    {
        var (parent, root, _) = Directories();
        try
        {
            var transit = Path.Combine(root, "transit");
            Directory.CreateDirectory(transit);
            File.SetUnixFileMode(transit, UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            var provider = new GuardedProvider(root, () => () => { });

            Assert.Null(await WriteAsync(provider, "transit/sub/object.bin"));
            Assert.True(File.Exists(Path.Combine(transit, "sub", "object.bin")));
        }
        finally
        {
            var transit = Path.Combine(root, "transit");
            if (Directory.Exists(transit))
            {
                File.SetUnixFileMode(transit, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            Directory.Delete(parent, recursive: true);
        }
    }

    [LinuxFact]
    public async Task A_confined_write_on_linux_succeeds_inside_the_root()
    {
        var (parent, root, _) = Directories();
        try
        {
            var provider = new GuardedProvider(root, () => () => { });
            Assert.Null(await WriteAsync(provider, "sub/object.bin"));
            Assert.True(File.Exists(Path.Combine(root, "sub", "object.bin")));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [WindowsFact]
    public async Task A_root_replaced_by_a_junction_after_approval_is_refused_at_write_time()
    {
        var (parent, root, outside) = Directories();
        try
        {
            var approved = FileSourceBrowser.ResolveAllowed(new Dictionary<string, FileSystemRoot> { ["files"] = new FileSystemRoot(root) }, root);
            Assert.NotNull(approved);
            var provider = new GuardedProvider(approved!, () =>
            {
                Directory.Delete(root);
                using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{root}\" \"{outside}\"")
                {
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                })!;
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
                return () => { };
            });

            var error = await WriteAsync(provider, "sub/object.bin");

            var storage = Assert.IsType<StorageException>(error);
            Assert.Equal(StorageFailureKind.FolderIsLink, storage.Kind);
            Assert.False(File.Exists(Path.Combine(outside, "sub", "object.bin")));
        }
        finally
        {
            if (Directory.Exists(root) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(root);
            Directory.Delete(parent, recursive: true);
        }
    }
}

public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Requires Windows reparse points.";
        }
    }
}

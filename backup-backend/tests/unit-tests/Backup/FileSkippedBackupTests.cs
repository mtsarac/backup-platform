using System.IO.Compression;
using System.Net.Sockets;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.FileSystem;
using Xunit;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileSkippedBackupTests
{
    private static string TempDir(string name) => Path.Combine(Path.GetTempPath(), $"bp-skip-{name}-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_file_that_keeps_changing_is_left_out_after_three_tries_without_a_partial_zip_entry()
    {
        var root = TempDir("changing");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "changing.txt"), "0123456789");
        await File.WriteAllTextAsync(Path.Combine(source, "stable.txt"), "good");
        try
        {
            var provider = new FileSystemBackupProvider([], null, (path, _) => path.EndsWith("changing.txt", StringComparison.Ordinal)
                ? new ChangingOnReadStream(path, new[] { int.MaxValue })
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan));
            var (manifest, archivePath) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Equal(["stable.txt"], manifest.Files.Select(entry => entry.RelativePath));
            var skipped = Assert.Single(manifest.Skipped ?? []);
            Assert.Equal("changing.txt", skipped.RelativePath);
            Assert.Equal("Changed", skipped.Reason);
            using var archive = ZipFile.OpenRead(archivePath);
            Assert.Equal(["content/stable.txt", "manifest.json"], archive.Entries.Select(entry => entry.FullName).Order().ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_file_that_stops_changing_after_two_tries_is_backed_up_completely()
    {
        var root = TempDir("settling");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "settling.txt"), "0123456789");
        try
        {
            var remainingChanges = new[] { 2 };
            var provider = new FileSystemBackupProvider([], null, (path, _) => new ChangingOnReadStream(path, remainingChanges));
            var (manifest, archivePath) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Empty(manifest.Skipped ?? []);
            var entry = Assert.Single(manifest.Files);
            Assert.Equal("settling.txt", entry.RelativePath);
            using var archive = ZipFile.OpenRead(archivePath);
            using var content = new StreamReader(archive.GetEntry("content/settling.txt")!.Open());
            Assert.Equal(await File.ReadAllTextAsync(Path.Combine(source, "settling.txt")), await content.ReadToEndAsync());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task An_unreadable_file_and_folder_are_left_out_with_reasons()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var root = TempDir("denied");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var lockedDir = Path.Combine(source, "locked-dir");
        Directory.CreateDirectory(lockedDir);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "secret.txt"), "no");
        await File.WriteAllTextAsync(Path.Combine(lockedDir, "a.txt"), "no");
        await File.WriteAllTextAsync(Path.Combine(source, "ok.txt"), "yes");
        await File.WriteAllTextAsync(Path.Combine(source, "ok2.txt"), "yes");
        await File.WriteAllTextAsync(Path.Combine(source, "ok3.txt"), "yes");
        File.SetUnixFileMode(Path.Combine(source, "secret.txt"), UnixFileMode.None);
        File.SetUnixFileMode(lockedDir, UnixFileMode.None);
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, _) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Equal(["ok.txt", "ok2.txt", "ok3.txt"], manifest.Files.Select(entry => entry.RelativePath).Order().ToArray());
            Assert.Equal([("locked-dir", "FolderAccessDenied"), ("secret.txt", "AccessDenied")],
                (manifest.Skipped ?? []).Select(entry => (entry.RelativePath, entry.Reason)).OrderBy(entry => entry.RelativePath).ToArray());
        }
        finally
        {
            File.SetUnixFileMode(Path.Combine(source, "secret.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(lockedDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Fifos_and_sockets_are_left_out_without_a_warning()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = TempDir("special");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "ok.txt"), "yes");
        var fifo = Path.Combine(source, "pipe");
        using (var start = new System.Diagnostics.Process { StartInfo = new("/usr/bin/mkfifo") { ArgumentList = { fifo } } })
        {
            start.Start();
            start.WaitForExit();
        }
        using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            socket.Bind(new UnixDomainSocketEndPoint(Path.Combine(source, "socket")));
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, _) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Equal(["ok.txt"], manifest.Files.Select(entry => entry.RelativePath));
            Assert.Empty(manifest.Skipped ?? []);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Vanished_and_locked_files_are_left_out_with_their_reasons()
    {
        var root = TempDir("vanished-locked");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "vanish.txt"), "gone");
        await File.WriteAllTextAsync(Path.Combine(source, "locked.txt"), "held");
        await File.WriteAllTextAsync(Path.Combine(source, "ok.txt"), "yes");
        await File.WriteAllTextAsync(Path.Combine(source, "ok2.txt"), "yes");
        try
        {
            var provider = new FileSystemBackupProvider([], null, (path, _) =>
            {
                if (path.EndsWith("vanish.txt", StringComparison.Ordinal))
                {
                    File.Delete(path);
                    return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                }
                if (path.EndsWith("locked.txt", StringComparison.Ordinal) && !OperatingSystem.IsWindows())
                    throw new IOException("locked", 11);
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            });
            var (manifest, _) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Equal(["ok.txt", "ok2.txt"], manifest.Files.Select(entry => entry.RelativePath).Order().ToArray());
            Assert.Equal([("locked.txt", "Locked"), ("vanish.txt", "Vanished")],
                (manifest.Skipped ?? []).Select(entry => (entry.RelativePath, entry.Reason)).OrderBy(entry => entry.RelativePath).ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task A_backup_fails_when_nothing_could_be_read_or_more_files_were_left_out_than_read()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var root = TempDir("fail");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        for (var index = 0; index < 4; index++)
            await File.WriteAllTextAsync(Path.Combine(source, $"f{index}.txt"), "no");
        for (var index = 0; index < 4; index++)
            File.SetUnixFileMode(Path.Combine(source, $"f{index}.txt"), UnixFileMode.None);
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            await Assert.ThrowsAsync<FileAccessFailureException>(() =>
                provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default));

            File.SetUnixFileMode(Path.Combine(source, "f0.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await Assert.ThrowsAnyAsync<IOException>(() =>
                provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default));
        }
        finally
        {
            foreach (var path in Directory.GetFiles(source))
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task At_most_one_source_file_is_open_at_a_time()
    {
        var root = TempDir("single-open");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        for (var index = 0; index < 12; index++)
            await File.WriteAllTextAsync(Path.Combine(source, $"f{index:D2}.txt"), "payload");
        var active = 0;
        var maximum = 0;
        try
        {
            var provider = new FileSystemBackupProvider([], null, (path, _) =>
            {
                var count = Interlocked.Increment(ref active);
                maximum = Math.Max(maximum, count);
                return new TrackedStream(path, () => Interlocked.Decrement(ref active));
            });
            var (manifest, _) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Equal(12, manifest.Files.Count);
            Assert.Equal(1, maximum);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class ChangingOnReadStream(string path, int[] remaining) : FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (remaining[0] > 0 && Position == 0)
            {
                remaining[0]--;
                await base.WriteAsync("X"u8.ToArray(), cancellationToken);
                await FlushAsync(cancellationToken);
                Position = 0;
            }
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class TrackedStream(string path, Action onDispose) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan)
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) onDispose();
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            onDispose();
            await base.DisposeAsync();
        }
    }
}

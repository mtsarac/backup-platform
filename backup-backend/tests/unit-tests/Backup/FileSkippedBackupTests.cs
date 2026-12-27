using System.IO.Compression;
using System.Net.Sockets;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.Contracts.Backups;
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
            var attempts = 0;
            var provider = new FileSystemBackupProvider([], null, (path, _) =>
            {
                if (!path.EndsWith("changing.txt", StringComparison.Ordinal))
                    return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                Interlocked.Increment(ref attempts);
                return new ChangingOnReadStream(path, new[] { int.MaxValue });
            });
            var (manifest, archivePath) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Equal(3, attempts);
            Assert.Equal(["stable.txt"], manifest.Files.Select(entry => entry.RelativePath));
            var skipped = Assert.Single(manifest.Skipped ?? []);
            Assert.Equal("changing.txt", skipped.RelativePath);
            Assert.Equal("Changed", skipped.Reason);
            var verified = await provider.InspectAsync(archivePath, default, true);
            Assert.Equal(manifest.Files.Count, verified.Files.Count);
            using var archive = ZipFile.OpenRead(archivePath);
            Assert.Equal(["content/stable.txt", "manifest.json"], archive.Entries.Select(entry => entry.FullName).Order().ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_staging_folder_removed_before_a_large_file_is_copied_ends_the_run_and_is_not_a_skip()
    {
        var root = TempDir("staging-gone");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllBytesAsync(Path.Combine(source, "large.bin"), new byte[2 * 1024 * 1024]);
        try
        {
            var provider = new FileSystemBackupProvider([], null, (path, _) =>
            {
                Directory.Delete(staging, recursive: true);
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            });
            var error = await Assert.ThrowsAnyAsync<Exception>(() => provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default));
            Assert.Equal("The staging directory is unavailable.", error.Message);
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
    public async Task A_large_file_that_reads_short_is_retried_even_if_its_metadata_does_not_change()
    {
        var root = TempDir("short-read");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllBytesAsync(Path.Combine(source, "large.bin"), new byte[1024 * 1024 + 1]);
        await File.WriteAllTextAsync(Path.Combine(source, "good.txt"), "yes");
        var attempts = 0;
        try
        {
            var provider = new FileSystemBackupProvider([], null, (path, _) =>
            {
                if (Path.GetFileName(path) != "large.bin") return File.OpenRead(path);
                attempts++;
                var input = File.OpenRead(path);
                input.Position = input.Length;
                return input;
            });
            var (manifest, archive) = await provider.CreateBackupAsync(new(source, [], []), staging, null, default);
            Assert.Equal(3, attempts);
            Assert.Equal(new FileSkippedEntry("large.bin", "Changed"), Assert.Single(manifest.Skipped!));
            Assert.Equal("good.txt", Assert.Single((await provider.InspectAsync(archive, default)).Files).RelativePath);
            Assert.Single(Directory.GetFiles(staging), archive);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task A_file_that_exceeds_its_original_length_stops_reading_and_retries()
    {
        var root = TempDir("growth");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "growing.txt"), "x");
        await File.WriteAllTextAsync(Path.Combine(source, "good.txt"), "yes");
        var attempts = 0;
        try
        {
            var provider = new FileSystemBackupProvider([], null, (path, _) =>
            {
                if (Path.GetFileName(path) != "growing.txt") return File.OpenRead(path);
                attempts++;
                return new GrowingStream(path);
            });
            var (manifest, archive) = await provider.CreateBackupAsync(new(source, [], []), staging, null, default);
            Assert.Equal(3, attempts);
            Assert.Equal(new FileSkippedEntry("growing.txt", "Changed"), Assert.Single(manifest.Skipped!));
            Assert.Equal("good.txt", Assert.Single((await provider.InspectAsync(archive, default)).Files).RelativePath);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task Selecting_a_file_and_an_empty_directory_preserves_both_without_including_unselected_files()
    {
        var root = TempDir("selection");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "wanted.txt"), "yes");
        await File.WriteAllTextAsync(Path.Combine(source, "excluded.txt"), "no");
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            var (_, archive) = await provider.CreateBackupAsync(new(source, [], [], SelectedPaths: ["wanted.txt", "empty"]), staging, null, default);
            var verified = await provider.InspectAsync(archive, default);
            Assert.Equal(["empty", "wanted.txt"], verified.Files.Select(file => file.RelativePath).Order());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task A_queued_directory_replaced_by_a_link_is_skipped_even_when_a_child_was_selected()
    {
        var root = TempDir("directory-swap");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var outside = Path.Combine(root, "outside");
        var queued = Path.Combine(source, "queued");
        Directory.CreateDirectory(queued);
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "good.txt"), "yes");
        await File.WriteAllTextAsync(Path.Combine(queued, "data.txt"), "inside");
        await File.WriteAllTextAsync(Path.Combine(outside, "data.txt"), "outside");
        try
        {
            var provider = new FileSystemBackupProvider([], null, (path, _) =>
            {
                if (Path.GetFileName(path) == "good.txt")
                {
                    Directory.Delete(queued, recursive: true);
                    Directory.CreateSymbolicLink(queued, outside);
                }
                return File.OpenRead(path);
            });
            var (manifest, archive) = await provider.CreateBackupAsync(
                new(source, [], [], SelectedPaths: ["good.txt", "queued/data.txt"]), staging, null, default);
            Assert.Equal("queued", Assert.Single(manifest.Skipped!).RelativePath);
            Assert.Equal("good.txt", Assert.Single((await provider.InspectAsync(archive, default)).Files).RelativePath);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task Losing_staging_before_a_large_file_is_not_a_skipped_source_entry()
    {
        var root = TempDir("staging-lost");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var moved = Path.Combine(root, "moved");
        Directory.CreateDirectory(Path.Combine(source, "queued"));
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "good.txt"), "yes");
        await File.WriteAllBytesAsync(Path.Combine(source, "queued/large.bin"), new byte[1024 * 1024 + 1]);
        try
        {
            var provider = new FileSystemBackupProvider([], null, (path, _) =>
            {
                if (Path.GetFileName(path) == "good.txt") Directory.Move(staging, moved);
                return File.OpenRead(path);
            });
            var error = await Assert.ThrowsAsync<IOException>(() =>
                provider.CreateBackupAsync(new(source, [], []), staging, null, default));
            Assert.Equal(BackupFailureCause.StagingInvalid, FileSystemBackupEngine.FailureOf(error).Cause);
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
        var root = Path.Combine(Path.GetTempPath(), "s-" + Guid.NewGuid().ToString("N")[..8]);
        var source = Path.Combine(root, "a");
        var staging = Path.Combine(root, "b");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "ok.txt"), "yes");
        var fifo = Path.Combine(source, "pipe");
        using (var start = new System.Diagnostics.Process { StartInfo = new("/usr/bin/mkfifo") { ArgumentList = { fifo } } })
        {
            start.Start();
            start.WaitForExit();
            Assert.Equal(0, start.ExitCode);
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

    [LinuxFact]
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
                if (path.EndsWith("locked.txt", StringComparison.Ordinal))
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
            var failure = await Assert.ThrowsAsync<FileAccessFailureException>(() =>
                provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default));
            Assert.Contains(failure.RelativePath, new[] { "f0.txt", "f1.txt", "f2.txt", "f3.txt" });

            File.SetUnixFileMode(Path.Combine(source, "f0.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var second = await Assert.ThrowsAsync<FileAccessFailureException>(() =>
                provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default));
            Assert.Contains("AccessDenied", second.Message);
        }
        finally
        {
            foreach (var path in Directory.GetFiles(source))
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_backup_where_every_file_is_locked_fails_with_the_locked_kind()
    {
        var root = TempDir("all-locked");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "held");
        await File.WriteAllTextAsync(Path.Combine(source, "b.txt"), "held");
        try
        {
            var provider = new FileSystemBackupProvider([], null, (_, _) => throw new IOException("locked", 11));
            var failure = await Assert.ThrowsAsync<FileAccessFailureException>(() =>
                provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default));
            Assert.Equal(FileFailureKind.Locked, failure.Kind);
        }
        finally { Directory.Delete(root, recursive: true); }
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
    [LinuxFact]
    public async Task A_folder_with_two_locked_and_one_readable_file_fails_instead_of_reporting_success()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = TempDir("threshold-sub");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "sub/ok.txt"), "ok");
        await File.WriteAllTextAsync(Path.Combine(source, "sub/lock1.txt"), "lock");
        await File.WriteAllTextAsync(Path.Combine(source, "sub/lock2.txt"), "lock");
        File.SetUnixFileMode(Path.Combine(source, "sub/lock1.txt"), UnixFileMode.None);
        File.SetUnixFileMode(Path.Combine(source, "sub/lock2.txt"), UnixFileMode.None);
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            var failure = await Assert.ThrowsAsync<FileAccessFailureException>(() =>
                provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default));
            Assert.Contains("AccessDenied", failure.Message);
        }
        finally
        {
            foreach (var path in Directory.GetFiles(Path.Combine(source, "sub")))
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_empty_folder_backs_up_successfully_with_no_files()
    {
        var root = TempDir("empty");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, _) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Empty(manifest.Files);
            Assert.Empty(manifest.Skipped ?? []);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task External_symbolic_links_are_left_out_with_a_reason_when_preserved()
    {
        var root = TempDir("ext-link");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var outside = Path.Combine(root, "outside.txt");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(outside, "outside");
        await File.WriteAllTextAsync(Path.Combine(source, "ok.txt"), "ok");
        File.CreateSymbolicLink(Path.Combine(source, "escape.txt"), outside);
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, _) = await provider.CreateBackupAsync(
                new FileSystemBackupSource(source, ["**"], [], SymlinkPolicy: FileSymlinkPolicy.Preserve), staging, null, default);
            Assert.Equal(["ok.txt"], manifest.Files.Select(entry => entry.RelativePath).ToArray());
            Assert.Equal([("escape.txt", "Other")], (manifest.Skipped ?? []).Select(entry => (entry.RelativePath, entry.Reason)).ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }
    [LinuxFact]
    public async Task Linux_files_with_colon_or_backslash_are_backed_up_and_restored()
    {
        var root = TempDir("special-names");
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(source, "12:30.log"), "time");
        await File.WriteAllTextAsync(Path.Combine(source, "a\\b.txt"), "slash");
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, archive) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            Assert.Equal(["12:30.log", "a\\b.txt"], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => entry.RelativePath).Order().ToArray());
            Assert.Empty(manifest.Skipped ?? []);
            await provider.RestoreAsync(archive, target, false, null, null, default);
            Assert.Equal("time", await File.ReadAllTextAsync(Path.Combine(target, "12:30.log")));
            Assert.Equal("slash", await File.ReadAllTextAsync(Path.Combine(target, "a\\b.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task DatabaseBackupExecution_and_BackupTaskResultMapper_carry_skipped_files_through_pause_and_resume()
    {
        using var harness = new PipelineHarness();
        var attemptId = Guid.NewGuid();
        var skipped = new SkippedFilesReport(3,
        [
            new("private/key.pem", "AccessDenied"),
            new("docs/lock.bin", "Locked")
        ]);
        harness.Provider.Execute = (request, progress, _) => Task.FromResult(
            harness.Provider.WriteBackup(request, progress) with { SkippedFiles = skipped });
        using var pause = new CancellationTokenSource();
        pause.Cancel();

        var paused = await harness.RunAsync(harness.Request() with { AttemptId = attemptId, PauseToken = pause.Token });
        Assert.Equal(DatabaseBackupStatus.Paused, paused.Status);
        var resumed = await harness.RunAsync(harness.Request() with { AttemptId = attemptId, ResumeTransfer = true });
        Assert.Equal(DatabaseBackupStatus.Succeeded, resumed.Status);
        Assert.Equal(3, resumed.SkippedFiles?.Count);
        Assert.Equal([("private/key.pem", "AccessDenied"), ("docs/lock.bin", "Locked")],
            resumed.SkippedFiles!.Items.Select(item => (item.Path, item.Reason)).ToArray());

        var task = new BackupTaskSnapshot
        {
            RunId = Guid.NewGuid(), JobId = Guid.NewGuid(), TenantId = Guid.NewGuid(), AttemptId = attemptId,
            AttemptNumber = 1, LeaseToken = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2),
            Configuration = new BackupExecutionConfiguration { Engine = "file-system", Database = "files" }
        };
        var mapped = BackupTaskResultMapper.Map(task, resumed);
        Assert.Equal(3, mapped.SkippedFiles?.Count);
        Assert.Equal([("private/key.pem", "AccessDenied"), ("docs/lock.bin", "Locked")],
            mapped.SkippedFiles!.Items.Select(item => (item.Path, item.Reason)).ToArray());
    }

    private sealed class GrowingStream(string path) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
    {
        private bool read;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Assert.False(read, "The attempt must stop as soon as more bytes than expected are read.");
            read = true;
            buffer.Span[..2].Fill((byte)'x');
            return ValueTask.FromResult(2);
        }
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

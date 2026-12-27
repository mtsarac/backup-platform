using BackupPlatform.BackupProviders.Abstractions.Database;
using System.Diagnostics;
using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileSourcePolicyTests
{
    private static void SetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }

    private static UnixFileMode GetMode(string path) =>
        OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(path);

    [LinuxFact]
    public void Policy_refuses_excluded_paths_links_and_non_regular_files()
    {
        var root = Directory.CreateTempSubdirectory("bp-policy-").FullName;
        var excluded = Path.Combine(root, "blocked");
        var outside = Path.Combine(root, "outside.txt");
        Directory.CreateDirectory(excluded);
        File.WriteAllText(Path.Combine(excluded, "secret.txt"), "secret");
        File.WriteAllText(outside, "outside");
        var link = Path.Combine(root, "link.txt");
        File.CreateSymbolicLink(link, outside);
        var fifo = Path.Combine(root, "pipe");
        var created = System.Diagnostics.Process.Start("mkfifo", fifo);
        created?.WaitForExit();
        var policy = new FileSourcePolicy([excluded]);
        try
        {
            Assert.False(policy.IsAllowed(Path.Combine(excluded, "secret.txt")));
            Assert.Throws<UnauthorizedAccessException>(() => policy.OpenRead(Path.Combine(excluded, "secret.txt")));
            Assert.Throws<UnauthorizedAccessException>(() => policy.OpenRead(link));
            Assert.Throws<NonRegularFileException>(() => policy.OpenRead(fifo));
            var (stream, stat) = policy.OpenRead(outside);
            using (stream)
            {
                Assert.Equal(7, stat.SizeBytes);
                Assert.Equal("outside", new StreamReader(stream).ReadToEnd());
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Backup_and_estimate_skip_excluded_source_folders()
    {
        var root = Directory.CreateTempSubdirectory("bp-policy-backup-").FullName;
        var excluded = Path.Combine(root, "excluded");
        Directory.CreateDirectory(excluded);
        File.WriteAllText(Path.Combine(excluded, "secret.txt"), "do not copy");
        File.WriteAllText(Path.Combine(root, "allowed.txt"), "copy me");
        var staging = Directory.CreateTempSubdirectory("bp-policy-staging-").FullName;
        var provider = new FileSystemBackupProvider([], null);
        try
        {
            Assert.Equal(7, provider.EstimateSize(root, new FileBackupSelection([], [], [], "Skip"), default, [excluded]));
            var (manifest, archive) = await provider.CreateBackupAsync(
                new FileSystemBackupSource(root, ["**"], [], ExcludedPaths: [excluded]), staging, null, default);
            Assert.Equal(["allowed.txt"], manifest.Files.Select(entry => entry.RelativePath).ToArray());
            File.Delete(archive);
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(staging, true);
        }
    }

    [LinuxFact]
    public void Forbidden_targets_cover_all_agent_instances_but_allow_ready_folders()
    {
        Assert.True(FileBrowseDefaults.IsForbiddenTarget("/etc/backup-platform-agent/mtls-pfx.pass"));
        Assert.True(FileBrowseDefaults.IsForbiddenTarget("/etc/backup-platform-agent-b/appsettings.json"));
        Assert.True(FileBrowseDefaults.IsForbiddenTarget("/opt/backup-platform-agent/supervisor"));
        Assert.True(FileBrowseDefaults.IsForbiddenTarget("/var/lib/backup-platform-agent/identity"));
        Assert.False(FileBrowseDefaults.IsForbiddenTarget("/var/lib/backup-platform-agent/restored"));
        Assert.True(FileBrowseDefaults.IsForbiddenTarget("/var/lib/backup-platform-agent/storage"));
        Assert.False(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbiddenDiskTarget("/var/lib/backup-platform-agent/storage"));
        Assert.True(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbiddenDiskTarget("/var/lib/backup-platform-agent/restored"));
        Assert.False(FileBrowseDefaults.IsForbiddenTarget("/var/lib/backup-platform-agent-b/restored"));
        Assert.False(FileBrowseDefaults.IsForbiddenTarget("/home/user/backups"));
    }

    [LinuxFact]
    public void Can_write_directory_reflects_effective_write_right()
    {
        var root = Directory.CreateTempSubdirectory("bp-canwrite-").FullName;
        var policy = new FileSourcePolicy(null);
        try
        {
            Assert.True(policy.CanWriteDirectory(root));
            if (!OperatingSystem.IsWindows()) SetMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.False(policy.CanWriteDirectory(root));
        }
        finally
        {
            if (!OperatingSystem.IsWindows()) SetMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, true);
        }
    }

    [LinuxFact]
    public async Task Backup_and_restore_preserve_unix_modes_and_stat_reports_mtime()
    {
        var root = Directory.CreateTempSubdirectory("bp-modes-src-").FullName;
        var staging = Directory.CreateTempSubdirectory("bp-modes-stage-").FullName;
        var target = Directory.CreateTempSubdirectory("bp-modes-target-").FullName;
        var policy = new FileSourcePolicy(null);
        var modes = new Dictionary<string, UnixFileMode>
        {
            ["m600"] = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            ["m644"] = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            ["m755"] = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
            ["m640"] = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead
        };
        var provider = new FileSystemBackupProvider([], null);
        try
        {
            foreach (var (name, mode) in modes)
            {
                var path = Path.Combine(root, name);
                File.WriteAllText(path, name);
                SetMode(path, mode);
                var (stream, stat) = policy.OpenRead(path);
                using (stream)
                {
                    Assert.Equal(mode, stat.UnixMode);
                    Assert.InRange(stat.LastWriteTimeUtc, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
                }
            }
            var (manifest, archive) = await provider.CreateBackupAsync(new FileSystemBackupSource(root, ["**"], []), staging, null, default);
            foreach (var entry in manifest.Files)
                Assert.Equal(modes[entry.RelativePath], entry.UnixMode);
            await provider.RestoreAsync(archive, target, false, null, null, default);
            foreach (var (name, mode) in modes)
                Assert.Equal(mode, GetMode(Path.Combine(target, name)));
            File.Delete(archive);
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(staging, true);
            Directory.Delete(target, true);
        }
    }

    [LinuxFact]
    public void A_file_swapped_for_a_link_during_open_is_never_followed()
    {
        var root = Directory.CreateTempSubdirectory("bp-swap-").FullName;
        var outside = Path.Combine(root, "outside.txt");
        var target = Path.Combine(root, "inside.txt");
        var link = Path.Combine(root, "swap.txt");
        File.WriteAllText(outside, "outside-secret");
        File.WriteAllText(target, "inside");
        File.CreateSymbolicLink(link, outside);
        var policy = new FileSourcePolicy(null);
        var running = true;
        var swapper = Task.Run(() =>
        {
            while (running)
            {
                try
                {
                    if (File.Exists(target)) File.Move(target, root + "/held.txt", overwrite: true);
                    if (!File.Exists(target)) File.CreateSymbolicLink(target, outside);
                    if (File.Exists(link)) File.Delete(link);
                    File.CreateSymbolicLink(link, outside);
                    if (File.Exists(root + "/held.txt")) File.Move(root + "/held.txt", target, overwrite: true);
                    if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0) File.Delete(target);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        });
        try
        {
            for (var index = 0; index < 200; index++)
            {
                try
                {
                    var (stream, _) = policy.OpenRead(target);
                    using (stream) Assert.NotEqual("outside-secret", new StreamReader(stream).ReadToEnd());
                }
                catch (Exception error) when (error is UnauthorizedAccessException or FileNotFoundException or IOException) { }
            }
        }
        finally { running = false; swapper.Wait(TimeSpan.FromSeconds(5)); Directory.Delete(root, true); }
    }

    [LinuxFact]
    public void Can_write_directory_does_not_change_folder_mtime_and_allows_a_private_parent()
    {
        var root = Directory.CreateTempSubdirectory("bp-mtime-").FullName;
        var parent = Path.Combine(root, "private");
        var child = Path.Combine(parent, "data");
        Directory.CreateDirectory(child);
        SetMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        SetMode(child, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var before = Directory.GetLastWriteTimeUtc(child);
        try
        {
            var policy = new FileSourcePolicy(null);
            Assert.True(policy.CanWriteDirectory(child));
            Assert.Equal(before, Directory.GetLastWriteTimeUtc(child));
        }
        finally
        {
            SetMode(child, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            SetMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, true);
        }
    }

    [LinuxFact]
    public void Wildcard_exclusions_are_kept_when_their_parent_does_not_exist()
    {
        var parent = "/bp-no-such-parent-" + Guid.NewGuid().ToString("N");
        var policy = new FileSourcePolicy([parent + "/agent*"]);
        Assert.False(policy.IsAllowed(parent + "/agent-b/identity"));
        Assert.True(policy.IsAllowed("/etc/hostname"));
    }

    [LinuxFact]
    public void Unreadable_excluded_path_fails_closed()
    {
        var root = Directory.CreateTempSubdirectory("bp-failclosed-").FullName;
        var denied = Path.Combine(root, "denied");
        Directory.CreateDirectory(denied);
        SetMode(denied, UnixFileMode.None);
        try
        {
            var policy = new FileSourcePolicy([denied]);
            Assert.False(policy.IsAllowed("/etc/hostname"));
            Assert.Throws<UnauthorizedAccessException>(() => policy.OpenRead("/etc/hostname"));
        }
        finally
        {
            SetMode(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, true);
        }
    }

    [LinuxFact]
    public async Task Special_files_in_a_source_are_skipped_instead_of_failing_the_backup()
    {
        var root = Directory.CreateTempSubdirectory("bp-special-").FullName;
        var staging = Directory.CreateTempSubdirectory("bp-special-stage-").FullName;
        var fifo = Path.Combine(root, "pipe");
        Process.Start("mkfifo", fifo)?.WaitForExit();
        File.WriteAllText(Path.Combine(root, "normal.txt"), "data");
        var provider = new FileSystemBackupProvider([], null);
        try
        {
            var (manifest, archive) = await provider.CreateBackupAsync(new FileSystemBackupSource(root, ["**"], []), staging, null, default);
            Assert.Equal(["normal.txt"], manifest.Files.Select(entry => entry.RelativePath).ToArray());
            File.Delete(archive);
        }
        finally { Directory.Delete(root, true); Directory.Delete(staging, true); }
    }

    [LinuxFact]
    public async Task Unix_socket_is_skipped_without_error()
    {
        var root = Directory.CreateTempSubdirectory("bp-sock-").FullName;
        var staging = Directory.CreateTempSubdirectory("bp-sock-stage-").FullName;
        var socketPath = Path.Combine(root, "daemon.sock");
        File.WriteAllText(Path.Combine(root, "normal.txt"), "data");
        using var socket = new System.Net.Sockets.Socket(
            System.Net.Sockets.AddressFamily.Unix,
            System.Net.Sockets.SocketType.Stream,
            System.Net.Sockets.ProtocolType.Unspecified);
        socket.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
        var policy = new FileSourcePolicy(null);
        var provider = new FileSystemBackupProvider([], null);
        try
        {
            Assert.Throws<NonRegularFileException>(() => policy.OpenRead(socketPath));
            Assert.Equal(4, provider.EstimateSize(root, new FileBackupSelection([], [], [], "Skip"), default));
            var (manifest, archive) = await provider.CreateBackupAsync(new FileSystemBackupSource(root, ["**"], []), staging, null, default);
            Assert.Equal(["normal.txt"], manifest.Files.Select(entry => entry.RelativePath).ToArray());
            File.Delete(archive);
        }
        finally { Directory.Delete(root, true); Directory.Delete(staging, true); }
    }

    [LinuxFact]
    public async Task Open_read_uses_shared_lock_allowing_concurrent_readers()
    {
        var root = Directory.CreateTempSubdirectory("bp-flock-").FullName;
        var file = Path.Combine(root, "shared.txt");
        File.WriteAllText(file, "shared-data");
        var policy = new FileSourcePolicy(null);
        try
        {
            var (s1, _) = policy.OpenRead(file);
            using (s1)
            {
                var (s2, _) = policy.OpenRead(file);
                using (s2)
                {
                    Assert.Equal("shared-data", new StreamReader(s2).ReadToEnd());
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [LinuxFact]
    public async Task Unreadable_excluded_folder_fails_backup_and_estimate_instead_of_returning_zero()
    {
        if (Environment.UserName == "root") return;
        var root = Directory.CreateTempSubdirectory("bp-failclosed-backup-").FullName;
        var staging = Directory.CreateTempSubdirectory("bp-failclosed-stage-").FullName;
        var denied = Path.Combine(root, "denied");
        Directory.CreateDirectory(denied);
        File.WriteAllText(Path.Combine(root, "important.txt"), "keep-me");
        SetMode(denied, UnixFileMode.None);
        var provider = new FileSystemBackupProvider([], null);
        try
        {
            Assert.ThrowsAny<Exception>(() => provider.EstimateSize(root, new FileBackupSelection([], [], [], "Skip"), default, [denied]));
            await Assert.ThrowsAnyAsync<Exception>(() => provider.CreateBackupAsync(
                new FileSystemBackupSource(root, ["**"], [], ExcludedPaths: [denied]), staging, null, default));
        }
        finally
        {
            SetMode(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, true);
            Directory.Delete(staging, true);
        }
    }

    [LinuxFact]
    public async Task Symlink_pointing_into_excluded_folder_is_judged_by_its_own_place()
    {
        var root = Directory.CreateTempSubdirectory("bp-link-place-").FullName;
        var staging = Directory.CreateTempSubdirectory("bp-link-stage-").FullName;
        var skipme = Path.Combine(root, "skipme");
        Directory.CreateDirectory(skipme);
        File.WriteAllText(Path.Combine(skipme, "inner"), "secret");
        File.WriteAllText(Path.Combine(root, "keep.txt"), "ok");
        File.CreateSymbolicLink(Path.Combine(root, "into-excluded"), "skipme/inner");
        File.CreateSymbolicLink(Path.Combine(skipme, "out-link"), "../keep.txt");
        var policy = new FileSourcePolicy([skipme]);
        var provider = new FileSystemBackupProvider([], null);
        try
        {
            Assert.True(policy.IsAllowed(Path.Combine(root, "into-excluded")));
            Assert.False(policy.IsAllowed(Path.Combine(skipme, "out-link")));
            var (manifest, archive) = await provider.CreateBackupAsync(
                new FileSystemBackupSource(root, ["**"], [], FileSymlinkPolicy.Preserve, ExcludedPaths: [skipme]), staging, null, default);
            Assert.Contains(manifest.Files, e => e.RelativePath == "into-excluded" && e.IsSymlink);
            Assert.DoesNotContain(manifest.Files, e => e.RelativePath.StartsWith("skipme", StringComparison.Ordinal));
            File.Delete(archive);
        }
        finally { Directory.Delete(root, true); Directory.Delete(staging, true); }
    }

    [LinuxFact]
    public void Symlink_to_agent_folder_is_refused_as_forbidden_target_and_disk_policy_separates_storage_and_restore()
    {
        var root = Directory.CreateTempSubdirectory("bp-agent-link-").FullName;
        var link = Path.Combine(root, "to-agent");
        File.CreateSymbolicLink(link, "/opt/backup-platform-agent/supervisor");
        try
        {
            Assert.True(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbiddenTarget(link));
            var policy = new FileSourcePolicy(FileBrowseDefaults.LinuxExcluded());
            Assert.True(policy.CanUseAsOwnDisk("/var/lib/backup-platform-agent/storage", "/var/lib/backup-platform-agent/storage"));
            Assert.False(policy.CanUseAsOwnDisk("/var/lib/backup-platform-agent/restored", "/var/lib/backup-platform-agent/storage"));
            Assert.True(policy.CanRestoreTo("/var/lib/backup-platform-agent/restored"));
            Assert.False(policy.CanRestoreTo("/var/lib/backup-platform-agent/storage"));
            Assert.False(policy.CanRestoreTo(link));
        }
        finally { Directory.Delete(root, true); }
    }
}

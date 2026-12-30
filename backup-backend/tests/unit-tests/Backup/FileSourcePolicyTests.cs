using System.Diagnostics;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileSourcePolicyTests
{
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
            Assert.Equal(7, provider.EstimateStaging(root, new FileBackupSelection([], [], [], "Skip"), default, [excluded]).TotalBytes);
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
    public void Forbidden_folders_cover_all_agent_instances_but_allow_the_ready_storage_folder()
    {
        Assert.True(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbidden("/etc/backup-platform-agent/mtls-pfx.pass"));
        Assert.True(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbidden("/etc/backup-platform-agent-b/appsettings.json"));
        Assert.True(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbidden("/opt/backup-platform-agent/supervisor"));
        Assert.True(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbidden("/var/lib/backup-platform-agent/identity"));
        Assert.True(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbidden("/var/lib/backup-platform-agent/restored"));
        Assert.False(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbidden("/var/lib/backup-platform-agent/storage"));
        Assert.False(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbidden("/home/user/backups"));
    }

    [LinuxFact]
    public async Task Backup_from_root_slash_includes_a_selected_folder_several_levels_deep()
    {
        var folder = Directory.CreateTempSubdirectory("bp-root-deep-").FullName;
        var nested = Path.Combine(folder, "client", "documents");
        Directory.CreateDirectory(nested);
        var staging = Directory.CreateTempSubdirectory("bp-root-deep-stage-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(nested, "a.txt"), "a");
            var relative = Path.GetRelativePath("/", nested);
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, archive) = await provider.CreateBackupAsync(
                new FileSystemBackupSource("/", ["**"], [], SelectedPaths: [relative]), staging, null, default);
            Assert.Equal(["a.txt"], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => Path.GetFileName(entry.RelativePath)).ToArray());
            Assert.Empty(manifest.Skipped ?? []);
            File.Delete(archive);
        }
        finally { Directory.Delete(folder, true); Directory.Delete(staging, true); }
    }

    [LinuxFact]
    public async Task Backup_from_root_slash_without_exclusions_includes_selected_files()
    {
        var folder = Directory.CreateTempSubdirectory("bp-root-slash-").FullName;
        var staging = Directory.CreateTempSubdirectory("bp-root-slash-stage-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "a");
            await File.WriteAllTextAsync(Path.Combine(folder, "b.txt"), "b");
            var relative = Path.GetRelativePath("/", folder);
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, archive) = await provider.CreateBackupAsync(
                new FileSystemBackupSource("/", ["**"], [], SelectedPaths: [relative]), staging, null, default);
            Assert.Equal(["a.txt", "b.txt"], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => Path.GetFileName(entry.RelativePath)).Order().ToArray());
            Assert.Empty(manifest.Skipped ?? []);
            File.Delete(archive);
        }
        finally { Directory.Delete(folder, true); Directory.Delete(staging, true); }
    }

    [LinuxFact]
    public async Task Backup_from_root_slash_with_default_exclusions_reads_an_allowed_file()
    {
        const string candidate = "/etc/hostname";
        try { using var probe = File.OpenRead(candidate); }
        catch (UnauthorizedAccessException) { return; }
        var staging = Directory.CreateTempSubdirectory("bp-root-default-stage-").FullName;
        try
        {
            var relative = Path.GetRelativePath("/", candidate);
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, archive) = await provider.CreateBackupAsync(
                new FileSystemBackupSource("/", ["**"], [], SelectedPaths: [relative], ExcludedPaths: FileBrowseDefaults.LinuxExcluded()), staging, null, default);
            Assert.Equal([relative], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => entry.RelativePath).ToArray());
            Assert.Empty(manifest.Skipped ?? []);
            File.Delete(archive);
        }
        finally { Directory.Delete(staging, true); }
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
    public void Wildcard_exclusions_follow_a_linked_parent_folder()
    {
        var root = Directory.CreateTempSubdirectory("bp-linked-prefix-").FullName;
        var real = Path.Combine(root, "real-var-lib");
        var link = Path.Combine(root, "var-lib");
        Directory.CreateDirectory(Path.Combine(real, "backup-platform-agent", "identity"));
        Directory.CreateSymbolicLink(link, real);
        try
        {
            var policy = new FileSourcePolicy([Path.Combine(link, "backup-platform-agent*")]);
            var file = FileSourceBrowser.RealPath(Path.Combine(link, "backup-platform-agent", "identity", "agent-identity.json"));
            Assert.False(policy.IsAllowed(file));
            Assert.Equal(Path.Combine(real, "backup-platform-agent"),
                BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.ResolvePrefix(Path.Combine(link, "backup-platform-agent")));
        }
        finally { Directory.Delete(root, true); }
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
        var provider = new FileSystemBackupProvider([], null);
        try
        {
            Assert.Equal(4, provider.EstimateStaging(root, new FileBackupSelection([], [], [], "Skip"), default).TotalBytes);
            var (manifest, archive) = await provider.CreateBackupAsync(new FileSystemBackupSource(root, ["**"], []), staging, null, default);
            Assert.Equal(["normal.txt"], manifest.Files.Select(entry => entry.RelativePath).ToArray());
            File.Delete(archive);
        }
        finally { Directory.Delete(root, true); Directory.Delete(staging, true); }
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
    public void Opening_a_source_refuses_a_link_outside_the_root_or_into_an_excluded_folder()
    {
        var temp = Directory.CreateTempSubdirectory("bp-fd-link-").FullName;
        var root = Path.Combine(temp, "root");
        var excluded = Path.Combine(root, "excluded");
        var outside = Path.Combine(temp, "outside.txt");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(excluded);
        File.WriteAllText(Path.Combine(root, "good.txt"), "inside");
        File.WriteAllText(Path.Combine(excluded, "secret.txt"), "secret");
        File.WriteAllText(outside, "outside");
        File.CreateSymbolicLink(Path.Combine(root, "escape.txt"), outside);
        File.CreateSymbolicLink(Path.Combine(root, "into-excluded.txt"), Path.Combine("excluded", "secret.txt"));
        var policy = new FileSourcePolicy([excluded]);
        try
        {
            using (var stream = FileSystemBackupProvider.OpenConfinedSource(Path.Combine(root, "good.txt"), root, policy))
                Assert.Equal("inside", new StreamReader(stream).ReadToEnd());
            Assert.Throws<UnauthorizedAccessException>(() => FileSystemBackupProvider.OpenConfinedSource(Path.Combine(root, "escape.txt"), root, policy));
            Assert.Throws<UnauthorizedAccessException>(() => FileSystemBackupProvider.OpenConfinedSource(Path.Combine(root, "into-excluded.txt"), root, policy));
        }
        finally { Directory.Delete(temp, true); }
    }

    [LinuxFact]
    public void Symlink_to_agent_folder_is_refused_as_forbidden_disk_and_ready_storage_is_allowed()
    {
        var root = Directory.CreateTempSubdirectory("bp-agent-link-").FullName;
        var link = Path.Combine(root, "to-agent");
        File.CreateSymbolicLink(link, "/opt/backup-platform-agent/supervisor");
        try
        {
            Assert.True(BackupPlatform.StorageProviders.Abstractions.FileSystem.AgentFolderPolicy.IsForbidden(link));
            var policy = new FileSourcePolicy(FileBrowseDefaults.LinuxExcluded());
            Assert.True(policy.CanUseAsOwnDisk("/var/lib/backup-platform-agent/storage", "/var/lib/backup-platform-agent/storage"));
            Assert.False(policy.CanUseAsOwnDisk("/var/lib/backup-platform-agent/restored", "/var/lib/backup-platform-agent/storage"));
        }
        finally { Directory.Delete(root, true); }
    }
}

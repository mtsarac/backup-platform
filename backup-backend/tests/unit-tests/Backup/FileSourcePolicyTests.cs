using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileSourcePolicyTests
{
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
            Assert.Throws<UnauthorizedAccessException>(() => policy.OpenRead(fifo));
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
        Assert.False(FileBrowseDefaults.IsForbiddenTarget("/var/lib/backup-platform-agent/storage"));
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
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.False(policy.CanWriteDirectory(root));
        }
        finally
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, true);
        }
    }
}

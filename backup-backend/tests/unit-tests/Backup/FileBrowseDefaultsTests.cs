using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileBrowseDefaultsTests
{
    [LinuxFact]
    public void Whole_computer_default_is_the_filesystem_root_with_system_paths_excluded()
    {
        var roots = FileBrowseDefaults.WholeComputer();
        var root = Assert.Single(roots);
        Assert.Equal("/", root.Value.RootDirectory);
        Assert.Contains("/proc", root.Value.ExcludedPaths!);
        Assert.DoesNotContain("/etc", root.Value.ExcludedPaths!);
        Assert.DoesNotContain("/root", root.Value.ExcludedPaths!);
        Assert.Contains("/etc/backup-platform-agent*", root.Value.ExcludedPaths!);
        Assert.Contains("/opt/backup-platform-agent*", root.Value.ExcludedPaths!);
        Assert.Contains("/var/lib/backup-platform-agent*", root.Value.ExcludedPaths!);
    }
    [Fact]
    public void Active_swap_files_are_left_out()
    {
        var excluded = FileBrowseDefaults.LinuxExcluded("Filename\tType\tSize\tUsed\tPriority\n/swap.img file 1048572 0 -2\n/swapfile file 2097152 0 -3\n");
        Assert.Contains("/swap.img", excluded);
        Assert.Contains("/swapfile", excluded);
    }

    [Fact]
    public void Configured_disk_folder_is_excluded_from_file_sources_and_accepted_as_own_disk()
    {
        var root = Directory.CreateTempSubdirectory("bp-disk-folder-").FullName;
        var disk = Path.Combine(root, "disk", "backup-platform");
        Directory.CreateDirectory(disk);
        var previous = Environment.GetEnvironmentVariable("Agent__Backup__DiskFolder");
        try
        {
            Environment.SetEnvironmentVariable("Agent__Backup__DiskFolder", disk);
            Assert.Contains(disk, FileBrowseDefaults.LinuxExcluded());
            var narrowed = new Dictionary<string, FileSystemRoot> { ["computer-0"] = new(root, ExcludedPaths: FileBrowseDefaults.LinuxExcluded()) };
            Assert.Equal(disk, FileSourceBrowser.ResolveAllowedDiskPath(narrowed, disk, null, disk));
        }
        finally
        {
            Environment.SetEnvironmentVariable("Agent__Backup__DiskFolder", previous);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Explicit_file_sources_merge_platform_exclusions()
    {
        var configured = new Dictionary<string, FileSystemRoot> { ["documents"] = new("/srv/documents", ExcludedPaths: ["/srv/documents/private"]) };
        var roots = FileBrowseDefaults.Resolve(configured, ["/srv/other"], out var problems);
        var root = Assert.Single(roots);
        Assert.Equal("/srv/documents", root.Value.RootDirectory);
        Assert.Contains("/srv/documents/private", root.Value.ExcludedPaths!);

        Assert.Empty(problems);
    }

    [Fact]
    public void Installer_roots_narrow_the_default_and_skip_invalid_entries()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bp-browse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var roots = FileBrowseDefaults.Resolve(new Dictionary<string, FileSystemRoot>(), ["relative", directory, "/missing-" + Guid.NewGuid().ToString("N")], out var problems);
            var root = Assert.Single(roots);
            Assert.Equal(directory, root.Value.RootDirectory);
            Assert.Equal(2, problems.Count);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Installer_roots_with_nothing_valid_leave_no_browse_root()
    {
        var roots = FileBrowseDefaults.Resolve(new Dictionary<string, FileSystemRoot>(), ["relative"], out var problems);
        Assert.Empty(roots);
        Assert.Single(problems);
    }
}

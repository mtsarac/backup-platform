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
    public void Explicit_file_sources_merge_platform_exclusions()
    {
        var configured = new Dictionary<string, FileSystemRoot> { ["documents"] = new("/srv/documents", ExcludedPaths: ["/srv/documents/private"]) };
        var roots = FileBrowseDefaults.Resolve(configured, ["/srv/other"], out var problems);
        var root = Assert.Single(roots);
        Assert.Equal("/srv/documents", root.Value.RootDirectory);
        Assert.Contains("/srv/documents/private", root.Value.ExcludedPaths!);
        foreach (var exclusion in FileBrowseDefaults.ExcludedFor(OperatingSystem.IsWindows()))
            Assert.Contains(exclusion, root.Value.ExcludedPaths!);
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

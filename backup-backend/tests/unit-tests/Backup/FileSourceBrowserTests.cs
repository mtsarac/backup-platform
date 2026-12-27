using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.Contracts.Files;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileSourceBrowserTests
{
    private static string NewRoot(out string outside)
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-browser-" + Guid.NewGuid().ToString("N"));
        outside = Path.Combine(Path.GetTempPath(), "bp-browser-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(root, "notes.txt"), "hello");
        File.WriteAllText(Path.Combine(root, "docs", "report.pdf"), "pdf");
        return root;
    }

    private static FileSourceBrowser Browser(string root) =>
        new(new Dictionary<string, FileSystemRoot> { ["files"] = new(root) });

    [Fact]
    public void Listing_a_root_shows_folders_first_with_names_sizes_and_relative_paths()
    {
        var root = NewRoot(out var outside);
        try
        {
            var listing = Browser(root).List("files", "", default);
            Assert.Equal("", listing.RelativePath);
            Assert.Equal(["docs", "notes.txt"], listing.Entries.Select(e => e.Name));
            Assert.True(listing.Entries[0].IsDirectory);
            Assert.Equal("docs", listing.Entries[0].RelativePath);
            Assert.Null(listing.Entries[0].SizeBytes);
            Assert.Equal(5, listing.Entries[1].SizeBytes);
            Assert.Equal("notes.txt", listing.Entries[1].RelativePath);
            Assert.False(listing.Truncated);

            var nested = Browser(root).List("files", "docs", default);
            var entry = Assert.Single(nested.Entries);
            Assert.Equal("docs/report.pdf", entry.RelativePath);
            Assert.Equal(3, entry.SizeBytes);
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Roots_are_listed_by_reference_folder_name_and_absolute_path()
    {
        var root = NewRoot(out var outside);
        try
        {
            var info = Assert.Single(Browser(root).Roots);
            Assert.Equal("files", info.Reference);
            Assert.Equal(Path.GetFileName(root), info.DisplayName);
            Assert.True(info.IsAvailable);
            Assert.Equal(root, info.FullPath);
            Assert.DoesNotContain(root, info.DisplayName);
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("docs/../../outside")]
    [InlineData("/etc")]
    [InlineData("docs\\..\\outside")]
    [InlineData("docs//report.pdf")]
    [InlineData("./docs")]
    public void Traversal_and_absolute_paths_are_refused(string relative)
    {
        var root = NewRoot(out var outside);
        try
        {
            Assert.Throws<ArgumentException>(() => Browser(root).List("files", relative, default));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Unknown_reference_missing_root_and_file_as_directory_are_refused()
    {
        var root = NewRoot(out var outside);
        var missing = Path.Combine(Path.GetTempPath(), "bp-browser-missing-" + Guid.NewGuid().ToString("N"));
        try
        {
            var browser = new FileSourceBrowser(new Dictionary<string, FileSystemRoot>
            {
                ["files"] = new(root),
                ["gone"] = new(missing)
            });
            Assert.Throws<ArgumentException>(() => browser.List("nope", "", default));
            Assert.Throws<ArgumentException>(() => browser.List("gone", "", default));
            Assert.Throws<ArgumentException>(() => browser.List("files", "notes.txt", default));
            Assert.False(browser.Roots.Single(r => r.Reference == "gone").IsAvailable);
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [LinuxFact]
    public void A_symlinked_directory_is_shown_but_never_entered()
    {
        var root = NewRoot(out var outside);
        try
        {
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
            Directory.CreateSymbolicLink(Path.Combine(root, "escape"), outside);
            var browser = Browser(root);
            var listing = browser.List("files", "", default);
            Assert.True(listing.Entries.Single(e => e.Name == "escape").IsSymbolicLink);
            Assert.ThrowsAny<Exception>(() => browser.List("files", "escape", default));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Excluded_paths_are_hidden_and_never_entered()
    {
        var root = NewRoot(out var outside);
        try
        {
            var blocked = Path.Combine(root, "docs");
            var browser = new FileSourceBrowser(new Dictionary<string, FileSystemRoot>
            {
                ["files"] = new(root, ExcludedPaths: [blocked])
            });
            var listing = browser.List("files", "", default);
            Assert.DoesNotContain(listing.Entries, entry => entry.Name == "docs");
            Assert.Contains(listing.Entries, entry => entry.Name == "notes.txt");
            Assert.Throws<ArgumentException>(() => browser.List("files", "docs", default));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Path_allowed_requires_a_root_and_respects_its_exclusions()
    {
        var root = NewRoot(out var outside);
        try
        {
            var blocked = Path.Combine(root, "docs");
            var roots = new Dictionary<string, FileSystemRoot> { ["files"] = new(root, ExcludedPaths: [blocked]) };
            Assert.True(FileSourceBrowser.PathAllowed(roots, Path.Combine(root, "notes.txt")));
            Assert.False(FileSourceBrowser.PathAllowed(roots, blocked));
            Assert.False(FileSourceBrowser.PathAllowed(roots, outside));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [LinuxFact]
    public void Path_allowed_rejects_a_symlink_that_leaves_the_root()
    {
        var root = NewRoot(out var outside);
        try
        {
            var link = Path.Combine(root, "escape");
            Directory.CreateSymbolicLink(link, outside);
            var roots = new Dictionary<string, FileSystemRoot> { ["files"] = new(root) };
            Assert.False(FileSourceBrowser.PathAllowed(roots, Path.Combine(link, "secret.txt")));
            Assert.False(FileSourceBrowser.PathAllowed(roots, link));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }
    [LinuxFact]
    public void Whole_computer_root_allows_nested_absolute_volumes_outside_exclusions()
    {
        var roots = new Dictionary<string, FileSystemRoot> { ["computer"] = FileBrowseDefaults.WholeComputer()["computer"] };
        Assert.Equal("/etc/hostname", FileSourceBrowser.ResolveAllowed(roots, "/etc/hostname"));
        Assert.Null(FileSourceBrowser.ResolveAllowed(roots, "/var/lib/backup-platform-agent/identity/agent-identity.json"));


    }
    [Fact]
    public void Roots_report_disk_total_and_free_space()
    {
        var root = NewRoot(out var outside);
        try
        {
            var info = Assert.Single(Browser(root).Roots);
            Assert.NotNull(info.TotalBytes);
            Assert.NotNull(info.FreeBytes);
            Assert.True(info.TotalBytes > 0);
            Assert.True(info.FreeBytes >= 0);
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Create_directory_creates_a_folder_by_name_and_refuses_paths_or_duplicates()
    {
        var root = NewRoot(out var outside);
        try
        {
            var browser = Browser(root);
            var created = browser.CreateDirectory("files", "docs", "archive", default);
            Assert.Equal("archive", created.Name);
            Assert.Equal("docs/archive", created.RelativePath);
            Assert.True(created.IsDirectory);
            Assert.True(Directory.Exists(Path.Combine(root, "docs", "archive")));

            Assert.Throws<InvalidOperationException>(() => browser.CreateDirectory("files", "docs", "archive", default));
            Assert.Throws<ArgumentException>(() => browser.CreateDirectory("files", "docs", "a/b", default));
            Assert.Throws<ArgumentException>(() => browser.CreateDirectory("files", "docs", "..", default));
            Assert.Throws<ArgumentException>(() => browser.CreateDirectory("files", "../outside", "x", default));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Create_directory_flags_unknown_source_and_missing_parent()
    {
        var root = NewRoot(out var outside);
        try
        {
            var browser = Browser(root);
            var unknown = Assert.Throws<ArgumentException>(() => browser.CreateDirectory("gone", "", "folder", default));
            Assert.Equal(FileBrowseFailureCodes.SourceGone, unknown.Data[FileSourceBrowser.FailureCodeDataKey]);
            var missingParent = Assert.Throws<ArgumentException>(() => browser.CreateDirectory("files", "missing", "folder", default));
            Assert.Equal(FileBrowseFailureCodes.FolderGone, missingParent.Data[FileSourceBrowser.FailureCodeDataKey]);
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [LinuxFact]
    public void Create_directory_enforces_255_bytes_and_allows_reserved_windows_names_on_linux()
    {
        var root = NewRoot(out var outside);
        try
        {
            var browser = Browser(root);
            var turkish = new string('ç', 130);
            Assert.Equal(260, System.Text.Encoding.UTF8.GetByteCount(turkish));
            Assert.Throws<ArgumentException>(() => browser.CreateDirectory("files", "", turkish, default));
            var created = browser.CreateDirectory("files", "", "Con", default);
            Assert.Equal("Con", created.Name);
            Assert.True(Directory.Exists(Path.Combine(root, "Con")));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Create_directory_refuses_wildcard_excluded_folders()
    {
        var root = NewRoot(out var outside);
        try
        {
            var agent = Path.Combine(root, "agent-b");
            Directory.CreateDirectory(agent);
            var browser = new FileSourceBrowser(new Dictionary<string, FileSystemRoot>
            {
                ["files"] = new(root, ExcludedPaths: [Path.Combine(root, "agent*")])
            });
            Assert.Throws<ArgumentException>(() => browser.CreateDirectory("files", "agent-b", "made-by-browser", default));
            Assert.False(Directory.Exists(Path.Combine(agent, "made-by-browser")));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Drive_space_matches_the_path_before_checking_any_drive()
    {
        var root = NewRoot(out var outside);
        try
        {
            var unavailable = new DriveInfo("/bp-no-such-drive-" + Guid.NewGuid().ToString("N"));
            var match = FileSourceBrowser.MatchDrive(root, [unavailable, new DriveInfo("/")]);
            Assert.Equal("/", match?.RootDirectory.FullName);
            var (total, free) = FileSourceBrowser.DriveSpaceOf(root, [unavailable, new DriveInfo("/")]);
            Assert.NotNull(total);
            Assert.NotNull(free);
            Assert.True(total > 0);
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }
}

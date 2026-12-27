using BackupPlatform.Contracts.Files;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileBrowseContractTests
{
    [Theory]
    [InlineData("files", "")]
    [InlineData("files", ".")]
    [InlineData("files", "docs/report.pdf")]
    [InlineData("my-files1", "a/b/c.txt")]
    public void Confined_relative_paths_are_accepted(string reference, string relativePath) =>
        Assert.True(FileBrowsePaths.IsValid(reference, relativePath));

    [Theory]
    [InlineData("files", "../outside")]
    [InlineData("files", "docs/../../outside")]
    [InlineData("files", "/etc/passwd")]
    [InlineData("files", "docs\\report.pdf")]
    [InlineData("files", "docs//report.pdf")]
    [InlineData("files", "./docs")]
    [InlineData("files", "docs/./report.pdf")]
    [InlineData("files", "C:docs")]
    [InlineData("", "")]
    [InlineData("Files", "")]
    [InlineData("bad name", "")]
    [InlineData("bad/name", "")]
    [InlineData("../x", "")]
    public void Traversal_absolute_and_malformed_paths_are_refused(string reference, string relativePath) =>
        Assert.False(FileBrowsePaths.IsValid(reference, relativePath));

    [Fact]
    public void Excessively_long_paths_are_refused()
    {
        var path = string.Join("/", Enumerable.Repeat("segment", 400));
        Assert.False(FileBrowsePaths.IsValid("files", path));
    }

    [Fact]
    public void Completion_entries_must_stay_inside_the_requested_directory()
    {
        Assert.True(FileBrowsePaths.EntryInside("docs", "docs/report.pdf"));
        Assert.True(FileBrowsePaths.EntryInside("", "report.pdf"));
        Assert.True(FileBrowsePaths.EntryInside("", "docs/sub/file.txt"));
        Assert.False(FileBrowsePaths.EntryInside("docs", "../secret.txt"));
        Assert.False(FileBrowsePaths.EntryInside("docs", "other/file.txt"));
        Assert.False(FileBrowsePaths.EntryInside("docs", "/etc/passwd"));
        Assert.False(FileBrowsePaths.EntryInside("docs", "docs"));
    }

    [Theory]
    [InlineData("backups")]
    [InlineData("Daily Backups 2026")]
    [InlineData("folder_1-a.b")]
    public void Valid_directory_names_are_accepted(string name) =>
        Assert.True(FileBrowsePaths.IsValidDirectoryName(name));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:foo")]
    [InlineData("leading ")]
    [InlineData(" trailing")]
    [InlineData("dot.")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("bad?name")]
    [InlineData("\u202Eevil")]
    [InlineData("abc\u200F")]
    [InlineData("a\tb")]
    [InlineData("a\u007Fb")]
    [InlineData("dot. ")]
    public void Invalid_directory_names_are_refused(string name) =>
        Assert.False(FileBrowsePaths.IsValidDirectoryName(name, isWindows: true));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:foo")]
    [InlineData("leading ")]
    [InlineData(" trailing")]
    [InlineData("dot.")]
    [InlineData("bad?name")]
    [InlineData("\u202Eevil")]
    [InlineData("abc\u200F")]
    [InlineData("a\tb")]
    [InlineData("a\u007Fb")]
    [InlineData("dot. ")]
    public void Universal_name_rules_are_refused_on_every_platform(string name) =>
        Assert.False(FileBrowsePaths.IsValidDirectoryName(name, isWindows: false));

    [Fact]
    public void Windows_reserved_names_are_refused_only_for_windows()
    {
        Assert.True(FileBrowsePaths.IsValidDirectoryName("Con", isWindows: false));
        Assert.True(FileBrowsePaths.IsValidDirectoryName("aux.txt", isWindows: false));
        Assert.False(FileBrowsePaths.IsValidDirectoryName("Con", isWindows: true));
        Assert.False(FileBrowsePaths.IsValidDirectoryName("aux.txt", isWindows: true));
    }

    [Fact]
    public void Linux_name_limit_is_255_utf8_bytes()
    {
        var turkish = new string('ç', 130);
        Assert.Equal(260, System.Text.Encoding.UTF8.GetByteCount(turkish));
        Assert.False(FileBrowsePaths.IsValidDirectoryName(turkish, isWindows: false));
        Assert.True(FileBrowsePaths.IsValidDirectoryName(turkish, isWindows: true));
    }

    [Fact]
    public void Deserializing_entry_without_can_write_preserves_null_for_old_agents()
    {
        var entry = System.Text.Json.JsonSerializer.Deserialize<FileBrowseEntry>("""{"name":"docs","relativePath":"docs","isDirectory":true}""")!;
        Assert.Null(entry.CanWrite);
    }
}

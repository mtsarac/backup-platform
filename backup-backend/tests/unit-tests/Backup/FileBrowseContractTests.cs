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
    public void Invalid_directory_names_are_refused(string name) =>
        Assert.False(FileBrowsePaths.IsValidDirectoryName(name));
}

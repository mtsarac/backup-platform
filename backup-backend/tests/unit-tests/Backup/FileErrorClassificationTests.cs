using BackupPlatform.BackupProviders.FileSystem;
using Xunit;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileErrorClassificationTests
{
    [Fact]
    public void UnauthorizedAccessException_is_classified_as_access_denied()
    {
        var error = new UnauthorizedAccessException("denied");
        Assert.Equal(FileFailureKind.AccessDenied, FileErrorClassification.Classify(error));
        Assert.True(FileErrorClassification.IsAccessDenied(error));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070005))]
    [InlineData(unchecked((int)0x80070013))]
    [InlineData(13)]
    [InlineData(1)]
    [InlineData(30)]
    public void Access_denied_io_exceptions_are_classified_as_access_denied(int hresult)
    {
        var error = new IOException("denied", hresult);
        Assert.Equal(FileFailureKind.AccessDenied, FileErrorClassification.Classify(error));
        Assert.True(FileErrorClassification.IsAccessDenied(error));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070020))]
    [InlineData(unchecked((int)0x80070021))]
    [InlineData(11)]
    [InlineData(26)]
    [InlineData(16)]
    public void Locked_file_io_exceptions_are_classified_as_locked(int hresult)
    {
        var error = new IOException("locked", hresult);
        Assert.Equal(FileFailureKind.Locked, FileErrorClassification.Classify(error));
        Assert.True(FileErrorClassification.IsFileLocked(error));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070070))]
    [InlineData(unchecked((int)0x80070027))]
    [InlineData(unchecked((int)0x8007050F))]
    [InlineData(28)]
    [InlineData(122)]
    public void Disk_full_io_exceptions_are_classified_as_disk_full(int hresult)
    {
        var error = new IOException("full", hresult);
        Assert.Equal(FileFailureKind.DiskFull, FileErrorClassification.Classify(error));
        Assert.True(FileErrorClassification.IsDiskFull(error));
    }

    [Fact]
    public void FileAccessFailureException_preserves_kind_and_relative_path()
    {
        var error = new FileAccessFailureException(FileFailureKind.TargetExists, "docs/report.pdf", "exists");
        Assert.Equal(FileFailureKind.TargetExists, FileErrorClassification.Classify(error));
        Assert.Equal("docs/report.pdf", error.RelativePath);
    }

    [Fact]
    public void Plain_io_exception_is_classified_as_other()
    {
        var error = new IOException("boom");
        Assert.Equal(FileFailureKind.Other, FileErrorClassification.Classify(error));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("docs\\sub\\file.txt", "docs/sub/file.txt")]
    [InlineData("/leading/slash.txt", "leading/slash.txt")]
    [InlineData("a\nb\tc.txt", "abc.txt")]
    [InlineData("docs/\u202Etxt.exe", "docs/txt.exe")]
    [InlineData("../escape.txt", null)]
    [InlineData("docs/../escape.txt", null)]
    [InlineData("C:/windows/system.ini", null)]
    [InlineData("C:\\windows\\system.ini", null)]
    public void SanitizeRelativePath_normalizes_and_rejects_unsafe_paths(string? input, string? expected) =>
        Assert.Equal(expected, FileErrorClassification.SanitizeRelativePath(input));

    [Fact]
    public void SanitizeRelativePath_truncates_safely_without_splitting_surrogate_pairs()
    {
        var input = new string('a', 9) + "😀tail";
        var result = FileErrorClassification.SanitizeRelativePath(input, maxLength: 10);
        Assert.Equal(new string('a', 9), result);
    }

    [Fact]
    public void SanitizeRelativePath_truncates_before_checking_dotdot_segments()
    {
        var input = new string('a', 253) + "/..hidden";
        Assert.Null(FileErrorClassification.SanitizeRelativePath(input, maxLength: 256));
        var dotInput = new string('a', 254) + "/.hidden";
        Assert.Null(FileErrorClassification.SanitizeRelativePath(dotInput, maxLength: 256));
        var trailingSlash = new string('a', 255) + "/file.txt";
        Assert.Equal(new string('a', 255), FileErrorClassification.SanitizeRelativePath(trailingSlash, maxLength: 256));
    }
}

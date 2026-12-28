using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;
using Xunit;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileJobConfigurationTests
{
    private static BackupConfiguration Files(bool copyOnly, string checksum) => new("file-system", "src", "localhost", null, true, null, false, false, "default", "", copyOnly, checksum, "Preferred")
    {
        Files = new FileBackupPolicy(),
        Destinations = [new BackupDestination("local", null, true)]
    };

    [Fact]
    public void Copy_only_checksummed_file_job_is_valid() => Files(true, "Required").ValidateForSave();

    [Theory]
    [InlineData(false, "Required")]
    [InlineData(true, "Disabled")]
    public void File_job_options_the_engine_cannot_honor_are_rejected_at_creation(bool copyOnly, string checksum) =>
        Assert.Throws<ArgumentException>(() => Files(copyOnly, checksum).ValidateForSave());

    [Fact]
    public void A_stored_job_saved_before_the_rule_still_loads() => Files(false, "Disabled").Validate();

    [Fact]
    public void A_folder_path_target_on_a_local_destination_is_valid()
    {
        var destination = new BackupDestination("local", Guid.NewGuid())
        {
            StorageTarget = OperatingSystem.IsWindows() ? @"C:\data\disk" : "/srv/data/disk"
        };
        Assert.Same(destination, destination.Validate());
    }

    [Theory]
    [InlineData("relative/disk")]
    [InlineData("~/disk")]
    public void A_non_absolute_folder_target_on_a_local_destination_is_rejected(string target) =>
        Assert.Throws<ArgumentException>(() => new BackupDestination("local", Guid.NewGuid()) { StorageTarget = target }.Validate());

    [Theory]
    [InlineData("12:30.log")]
    [InlineData(@"back\slash.txt")]
    public void Restore_selection_accepts_names_with_colons_and_backslashes(string name) =>
        new FileRestorePolicy { Paths = [name] }.Validate();

    [Fact]
    public void Restore_selection_refuses_a_chosen_target_folder() =>
        Assert.Throws<ArgumentException>(() => new FileRestorePolicy { RelativeDirectory = "docs" }.Validate());

    [Theory]
    [InlineData("/absolute.txt")]
    [InlineData("../escape.txt")]
    [InlineData("bad\u0001name.txt")]
    public void Restore_selection_still_rejects_escaping_and_control_paths(string name) =>
        Assert.Throws<ArgumentException>(() => new FileRestorePolicy { Paths = [name] }.Validate());

    [Theory]
    [InlineData("/srv/data/disk", true)]
    [InlineData(@"C:\proof732\files\disk", true)]
    [InlineData(@"D:/data/disk", true)]
    [InlineData("relative/disk", false)]
    [InlineData("~/disk", false)]
    public void Folder_targets_are_absolute_paths(string value, bool expected) =>
        Assert.Equal(expected, BackupPlatform.Domain.Storage.StorageProviderTypes.IsFolderTarget(value));
}

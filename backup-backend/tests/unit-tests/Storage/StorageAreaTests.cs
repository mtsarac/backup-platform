using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.UnitTests.Storage;

public sealed class StorageAreaTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_valid_area_keeps_its_fields_and_trims_the_name()
    {
        var id = Guid.NewGuid();
        var area = new StorageArea(id, "  Primary  ", "/mnt/backup/", "device:8:1", 500, true, false, null, Now);

        Assert.Equal(id, area.Id);
        Assert.Equal("Primary", area.Name);
        Assert.Equal("primary", area.NormalizedName);
        Assert.Equal("/mnt/backup", area.RootDirectory);
        Assert.Equal("device:8:1", area.VolumeIdentity);
        Assert.Equal(500, area.ReservedFreeBytes);
        Assert.True(area.Enabled);
        Assert.Equal(Now, area.CreatedAt);
        Assert.Equal(Now, area.UpdatedAt);
        Assert.Equal(area.Name, area.ToEntry().Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_name_is_refused(string name) =>
        Assert.Throws<ArgumentException>(() => new StorageArea(Guid.NewGuid(), name, "/mnt/backup", "device:8:1", null, true, false, null, Now));

    [Fact]
    public void A_relative_root_is_refused() =>
        Assert.Throws<ArgumentException>(() => new StorageArea(Guid.NewGuid(), "Primary", "mnt/backup", "device:8:1", null, true, false, null, Now));

    [Fact]
    public void A_negative_reserve_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new StorageArea(Guid.NewGuid(), "Primary", "/mnt/backup", "device:8:1", -1, true, false, null, Now));

    [Fact]
    public void A_mount_check_needs_a_source() =>
        Assert.Throws<ArgumentException>(() => new StorageArea(Guid.NewGuid(), "Primary", "/mnt/backup", "device:8:1", null, true, true, null, Now));

    [Fact]
    public void A_mount_source_needs_a_mount_check() =>
        Assert.Throws<ArgumentException>(() => new StorageArea(Guid.NewGuid(), "Primary", "/mnt/backup", "device:8:1", null, true, false, "overlay", Now));

    [Theory]
    [InlineData("/mnt/backup", "/mnt/backup", true)]
    [InlineData("/mnt/backup/a", "/mnt/backup", true)]
    [InlineData("/mnt/backup", "/mnt/backup/a", true)]
    [InlineData("/mnt", "/mnt/backup", true)]
    public void Overlap_is_symmetric_and_respects_path_boundaries(string first, string second, bool expected) =>
        Assert.Equal(expected, StorageRootPath.Overlaps(first, second));

    [Fact]
    public void Canonicalize_resolves_symlinks_and_trims_the_trailing_separator()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-canonical-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(root, "target");
        var alias = Path.Combine(root, "alias");
        Directory.CreateDirectory(target);
        Directory.CreateSymbolicLink(alias, target);
        try
        {
            Assert.Equal(target, StorageRootPath.Canonicalize(alias + "/"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void An_area_can_be_renamed_re_reserved_and_retargeted()
    {
        var area = new StorageArea(Guid.NewGuid(), "Primary", "/mnt/backup", "device:8:1", null, true, false, null, Now);

        area.Rename("  Secondary  ");
        area.Reserve(123);
        area.Retarget("/mnt/other/", "device:8:2");

        Assert.Equal("Secondary", area.Name);
        Assert.Equal("secondary", area.NormalizedName);
        Assert.Equal(123, area.ReservedFreeBytes);
        Assert.Equal("/mnt/other", area.RootDirectory);
        Assert.Equal("device:8:2", area.VolumeIdentity);
    }

    [Fact]
    public void A_rename_to_a_blank_name_is_refused()
    {
        var area = new StorageArea(Guid.NewGuid(), "Primary", "/mnt/backup", "device:8:1", null, true, false, null, Now);
        Assert.Throws<ArgumentException>(() => area.Rename(" "));
    }

    [Fact]
    public void A_retarget_to_a_relative_root_is_refused()
    {
        var area = new StorageArea(Guid.NewGuid(), "Primary", "/mnt/backup", "device:8:1", null, true, false, null, Now);
        Assert.Throws<ArgumentException>(() => area.Retarget("mnt/other", "device:8:2"));
    }

    [Fact]
    public void A_mount_source_without_a_mount_check_is_refused_on_edit()
    {
        var area = new StorageArea(Guid.NewGuid(), "Primary", "/mnt/backup", "device:8:1", null, true, false, null, Now);
        Assert.Throws<ArgumentException>(() => area.SetMountCheck(false, "overlay"));
    }
}

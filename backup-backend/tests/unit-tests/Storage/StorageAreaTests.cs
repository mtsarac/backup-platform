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
}

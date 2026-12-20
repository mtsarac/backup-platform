using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.UnitTests.Storage;

public sealed class WorkspaceStorageBindingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_binding_names_one_workspace_and_one_area()
    {
        var tenant = TenantId.New();
        var area = Guid.NewGuid();

        var binding = new WorkspaceStorageBinding(tenant, area, Now);

        Assert.Equal(tenant, binding.TenantId);
        Assert.Equal(area, binding.StorageAreaId);
        Assert.Equal(Now, binding.CreatedAt);
        Assert.Equal(Now, binding.UpdatedAt);
    }

    [Fact]
    public void An_empty_area_is_refused() =>
        Assert.Throws<ArgumentException>(() => new WorkspaceStorageBinding(TenantId.New(), Guid.Empty, Now));

    [Fact]
    public void Assigning_another_area_keeps_the_created_time_and_moves_the_updated_time()
    {
        var binding = new WorkspaceStorageBinding(TenantId.New(), Guid.NewGuid(), Now);
        var target = Guid.NewGuid();
        var later = Now.AddMinutes(5);

        binding.Assign(target, later);

        Assert.Equal(target, binding.StorageAreaId);
        Assert.Equal(Now, binding.CreatedAt);
        Assert.Equal(later, binding.UpdatedAt);
    }
}

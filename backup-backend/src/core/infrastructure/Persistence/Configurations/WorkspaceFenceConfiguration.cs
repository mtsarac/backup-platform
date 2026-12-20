using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal sealed class WorkspaceFenceConfiguration : IEntityTypeConfiguration<WorkspaceFence>
{
    public void Configure(EntityTypeBuilder<WorkspaceFence> builder)
    {
        builder.ToTable("workspace_fences", table =>
            table.HasCheckConstraint("ck_workspace_fences_workspace", "\"WorkspaceId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        builder.HasKey(fence => fence.WorkspaceId);
        builder.Property(fence => fence.WorkspaceId).HasConversion<TenantIdConverter>().HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(fence => fence.AcquiredAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.HasOne<Tenant>().WithMany().HasForeignKey(fence => fence.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class WorkspaceMountAccessConfiguration : IEntityTypeConfiguration<WorkspaceMountAccess>
{
    public void Configure(EntityTypeBuilder<WorkspaceMountAccess> builder)
    {
        builder.ToTable("workspace_mount_access", table =>
            table.HasCheckConstraint("ck_workspace_mount_access_workspace", "\"WorkspaceId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        builder.HasKey(access => access.WorkspaceId);
        builder.Property(access => access.WorkspaceId).HasConversion<TenantIdConverter>().HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(access => access.EnabledAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.HasOne<Tenant>().WithMany().HasForeignKey(access => access.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
    }
}

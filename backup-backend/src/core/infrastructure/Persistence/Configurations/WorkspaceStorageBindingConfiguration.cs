using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal sealed class WorkspaceStorageBindingConfiguration : IEntityTypeConfiguration<WorkspaceStorageBinding>
{
    public void Configure(EntityTypeBuilder<WorkspaceStorageBinding> builder)
    {
        builder.ToTable("workspace_storage_bindings", table =>
        {
            table.HasCheckConstraint("ck_workspace_storage_bindings_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_workspace_storage_bindings_area", "\"StorageAreaId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
        });
        builder.HasKey(binding => binding.TenantId);
        builder.Property(binding => binding.TenantId).HasConversion<TenantIdConverter>().HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(binding => binding.StorageAreaId).IsRequired();
        builder.Property(binding => binding.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(binding => binding.UpdatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.HasOne<Tenant>().WithMany().HasForeignKey(binding => binding.TenantId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StorageArea>().WithMany().HasForeignKey(binding => binding.StorageAreaId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(binding => binding.StorageAreaId).HasDatabaseName("ix_workspace_storage_bindings_area");
    }
}

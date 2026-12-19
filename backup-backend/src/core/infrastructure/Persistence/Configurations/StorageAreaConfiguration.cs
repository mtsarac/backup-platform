using BackupPlatform.Domain.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal sealed class StorageAreaConfiguration : IEntityTypeConfiguration<StorageArea>
{
    public void Configure(EntityTypeBuilder<StorageArea> builder)
    {
        builder.ToTable("storage_areas", table =>
        {
            table.HasCheckConstraint("ck_storage_areas_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_storage_areas_name", "length(btrim(\"Name\")) BETWEEN 1 AND 100 AND \"NormalizedName\" = lower(btrim(\"Name\"))");
            table.HasCheckConstraint("ck_storage_areas_root", "length(\"RootDirectory\") BETWEEN 2 AND 1024 AND \"RootDirectory\" LIKE '/%'");
            table.HasCheckConstraint("ck_storage_areas_volume", "length(\"VolumeIdentity\") BETWEEN 1 AND 256");
            table.HasCheckConstraint("ck_storage_areas_reserved", "\"ReservedFreeBytes\" IS NULL OR \"ReservedFreeBytes\" >= 0");
            table.HasCheckConstraint("ck_storage_areas_mount", "(\"MountCheckRequired\" AND \"MountSource\" IS NOT NULL AND length(\"MountSource\") BETWEEN 1 AND 512) OR (NOT \"MountCheckRequired\" AND \"MountSource\" IS NULL)");
        });
        builder.HasKey(area => area.Id);
        builder.Property(area => area.Id).ValueGeneratedNever();
        builder.Property(area => area.Name).HasMaxLength(StorageArea.MaximumNameLength).IsRequired();
        builder.Property(area => area.NormalizedName).HasMaxLength(StorageArea.MaximumNameLength).IsRequired();
        builder.Property(area => area.RootDirectory).HasMaxLength(StorageArea.MaximumRootLength).IsRequired();
        builder.Property(area => area.VolumeIdentity).HasMaxLength(StorageArea.MaximumVolumeIdentityLength).IsRequired();
        builder.Property(area => area.ReservedFreeBytes);
        builder.Property(area => area.Enabled).IsRequired();
        builder.Property(area => area.MountCheckRequired).IsRequired();
        builder.Property(area => area.MountSource).HasMaxLength(StorageArea.MaximumMountSourceLength);
        builder.Property(area => area.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(area => area.UpdatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.HasIndex(area => area.NormalizedName).IsUnique().HasDatabaseName("ux_storage_areas_name");
        builder.HasIndex(area => area.RootDirectory).IsUnique().HasDatabaseName("ux_storage_areas_root");
    }
}

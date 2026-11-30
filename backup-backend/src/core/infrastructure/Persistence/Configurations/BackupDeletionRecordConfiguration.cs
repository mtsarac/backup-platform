using BackupPlatform.Domain.Backups;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

/// <summary>One row per deleted backup (unique by artifact, so recording twice is harmless). Platform-operations only; no foreign keys, so it outlives what it describes.</summary>
internal sealed class BackupDeletionRecordConfiguration : IEntityTypeConfiguration<BackupDeletionRecord>
{
    public void Configure(EntityTypeBuilder<BackupDeletionRecord> builder)
    {
        builder.ToTable("backup_deletion_records");
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).ValueGeneratedNever();
        builder.Property(record => record.CreatedAt).HasColumnType("timestamp with time zone");
        builder.Property(record => record.DeletedAt).HasColumnType("timestamp with time zone");
        builder.Property(record => record.Reason).HasMaxLength(32).IsRequired();
        builder.HasIndex(record => record.ArtifactId).IsUnique().HasDatabaseName("ux_backup_deletion_records_artifact");
        builder.HasIndex(record => new { record.TenantId, record.DeletedAt });
    }
}

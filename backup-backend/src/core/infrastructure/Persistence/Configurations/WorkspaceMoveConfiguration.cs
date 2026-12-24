using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal sealed class WorkspaceMoveConfiguration : IEntityTypeConfiguration<WorkspaceMove>
{
    public void Configure(EntityTypeBuilder<WorkspaceMove> builder)
    {
        builder.ToTable("workspace_moves", table =>
        {
            table.HasCheckConstraint("ck_workspace_moves_workspace", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_workspace_moves_areas", "\"SourceAreaId\" <> \"TargetAreaId\"");
            table.HasCheckConstraint("ck_workspace_moves_bytes", "\"CopiedBytes\" >= 0 AND \"VerifiedBytes\" >= 0 AND \"ReservedBytes\" >= 0 AND \"CopiedBytes\" <= \"TotalBytes\" AND \"VerifiedBytes\" <= \"TotalBytes\" AND \"ReservedBytes\" <= \"TotalBytes\"");
        });
        builder.HasKey(move => move.Id);
        builder.Property(move => move.Id).ValueGeneratedNever();
        builder.Property(move => move.TenantId).HasConversion<TenantIdConverter>().HasColumnType("uuid").IsRequired();
        builder.Property(move => move.SourceAreaId).IsRequired();
        builder.Property(move => move.TargetAreaId).IsRequired();
        builder.Property(move => move.State).IsRequired();
        builder.Property(move => move.CleanupState).IsRequired();
        builder.Property(move => move.Phase).HasMaxLength(WorkspaceMove.MaximumPhaseLength).IsRequired();
        builder.Property(move => move.TotalBytes).IsRequired();
        builder.Property(move => move.CopiedBytes).IsRequired();
        builder.Property(move => move.VerifiedBytes).IsRequired();
        builder.Property(move => move.ReservedBytes).IsRequired();
        builder.Property(move => move.StagingIdentity).HasMaxLength(WorkspaceMove.MaximumStagingLength).IsRequired();
        builder.Property(move => move.AttemptCount).IsRequired();
        builder.Property(move => move.LastError).HasMaxLength(WorkspaceMove.MaximumErrorLength);
        builder.Property(move => move.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(move => move.UpdatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(move => move.PublishedAt).HasColumnType("timestamp with time zone");
        builder.Property(move => move.CommittedAt).HasColumnType("timestamp with time zone");
        builder.Property(move => move.CompletedAt).HasColumnType("timestamp with time zone");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(move => move.TenantId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StorageArea>().WithMany().HasForeignKey(move => move.SourceAreaId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StorageArea>().WithMany().HasForeignKey(move => move.TargetAreaId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(move => move.TenantId).IsUnique().HasDatabaseName("ux_workspace_moves_active")
            .HasFilter("\"State\" NOT IN (6, 7)");
        builder.HasIndex(move => move.SourceAreaId).HasDatabaseName("ix_workspace_moves_source");
        builder.HasIndex(move => move.TargetAreaId).HasDatabaseName("ix_workspace_moves_target");
    }
}

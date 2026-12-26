using BackupPlatform.Domain.Backups;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal sealed class BackupChainConfiguration : IEntityTypeConfiguration<BackupChain>
{
    public void Configure(EntityTypeBuilder<BackupChain> builder)
    {
        BackupMapping.Base(builder, "backup_chains");
        BackupMapping.Agent(builder);
        builder.ToTable("backup_chains", table =>
        {
            table.HasCheckConstraint("ck_backup_chains_state", "\"AdmissionState\" IN ('Active','Closed','Broken')");
            table.HasCheckConstraint("ck_backup_chains_reason", "(\"AdmissionState\" = 'Broken' AND \"BrokenReason\" IS NOT NULL) OR (\"AdmissionState\" <> 'Broken' AND \"BrokenReason\" IS NULL)");
            table.HasCheckConstraint("ck_backup_chains_closed", "(\"AdmissionState\" = 'Active' AND \"ClosedAt\" IS NULL) OR (\"AdmissionState\" <> 'Active' AND \"ClosedAt\" IS NOT NULL)");
            table.HasCheckConstraint("ck_backup_chains_timestamps", "\"LastMemberAt\" >= \"CreatedAt\" AND (\"ClosedAt\" IS NULL OR \"ClosedAt\" >= \"CreatedAt\")");
            table.HasCheckConstraint("ck_backup_chains_family", "\"DatabaseFamilyId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
        });
        builder.Property(chain => chain.DatabaseName).HasMaxLength(128).IsRequired();
        builder.HasOne<BackupJob>().WithMany().HasForeignKey(chain => new { chain.JobId, chain.TenantId })
            .HasPrincipalKey(job => new { job.Id, job.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.Property(chain => chain.AdmissionState).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(chain => chain.BrokenReason).HasMaxLength(64);
        builder.HasIndex(chain => new { chain.TenantId, chain.JobId, chain.DatabaseName, chain.CreatedAt })
            .HasDatabaseName("ix_backup_chains_newest_active")
            .HasFilter("\"AdmissionState\" = 'Active'");
        builder.HasIndex(chain => new { chain.TenantId, chain.JobId, chain.CreatedAt, chain.Id })
            .HasDatabaseName("ix_backup_chains_tenant_job_latest");
        builder.HasIndex(chain => new { chain.TenantId, chain.AnchorArtifactId });
    }
}

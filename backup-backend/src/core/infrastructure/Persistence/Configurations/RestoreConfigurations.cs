using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal static class RestoreMapping
{
    internal const string Statuses = "'Pending','Leased','Running','Succeeded','Failed','Cancelled','AgentLost'";
    internal const string TerminalStatuses = "'Succeeded','Failed','Cancelled','AgentLost'";
    internal const string TargetStates = "'NotModified','Online','PartiallyRestored','Unknown'";
}

internal sealed class RestoreOperationConfiguration : IEntityTypeConfiguration<RestoreOperation>
{
    public void Configure(EntityTypeBuilder<RestoreOperation> builder)
    {
        BackupMapping.Base(builder, "restore_operations");
        BackupMapping.Agent(builder);
        builder.ToTable("restore_operations", table =>
        {
            table.HasCheckConstraint("ck_restore_operations_status", $"\"Status\" IN ({RestoreMapping.Statuses})");
            table.HasCheckConstraint("ck_restore_operations_source", "\"SourceAccess\" IN ('AgentLocal','CentralStorage','BackendRelayed','AgentDirect')");
            table.HasCheckConstraint("ck_restore_operations_mode",
                "(\"Mode\" = 'NewDatabase' AND \"OverwritePolicy\" = 'Forbidden') OR (\"Mode\" = 'ReplaceExistingDatabase' AND \"OverwritePolicy\" = 'ReplaceExisting')");
            table.HasCheckConstraint("ck_restore_operations_attempt", "\"CurrentAttemptNumber\" >= 1");
            table.HasCheckConstraint("ck_restore_operations_purpose", "\"Purpose\" IN ('Execution','Precheck','Discovery','Verification')");
            table.HasCheckConstraint("ck_restore_operations_text",
                "((\"Purpose\" = 'Discovery' AND \"DatabaseName\" = '') OR (\"Purpose\" <> 'Discovery' AND length(\"DatabaseName\") BETWEEN 1 AND 128)) AND length(\"IdempotencyKey\") BETWEEN 1 AND 128 AND length(\"RequestFingerprint\") BETWEEN 1 AND 128");
            table.HasCheckConstraint("ck_restore_operations_target",
                "(\"TargetPort\" IS NULL OR \"TargetPort\" BETWEEN 1 AND 65535) AND " +
                "((\"TargetIntegratedSecurity\" AND \"TargetCredentialReference\" IS NULL) OR (NOT \"TargetIntegratedSecurity\" AND \"TargetCredentialReference\" IS NOT NULL))");
            table.HasCheckConstraint("ck_restore_operations_terminal",
                $"(\"Status\" IN ({RestoreMapping.TerminalStatuses})) = (\"CompletedAt\" IS NOT NULL) AND (\"CompletedAt\" IS NOT NULL) = (\"TargetState\" IS NOT NULL)");
            table.HasCheckConstraint("ck_restore_operations_target_state", $"\"TargetState\" IS NULL OR \"TargetState\" IN ({RestoreMapping.TargetStates})");
            table.HasCheckConstraint("ck_restore_operations_outcome",
                "(\"Status\" <> 'Succeeded' OR (((\"Purpose\" = 'Execution' AND \"TargetState\" = 'Online') OR (\"Purpose\" <> 'Execution' AND \"TargetState\" = 'NotModified')) AND \"FailureCode\" IS NULL)) AND " +
                "(\"Status\" NOT IN ('Failed','Cancelled','AgentLost') OR (\"TargetState\" <> 'Online' AND \"FailureCode\" IS NOT NULL))");
            table.HasCheckConstraint("ck_restore_operations_cleanup",
                "\"CleanupKind\" IN ('None','VerificationDatabase','RollbackCopy') AND \"CleanupState\" IN ('Idle','Retained','Pending','Completed') AND \"CleanupAttempts\" >= 0 AND " +
                "(\"CleanupKind\" = 'None') = (\"CleanupDatabaseName\" IS NULL) AND (\"CleanupKind\" <> 'None' OR \"CleanupState\" = 'Idle') AND " +
                "(\"Purpose\" = 'Verification') = (\"CleanupKind\" = 'VerificationDatabase') AND (\"CleanupKind\" <> 'VerificationDatabase' OR \"CleanupDatabaseName\" = \"DatabaseName\") AND " +
                "(\"CleanupState\" IN ('Pending','Completed') OR \"CleanupLeaseToken\" IS NULL) AND (\"CleanupState\" NOT IN ('Pending','Completed','Retained') OR \"CompletedAt\" IS NOT NULL)");
            table.HasCheckConstraint("ck_restore_operations_result", "\"ResultJson\" IS NULL OR \"CompletedAt\" IS NOT NULL");
        });
        builder.Property(operation => operation.Purpose).HasConversion<string>().HasMaxLength(16).HasDefaultValue(RestorePurpose.Execution).IsRequired();
        builder.Property(operation => operation.PrecheckId);
        builder.Property(operation => operation.SourceAccess).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(operation => operation.Mode).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(operation => operation.OverwritePolicy).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(operation => operation.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(operation => operation.TargetState).HasConversion<string>().HasMaxLength(24);
        builder.Property(operation => operation.DatabaseName).HasMaxLength(128).IsRequired();
        builder.Property(operation => operation.IdempotencyKey).HasMaxLength(128).IsRequired();
        builder.Property(operation => operation.RequestFingerprint).HasMaxLength(128).IsRequired();
        builder.Property(operation => operation.FailureCode).HasMaxLength(128);
        builder.Property(operation => operation.ResultJson).HasColumnType("jsonb");
        builder.ComplexProperty(operation => operation.Target, target =>
        {
            target.Property(value => value.Host).HasColumnName("TargetHost").HasMaxLength(255);
            target.Property(value => value.Port).HasColumnName("TargetPort");
            target.Property(value => value.IntegratedSecurity).HasColumnName("TargetIntegratedSecurity");
            target.Property(value => value.DatabaseCredentialReference).HasColumnName("TargetCredentialReference").HasMaxLength(64);
            target.Property(value => value.Encrypt).HasColumnName("TargetEncrypt");
            target.Property(value => value.TrustServerCertificate).HasColumnName("TargetTrustServerCertificate");
        });
        builder.ComplexProperty(operation => operation.Options, options =>
        {
            options.Property(value => value.TerminateActiveConnections).HasColumnName("OptionTerminateActiveConnections");
            options.Property(value => value.VerifyChecksum).HasColumnName("OptionVerifyChecksum");
            options.Property(value => value.VerifyBackup).HasColumnName("OptionVerifyBackup");
        });
        builder.ComplexProperty(operation => operation.Cleanup, cleanup =>
        {
            cleanup.Property(value => value.Kind).HasColumnName("CleanupKind").HasConversion<string>().HasMaxLength(24);
            cleanup.Property(value => value.DatabaseName).HasColumnName("CleanupDatabaseName").HasMaxLength(128);
            cleanup.Property(value => value.State).HasColumnName("CleanupState").HasConversion<string>().HasMaxLength(16);
            cleanup.Property(value => value.Attempts).HasColumnName("CleanupAttempts");
            cleanup.Property(value => value.NextAttemptAt).HasColumnName("CleanupNextAttemptAt");
            cleanup.Property(value => value.LeaseToken).HasColumnName("CleanupLeaseToken");
            cleanup.Property(value => value.LeaseExpiresAt).HasColumnName("CleanupLeaseExpiresAt");
            cleanup.Property(value => value.LastFailureCode).HasColumnName("CleanupLastFailureCode").HasMaxLength(64);
            cleanup.Property(value => value.UpdatedAt).HasColumnName("CleanupUpdatedAt");
            cleanup.Property(value => value.RequestedByUserId).HasColumnName("CleanupRequestedByUserId");
        });
        builder.Ignore(operation => operation.CurrentAttempt);
        builder.Ignore(operation => operation.IsTerminal);
        builder.Ignore(operation => operation.IsActive);
        builder.HasOne<BackupArtifact>().WithMany().HasForeignKey(operation => new { operation.ArtifactId, operation.TenantId })
            .HasPrincipalKey(artifact => new { artifact.Id, artifact.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BackupReplica>().WithMany().HasForeignKey(operation => new { operation.ReplicaId, operation.TenantId })
            .HasPrincipalKey(replica => new { replica.Id, replica.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Agent>().WithMany().HasForeignKey(operation => new { operation.AgentId, operation.TenantId })
            .HasPrincipalKey(agent => new { agent.Id, agent.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(operation => operation.Attempts).WithOne().HasForeignKey(attempt => new { attempt.OperationId, attempt.TenantId })
            .HasPrincipalKey(operation => new { operation.Id, operation.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(operation => operation.Attempts).HasField("_attempts").UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasMany(operation => operation.Parts).WithOne().HasForeignKey(part => new { part.OperationId, part.TenantId })
            .HasPrincipalKey(operation => new { operation.Id, operation.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(operation => operation.Parts).HasField("_parts").UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasMany(operation => operation.Pins).WithOne().HasForeignKey(pin => new { pin.OperationId, pin.TenantId })
            .HasPrincipalKey(operation => new { operation.Id, operation.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(operation => operation.Pins).HasField("_pins").UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasIndex(operation => new { operation.TenantId, operation.ArtifactId, operation.Purpose, operation.IdempotencyKey }).IsUnique();
        builder.HasIndex(operation => new { operation.TenantId, operation.CreatedAt });
        builder.HasIndex(operation => new { operation.TenantId, operation.ArtifactId, operation.CreatedAt });
        builder.HasIndex(operation => new { operation.TenantId, operation.Status, operation.CreatedAt });
        builder.HasIndex(operation => new { operation.TenantId, operation.AgentId, operation.Status, operation.CreatedAt });
        builder.HasIndex(operation => new { operation.TenantId, operation.AgentId }).HasDatabaseName("ix_restore_operations_cleanup_pending").HasFilter("\"CleanupState\" = 'Pending'");
        builder.HasIndex(operation => new { operation.CreatedAt, operation.Id }).HasDatabaseName("ix_restore_operations_pending").HasFilter("\"Status\" = 'Pending'");
    }
}

internal sealed class RestorePartConfiguration : IEntityTypeConfiguration<RestorePart>
{
    public void Configure(EntityTypeBuilder<RestorePart> builder)
    {
        BackupMapping.Base(builder, "restore_parts");
        builder.ToTable("restore_parts", table =>
        {
            table.HasCheckConstraint("ck_restore_parts_ordinal", "\"Ordinal\" >= 1");
            table.HasCheckConstraint("ck_restore_parts_type", "\"BackupType\" IN ('Full','Differential','TransactionLog')");
            table.HasCheckConstraint("ck_restore_parts_outcome", "\"Outcome\" IN ('Pending','Applied','Failed','Cancelled')");
            table.HasCheckConstraint("ck_restore_parts_terminal", "(\"Outcome\" = 'Pending') = (\"CompletedAt\" IS NULL)");
            table.HasCheckConstraint("ck_restore_parts_lsn",
                "(\"FirstLsn\" IS NULL AND \"LastLsn\" IS NULL) OR (\"FirstLsn\" >= 0 AND \"LastLsn\" >= \"FirstLsn\")");
        });
        builder.Property(part => part.BackupType).HasMaxLength(32).IsRequired();
        builder.Property(part => part.Outcome).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(part => part.FirstLsn).HasColumnType("numeric(25,0)");
        builder.Property(part => part.LastLsn).HasColumnType("numeric(25,0)");
        builder.Ignore(part => part.IsTerminal);
        builder.HasOne<BackupArtifact>().WithMany().HasForeignKey(part => new { part.ArtifactId, part.TenantId })
            .HasPrincipalKey(artifact => new { artifact.Id, artifact.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BackupReplica>().WithMany().HasForeignKey(part => new { part.ReplicaId, part.TenantId })
            .HasPrincipalKey(replica => new { replica.Id, replica.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(part => new { part.TenantId, part.OperationId, part.Ordinal }).IsUnique();
    }
}

internal sealed class RestoreAttemptConfiguration : IEntityTypeConfiguration<RestoreAttempt>
{
    public void Configure(EntityTypeBuilder<RestoreAttempt> builder)
    {
        BackupMapping.Base(builder, "restore_attempts");
        BackupMapping.Agent(builder);
        builder.ToTable("restore_attempts", table =>
        {
            table.HasCheckConstraint("ck_restore_attempts_status", $"\"Status\" IN ({RestoreMapping.Statuses})");
            table.HasCheckConstraint("ck_restore_attempts_number", "\"Number\" >= 1");
            table.HasCheckConstraint("ck_restore_attempts_lease",
                "\"Status\" NOT IN ('Leased','Running') OR (\"LeaseToken\" IS NOT NULL AND \"LeaseToken\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"LeaseExpiresAt\" IS NOT NULL)");
            table.HasCheckConstraint("ck_restore_attempts_progress", "\"ProgressPercent\" IS NULL OR (\"ProgressPercent\" >= 0 AND \"ProgressPercent\" <= 100)");
            table.HasCheckConstraint("ck_restore_attempts_terminal",
                $"(\"Status\" IN ({RestoreMapping.TerminalStatuses})) = (\"CompletedAt\" IS NOT NULL) AND (\"CompletedAt\" IS NOT NULL) = (\"TargetState\" IS NOT NULL)");
            table.HasCheckConstraint("ck_restore_attempts_target_state", $"\"TargetState\" IS NULL OR \"TargetState\" IN ({RestoreMapping.TargetStates})");
            table.HasCheckConstraint("ck_restore_attempts_started", "\"Status\" <> 'Running' OR \"StartedAt\" IS NOT NULL");
        });
        builder.Property(attempt => attempt.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(attempt => attempt.TargetState).HasConversion<string>().HasMaxLength(24);
        builder.Property(attempt => attempt.SoftwareVersion).HasMaxLength(64);
        builder.Property(attempt => attempt.ProtocolVersion).HasMaxLength(32);
        builder.Property(attempt => attempt.Platform).HasMaxLength(32);
        builder.Property(attempt => attempt.ProgressStage).HasMaxLength(64);
        builder.Property(attempt => attempt.FailureCode).HasMaxLength(128);
        builder.Ignore(attempt => attempt.IsTerminal);
        builder.HasOne<Agent>().WithMany().HasForeignKey(attempt => new { attempt.AgentId, attempt.TenantId })
            .HasPrincipalKey(agent => new { agent.Id, agent.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(attempt => new { attempt.TenantId, attempt.OperationId, attempt.Number }).IsUnique();
        builder.HasIndex(attempt => new { attempt.TenantId, attempt.AgentId, attempt.Status });
        builder.HasIndex(attempt => attempt.LeaseToken).IsUnique().HasFilter("\"LeaseToken\" IS NOT NULL");
        builder.HasIndex(attempt => attempt.LeaseExpiresAt).HasDatabaseName("ix_restore_attempts_leased").HasFilter("\"Status\" IN ('Leased','Running')");
    }
}

internal sealed class RestoreReplicaPinConfiguration : IEntityTypeConfiguration<RestoreReplicaPin>
{
    public void Configure(EntityTypeBuilder<RestoreReplicaPin> builder)
    {
        BackupMapping.Base(builder, "restore_replica_pins");
        builder.Ignore(pin => pin.IsActive);
        builder.HasOne<BackupReplica>().WithMany().HasForeignKey(pin => new { pin.ReplicaId, pin.TenantId })
            .HasPrincipalKey(replica => new { replica.Id, replica.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(pin => pin.ReplicaId).HasDatabaseName("ix_restore_replica_pins_active").HasFilter("\"ReleasedAt\" IS NULL");
        builder.HasIndex(pin => new { pin.OperationId, pin.Ordinal, pin.TenantId }).IsUnique();
    }
}

internal sealed class RestorePlanPrecheckConfiguration : IEntityTypeConfiguration<RestorePlanPrecheck>
{
    public void Configure(EntityTypeBuilder<RestorePlanPrecheck> builder)
    {
        BackupMapping.Base(builder, "restore_plan_prechecks");
        builder.Property(precheck => precheck.Plan).HasConversion(
            plan => System.Text.Json.JsonSerializer.Serialize(plan, (System.Text.Json.JsonSerializerOptions?)null),
            json => System.Text.Json.JsonSerializer.Deserialize<RestorePlan>(json, (System.Text.Json.JsonSerializerOptions?)null)!)
            .HasColumnType("jsonb").IsRequired();
        builder.Ignore(precheck => precheck.IsSuperseded);
        builder.HasOne<BackupJob>().WithMany().HasForeignKey(precheck => new { precheck.JobId, precheck.TenantId })
            .HasPrincipalKey(job => new { job.Id, job.TenantId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(precheck => new { precheck.TenantId, precheck.JobId, precheck.CreatedAt });
    }
}

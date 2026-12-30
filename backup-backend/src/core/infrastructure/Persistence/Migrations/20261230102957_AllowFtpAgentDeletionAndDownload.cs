using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowFtpAgentDeletionAndDownload : Migration
    {
        private const string NewFunction = """
            CREATE OR REPLACE FUNCTION public.download_replica_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
            DECLARE
                replica backup_replicas%ROWTYPE;
                artifact backup_artifacts%ROWTYPE;
                direct_binding boolean := TG_OP = 'INSERT' OR (OLD."State" = 'Preparing' AND OLD."IsAutomaticReplica");
            BEGIN
                SELECT * INTO artifact FROM backup_artifacts WHERE "Id" = NEW."ArtifactId" AND "TenantId" = NEW."TenantId" FOR NO KEY UPDATE;
                SELECT * INTO replica FROM backup_replicas WHERE "Id" = NEW."ReplicaId" AND "TenantId" = NEW."TenantId" AND "ArtifactId" = NEW."ArtifactId" FOR UPDATE;
                IF replica."Id" IS NULL OR artifact."Id" IS NULL OR replica."Status" NOT IN ('Available', 'DeletePending') OR replica."VerificationState" <> 'Verified'
                   OR replica."Checksum" IS DISTINCT FROM artifact."ArtifactChecksum" OR replica."SizeBytes" IS DISTINCT FROM artifact."SizeBytes"
                   OR artifact."ChecksumAlgorithm" <> 'sha256' OR NEW."Checksum" IS DISTINCT FROM artifact."ArtifactChecksum"
                   OR NEW."SizeBytes" IS DISTINCT FROM artifact."SizeBytes"
                   OR NEW."StorageProvider" IS DISTINCT FROM replica."StorageProvider" OR NEW."StorageTarget" IS DISTINCT FROM replica."StorageTarget"
                   OR NEW."Key" IS DISTINCT FROM replica."Key"
                   OR NEW."AgentId" IS DISTINCT FROM (CASE WHEN replica."ExecutionLocation" = 'Agent' THEN replica."OwningAgentId"
                                                       WHEN direct_binding AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3', 'smb', 'ftp') THEN NEW."AgentId"
                                                       ELSE NULL END)
                   OR (replica."ExecutionLocation" <> 'Agent' AND direct_binding AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3', 'smb', 'ftp') AND NEW."AgentId" IS NULL)
                   OR (TG_OP = 'UPDATE' AND replica."ExecutionLocation" <> 'Backend' AND NOT direct_binding) THEN
                    RAISE EXCEPTION 'An ineligible replica cannot be downloaded.' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END $$;
            """;

        private const string PreviousFunction = """
            CREATE OR REPLACE FUNCTION public.download_replica_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
            DECLARE
                replica backup_replicas%ROWTYPE;
                artifact backup_artifacts%ROWTYPE;
                direct_binding boolean := TG_OP = 'INSERT' OR (OLD."State" = 'Preparing' AND OLD."IsAutomaticReplica");
            BEGIN
                SELECT * INTO artifact FROM backup_artifacts WHERE "Id" = NEW."ArtifactId" AND "TenantId" = NEW."TenantId" FOR NO KEY UPDATE;
                SELECT * INTO replica FROM backup_replicas WHERE "Id" = NEW."ReplicaId" AND "TenantId" = NEW."TenantId" AND "ArtifactId" = NEW."ArtifactId" FOR UPDATE;
                IF replica."Id" IS NULL OR artifact."Id" IS NULL OR replica."Status" NOT IN ('Available', 'DeletePending') OR replica."VerificationState" <> 'Verified'
                   OR replica."Checksum" IS DISTINCT FROM artifact."ArtifactChecksum" OR replica."SizeBytes" IS DISTINCT FROM artifact."SizeBytes"
                   OR artifact."ChecksumAlgorithm" <> 'sha256' OR NEW."Checksum" IS DISTINCT FROM artifact."ArtifactChecksum"
                   OR NEW."SizeBytes" IS DISTINCT FROM artifact."SizeBytes"
                   OR NEW."StorageProvider" IS DISTINCT FROM replica."StorageProvider" OR NEW."StorageTarget" IS DISTINCT FROM replica."StorageTarget"
                   OR NEW."Key" IS DISTINCT FROM replica."Key"
                   OR NEW."AgentId" IS DISTINCT FROM (CASE WHEN replica."ExecutionLocation" = 'Agent' THEN replica."OwningAgentId"
                                                       WHEN direct_binding AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3', 'smb') THEN NEW."AgentId"
                                                       ELSE NULL END)
                   OR (replica."ExecutionLocation" <> 'Agent' AND direct_binding AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3', 'smb') AND NEW."AgentId" IS NULL)
                   OR (TG_OP = 'UPDATE' AND replica."ExecutionLocation" <> 'Backend' AND NOT direct_binding) THEN
                    RAISE EXCEPTION 'An ineligible replica cannot be downloaded.' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(NewFunction);

            migrationBuilder.DropIndex(
                name: "ix_backup_replicas_external_agent_deletions",
                table: "backup_replicas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_replica_completion",
                table: "backup_replicas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_replica_executor",
                table: "backup_replicas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_replica_lifecycle",
                table: "backup_replicas");

            migrationBuilder.CreateIndex(
                name: "ix_backup_replicas_external_agent_deletions",
                table: "backup_replicas",
                columns: new[] { "TenantId", "DeleteAfter" },
                filter: "\"ExecutionLocation\" = 'Backend' AND \"StorageProvider\" IN ('sftp','google-drive','smb','ftp') AND \"Status\" = 'Deleting'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_replica_completion",
                table: "backup_replicas",
                sql: "(\"DeleteCompletionToken\" IS NULL AND \"DeleteCompletionAbsenceVerified\" IS NULL AND \"DeleteCompletionFailureCode\" IS NULL) OR ((\"ExecutionLocation\" = 'Agent' OR (\"ExecutionLocation\" = 'Backend' AND \"StorageProvider\" IN ('sftp','google-drive','smb','ftp') AND \"DeleteAgentId\" IS NOT NULL)) AND \"DeleteOperationId\" IS NOT NULL AND \"DeleteCompletionToken\" IS NOT NULL AND \"DeleteCompletionAbsenceVerified\" IS NOT NULL AND ((\"Status\" = 'Deleted' AND \"DeleteCompletionAbsenceVerified\" AND \"DeleteCompletionFailureCode\" IS NULL) OR (\"Status\" = 'DeleteFailed' AND NOT \"DeleteCompletionAbsenceVerified\" AND \"DeleteCompletionFailureCode\" = \"DeleteFailureCode\")))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_replica_executor",
                table: "backup_replicas",
                sql: "(\"DeleteAgentId\" IS NULL OR \"DeleteAgentId\" <> '00000000-0000-0000-0000-000000000000'::uuid) AND ((\"ExecutionLocation\" = 'Backend' AND \"OwningAgentId\" IS NULL AND (\"StorageProvider\" IN ('sftp','google-drive','smb','ftp') OR (\"DeleteOperationId\" IS NULL AND \"DeleteCompletionToken\" IS NULL AND \"DeleteAgentId\" IS NULL))) OR (\"ExecutionLocation\" = 'Agent' AND \"StorageProvider\" = 'local' AND \"OwningAgentId\" IS NOT NULL AND \"OwningAgentId\" <> '00000000-0000-0000-0000-000000000000'::uuid))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_replica_lifecycle",
                table: "backup_replicas",
                sql: "(\"DeleteReason\" IS NULL OR \"DeleteReason\" IN ('RetentionExpired','Manual','PlanExpired','TenantDeleted')) AND (\"DeleteRequestedByUserId\" IS NULL OR \"DeleteReason\" = 'Manual') AND ((\"Status\" IN ('Available','Quarantined') AND \"DeleteRequestedAt\" IS NULL AND \"DeleteReason\" IS NULL AND \"DeleteAfter\" IS NULL AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteFailureCode\" IS NULL AND \"DeletedAt\" IS NULL AND \"DeleteAttempts\" = 0) OR (\"Status\" = 'DeletePending' AND \"DeleteRequestedAt\" IS NOT NULL AND \"DeleteReason\" IS NOT NULL AND \"DeleteAfter\" IS NOT NULL AND \"DeleteAfter\" >= \"DeleteRequestedAt\" AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteFailureCode\" IS NULL AND \"DeletedAt\" IS NULL AND \"DeleteAttempts\" = 0) OR (\"Status\" = 'Deleting' AND \"DeleteRequestedAt\" IS NOT NULL AND \"DeleteReason\" IS NOT NULL AND \"DeleteAfter\" IS NOT NULL AND \"DeletedAt\" IS NULL AND ((\"DeleteLeaseToken\" IS NOT NULL AND \"DeleteLeaseOwner\" IS NOT NULL AND \"DeleteLeaseExpiresAt\" IS NOT NULL AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteAttempts\" >= 1 AND (\"ExecutionLocation\" = 'Backend' OR (\"DeleteOperationId\" IS NOT NULL AND \"DeleteFailureCode\" IS NULL))) OR ((\"ExecutionLocation\" = 'Agent' OR (\"ExecutionLocation\" = 'Backend' AND \"StorageProvider\" IN ('sftp','google-drive','smb','ftp'))) AND \"DeleteOperationId\" IS NOT NULL AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteNextAttemptAt\" IS NOT NULL AND \"DeleteFailureCode\" = 'agent_unavailable' AND \"DeleteAttempts\" >= 0))) OR (\"Status\" = 'DeleteFailed' AND \"DeleteRequestedAt\" IS NOT NULL AND \"DeleteReason\" IS NOT NULL AND \"DeleteAfter\" IS NOT NULL AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteFailureCode\" IS NOT NULL AND \"DeletedAt\" IS NULL AND (\"DeleteAttempts\" >= 1 OR (\"DeleteAttempts\" = 0 AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteFailureCode\" IN ('agent_unavailable','agent_revoked') AND (\"ExecutionLocation\" = 'Agent' OR (\"ExecutionLocation\" = 'Backend' AND \"StorageProvider\" IN ('sftp','google-drive','smb','ftp')))))) OR (\"Status\" = 'Deleted' AND \"DeleteRequestedAt\" IS NOT NULL AND \"DeleteReason\" IS NOT NULL AND \"DeletedAt\" IS NOT NULL AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteFailureCode\" IS NULL AND \"DeleteAttempts\" >= 1))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PreviousFunction);

            migrationBuilder.DropIndex(
                name: "ix_backup_replicas_external_agent_deletions",
                table: "backup_replicas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_replica_completion",
                table: "backup_replicas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_replica_executor",
                table: "backup_replicas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_replica_lifecycle",
                table: "backup_replicas");

            migrationBuilder.CreateIndex(
                name: "ix_backup_replicas_external_agent_deletions",
                table: "backup_replicas",
                columns: new[] { "TenantId", "DeleteAfter" },
                filter: "\"ExecutionLocation\" = 'Backend' AND \"StorageProvider\" IN ('sftp','google-drive','smb') AND \"Status\" = 'Deleting'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_replica_completion",
                table: "backup_replicas",
                sql: "(\"DeleteCompletionToken\" IS NULL AND \"DeleteCompletionAbsenceVerified\" IS NULL AND \"DeleteCompletionFailureCode\" IS NULL) OR ((\"ExecutionLocation\" = 'Agent' OR (\"ExecutionLocation\" = 'Backend' AND \"StorageProvider\" IN ('sftp','google-drive','smb') AND \"DeleteAgentId\" IS NOT NULL)) AND \"DeleteOperationId\" IS NOT NULL AND \"DeleteCompletionToken\" IS NOT NULL AND \"DeleteCompletionAbsenceVerified\" IS NOT NULL AND ((\"Status\" = 'Deleted' AND \"DeleteCompletionAbsenceVerified\" AND \"DeleteCompletionFailureCode\" IS NULL) OR (\"Status\" = 'DeleteFailed' AND NOT \"DeleteCompletionAbsenceVerified\" AND \"DeleteCompletionFailureCode\" = \"DeleteFailureCode\")))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_replica_executor",
                table: "backup_replicas",
                sql: "(\"DeleteAgentId\" IS NULL OR \"DeleteAgentId\" <> '00000000-0000-0000-0000-000000000000'::uuid) AND ((\"ExecutionLocation\" = 'Backend' AND \"OwningAgentId\" IS NULL AND (\"StorageProvider\" IN ('sftp','google-drive','smb') OR (\"DeleteOperationId\" IS NULL AND \"DeleteCompletionToken\" IS NULL AND \"DeleteAgentId\" IS NULL))) OR (\"ExecutionLocation\" = 'Agent' AND \"StorageProvider\" = 'local' AND \"OwningAgentId\" IS NOT NULL AND \"OwningAgentId\" <> '00000000-0000-0000-0000-000000000000'::uuid))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_replica_lifecycle",
                table: "backup_replicas",
                sql: "(\"DeleteReason\" IS NULL OR \"DeleteReason\" IN ('RetentionExpired','Manual','PlanExpired','TenantDeleted')) AND (\"DeleteRequestedByUserId\" IS NULL OR \"DeleteReason\" = 'Manual') AND ((\"Status\" IN ('Available','Quarantined') AND \"DeleteRequestedAt\" IS NULL AND \"DeleteReason\" IS NULL AND \"DeleteAfter\" IS NULL AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteFailureCode\" IS NULL AND \"DeletedAt\" IS NULL AND \"DeleteAttempts\" = 0) OR (\"Status\" = 'DeletePending' AND \"DeleteRequestedAt\" IS NOT NULL AND \"DeleteReason\" IS NOT NULL AND \"DeleteAfter\" IS NOT NULL AND \"DeleteAfter\" >= \"DeleteRequestedAt\" AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteFailureCode\" IS NULL AND \"DeletedAt\" IS NULL AND \"DeleteAttempts\" = 0) OR (\"Status\" = 'Deleting' AND \"DeleteRequestedAt\" IS NOT NULL AND \"DeleteReason\" IS NOT NULL AND \"DeleteAfter\" IS NOT NULL AND \"DeletedAt\" IS NULL AND ((\"DeleteLeaseToken\" IS NOT NULL AND \"DeleteLeaseOwner\" IS NOT NULL AND \"DeleteLeaseExpiresAt\" IS NOT NULL AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteAttempts\" >= 1 AND (\"ExecutionLocation\" = 'Backend' OR (\"DeleteOperationId\" IS NOT NULL AND \"DeleteFailureCode\" IS NULL))) OR ((\"ExecutionLocation\" = 'Agent' OR (\"ExecutionLocation\" = 'Backend' AND \"StorageProvider\" IN ('sftp','google-drive','smb'))) AND \"DeleteOperationId\" IS NOT NULL AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteNextAttemptAt\" IS NOT NULL AND \"DeleteFailureCode\" = 'agent_unavailable' AND \"DeleteAttempts\" >= 0))) OR (\"Status\" = 'DeleteFailed' AND \"DeleteRequestedAt\" IS NOT NULL AND \"DeleteReason\" IS NOT NULL AND \"DeleteAfter\" IS NOT NULL AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteFailureCode\" IS NOT NULL AND \"DeletedAt\" IS NULL AND (\"DeleteAttempts\" >= 1 OR (\"DeleteAttempts\" = 0 AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteFailureCode\" IN ('agent_unavailable','agent_revoked') AND (\"ExecutionLocation\" = 'Agent' OR (\"ExecutionLocation\" = 'Backend' AND \"StorageProvider\" IN ('sftp','google-drive','smb')))))) OR (\"Status\" = 'Deleted' AND \"DeleteRequestedAt\" IS NOT NULL AND \"DeleteReason\" IS NOT NULL AND \"DeletedAt\" IS NOT NULL AND \"DeleteLeaseToken\" IS NULL AND \"DeleteLeaseOwner\" IS NULL AND \"DeleteLeaseExpiresAt\" IS NULL AND \"DeleteNextAttemptAt\" IS NULL AND \"DeleteFailureCode\" IS NULL AND \"DeleteAttempts\" >= 1))");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DownloadReplicaGuardAllowsDeletePending : Migration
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
                                                       WHEN direct_binding AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3') THEN NEW."AgentId"
                                                       ELSE NULL END)
                   OR (replica."ExecutionLocation" <> 'Agent' AND direct_binding AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3') AND NEW."AgentId" IS NULL)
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
                IF replica."Id" IS NULL OR artifact."Id" IS NULL OR replica."Status" <> 'Available' OR replica."VerificationState" <> 'Verified'
                   OR replica."Checksum" IS DISTINCT FROM artifact."ArtifactChecksum" OR replica."SizeBytes" IS DISTINCT FROM artifact."SizeBytes"
                   OR artifact."ChecksumAlgorithm" <> 'sha256' OR NEW."Checksum" IS DISTINCT FROM artifact."ArtifactChecksum"
                   OR NEW."SizeBytes" IS DISTINCT FROM artifact."SizeBytes"
                   OR NEW."StorageProvider" IS DISTINCT FROM replica."StorageProvider" OR NEW."StorageTarget" IS DISTINCT FROM replica."StorageTarget"
                   OR NEW."Key" IS DISTINCT FROM replica."Key"
                   OR NEW."AgentId" IS DISTINCT FROM (CASE WHEN replica."ExecutionLocation" = 'Agent' THEN replica."OwningAgentId"
                                                       WHEN direct_binding AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3') THEN NEW."AgentId"
                                                       ELSE NULL END)
                   OR (replica."ExecutionLocation" <> 'Agent' AND direct_binding AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3') AND NEW."AgentId" IS NULL)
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PreviousFunction);
        }
    }
}

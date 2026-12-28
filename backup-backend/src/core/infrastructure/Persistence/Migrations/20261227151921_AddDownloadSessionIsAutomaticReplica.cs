using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDownloadSessionIsAutomaticReplica : Migration
    {
        private const string GuardedFunction = """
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

        private const string OriginalFunction = """
            CREATE OR REPLACE FUNCTION public.download_replica_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
            DECLARE
                replica backup_replicas%ROWTYPE;
                artifact backup_artifacts%ROWTYPE;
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
                                                       WHEN TG_OP = 'INSERT' AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3') THEN NEW."AgentId"
                                                       ELSE NULL END)
                   OR (replica."ExecutionLocation" <> 'Agent' AND TG_OP = 'INSERT' AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3') AND NEW."AgentId" IS NULL)
                   OR (TG_OP = 'UPDATE' AND replica."ExecutionLocation" <> 'Backend') THEN
                    RAISE EXCEPTION 'An ineligible replica cannot be downloaded.' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END $$;
            """;

        private const string LifecycleFunction = """
            CREATE OR REPLACE FUNCTION public.download_lifecycle_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
            BEGIN
                IF OLD."ReleasedAt" IS NOT NULL OR NEW."ArtifactId" <> OLD."ArtifactId"
                   OR NEW."TenantId" <> OLD."TenantId" OR NEW."UserId" <> OLD."UserId" OR NEW."ExpiresAt" < OLD."ExpiresAt"
                   OR NEW."Checksum" IS DISTINCT FROM OLD."Checksum" OR NEW."SizeBytes" IS DISTINCT FROM OLD."SizeBytes"
                   OR ((OLD."ExpiresAt" <= clock_timestamp() OR OLD."LeaseExpiresAt" <= clock_timestamp()) AND NEW."ReleasedAt" IS NULL) THEN
                    RAISE EXCEPTION 'A released or expired download cannot reacquire its hold.' USING ERRCODE = '23514';
                END IF;
                IF NEW."ReplicaId" IS DISTINCT FROM OLD."ReplicaId" THEN
                    IF OLD."State" = 'Preparing' AND OLD."IsAutomaticReplica" THEN
                        IF OLD."TransferredBytes" <> 0 OR NEW."TransferredBytes" <> 0 OR NEW."State" NOT IN ('Preparing', 'Ready') OR NEW."ReleasedAt" IS NOT NULL
                           OR NEW."LeaseOwner" IS NOT NULL OR NEW."LeaseExpiresAt" IS NOT NULL
                           OR NEW."ExpiresAt" IS DISTINCT FROM OLD."ExpiresAt" OR NEW."Filename" IS DISTINCT FROM OLD."Filename"
                           OR NEW."CreatedAt" IS DISTINCT FROM OLD."CreatedAt" THEN
                            RAISE EXCEPTION 'A download source can change only before transfer under its live lease.' USING ERRCODE = '23514';
                        END IF;
                    ELSIF OLD."State" NOT IN ('Ready', 'Streaming') OR NEW."State" IS DISTINCT FROM OLD."State"
                          OR OLD."TransferredBytes" <> 0 OR NEW."TransferredBytes" <> 0 OR NEW."ReleasedAt" IS NOT NULL
                          OR NEW."ExpiresAt" IS DISTINCT FROM OLD."ExpiresAt" OR NEW."Filename" IS DISTINCT FROM OLD."Filename"
                          OR NEW."CreatedAt" IS DISTINCT FROM OLD."CreatedAt"
                          OR NEW."LeaseOwner" IS DISTINCT FROM OLD."LeaseOwner" OR NEW."LeaseExpiresAt" IS DISTINCT FROM OLD."LeaseExpiresAt" THEN
                        RAISE EXCEPTION 'A download source can change only before transfer under its live lease.' USING ERRCODE = '23514';
                    END IF;
                END IF;
                RETURN NEW;
            END $$;
            """;

        private const string OriginalLifecycleFunction = """
            CREATE OR REPLACE FUNCTION public.download_lifecycle_guard() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
            BEGIN
                IF OLD."ReleasedAt" IS NOT NULL OR NEW."ArtifactId" <> OLD."ArtifactId"
                   OR NEW."TenantId" <> OLD."TenantId" OR NEW."UserId" <> OLD."UserId" OR NEW."ExpiresAt" < OLD."ExpiresAt"
                   OR NEW."Checksum" IS DISTINCT FROM OLD."Checksum" OR NEW."SizeBytes" IS DISTINCT FROM OLD."SizeBytes"
                   OR ((OLD."ExpiresAt" <= clock_timestamp() OR OLD."LeaseExpiresAt" <= clock_timestamp()) AND NEW."ReleasedAt" IS NULL) THEN
                    RAISE EXCEPTION 'A released or expired download cannot reacquire its hold.' USING ERRCODE = '23514';
                END IF;
                IF NEW."ReplicaId" IS DISTINCT FROM OLD."ReplicaId" AND
                   (OLD."State" NOT IN ('Ready', 'Streaming') OR NEW."State" IS DISTINCT FROM OLD."State"
                    OR OLD."TransferredBytes" <> 0 OR NEW."TransferredBytes" <> 0 OR NEW."ReleasedAt" IS NOT NULL
                    OR NEW."ExpiresAt" IS DISTINCT FROM OLD."ExpiresAt" OR NEW."Filename" IS DISTINCT FROM OLD."Filename"
                    OR NEW."CreatedAt" IS DISTINCT FROM OLD."CreatedAt"
                    OR NEW."LeaseOwner" IS DISTINCT FROM OLD."LeaseOwner" OR NEW."LeaseExpiresAt" IS DISTINCT FROM OLD."LeaseExpiresAt") THEN
                    RAISE EXCEPTION 'A download source can change only before transfer under its live lease.' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsAutomaticReplica",
                table: "download_sessions",
                type: "boolean",
                nullable: false,
                defaultValue: false);
            migrationBuilder.Sql(GuardedFunction);
            migrationBuilder.Sql(LifecycleFunction);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(OriginalFunction);
            migrationBuilder.Sql(OriginalLifecycleFunction);
            migrationBuilder.DropColumn(
                name: "IsAutomaticReplica",
                table: "download_sessions");
        }
    }
}

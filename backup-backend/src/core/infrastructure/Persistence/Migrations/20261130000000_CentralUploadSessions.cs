using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261130000000_CentralUploadSessions")]
public sealed class CentralUploadSessions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE quota_reservations ADD COLUMN "TrackingOnly" boolean NOT NULL DEFAULT false;
        CREATE UNIQUE INDEX ux_central_upload_attempt_identity ON backup_run_attempts ("Id", "TenantId", "RunId");
        CREATE UNIQUE INDEX ux_central_upload_reservation_identity ON quota_reservations ("RunId", "TenantId");
        CREATE TABLE central_upload_sessions (
            "Id" uuid PRIMARY KEY,
            "TenantId" uuid NOT NULL REFERENCES tenants("Id") ON DELETE RESTRICT,
            "AttemptId" uuid NOT NULL,
            "ReservationId" uuid NOT NULL,
            "State" text NOT NULL CHECK ("State" IN ('Open', 'Publishing', 'Published', 'Aborted', 'Expired')),
            "TemporaryKey" text NOT NULL,
            "FinalKey" text NOT NULL,
            "BytesWritten" bigint NOT NULL DEFAULT 0 CHECK ("BytesWritten" >= 0),
            "Checksum" text NULL,
            "SizeBytes" bigint NULL,
            "LeaseUntil" timestamptz NOT NULL,
            "CreatedAt" timestamptz NOT NULL,
            "UpdatedAt" timestamptz NOT NULL,
            CONSTRAINT fk_central_upload_attempt FOREIGN KEY ("AttemptId", "TenantId", "ReservationId")
                REFERENCES backup_run_attempts ("Id", "TenantId", "RunId") ON DELETE RESTRICT,
            CONSTRAINT fk_central_upload_reservation FOREIGN KEY ("ReservationId", "TenantId")
                REFERENCES quota_reservations ("RunId", "TenantId") ON DELETE RESTRICT,
            CONSTRAINT ck_central_upload_evidence CHECK (
                ("State" = 'Published' AND "SizeBytes" IS NOT NULL AND "SizeBytes" > 0 AND "Checksum" IS NOT NULL AND "Checksum" ~ '^[0-9a-f]{64}$') OR
                ("State" <> 'Published' AND "SizeBytes" IS NULL AND "Checksum" IS NULL))
        );
        CREATE UNIQUE INDEX ux_central_upload_active_reservation ON central_upload_sessions ("ReservationId")
            WHERE "State" IN ('Open', 'Publishing');
        CREATE UNIQUE INDEX ux_central_upload_published_attempt ON central_upload_sessions ("AttemptId")
            WHERE "State" = 'Published';
        CREATE INDEX ix_central_upload_recovery ON central_upload_sessions ("LeaseUntil")
            WHERE "State" IN ('Open', 'Publishing');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM central_upload_sessions) THEN
                RAISE EXCEPTION 'Cannot remove central upload sessions while they contain data';
            END IF;
            DROP TABLE central_upload_sessions;
            DROP INDEX ux_central_upload_attempt_identity;
            DROP INDEX ux_central_upload_reservation_identity;
            ALTER TABLE quota_reservations DROP COLUMN "TrackingOnly";
        END $$;
        """);
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BackupCapacityAccounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "backup_capacity_counters",
                columns: table => new
                {
                    Scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Held = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_capacity_counters", x => new { x.Scope, x.TenantId, x.AgentId });
                    table.CheckConstraint("ck_backup_capacity_counters_held", "\"Held\" >= 0");
                    table.CheckConstraint("ck_backup_capacity_counters_scope", "(\"Scope\" = 'global' AND \"TenantId\" = '00000000-0000-0000-0000-000000000000'::uuid AND \"AgentId\" = '00000000-0000-0000-0000-000000000000'::uuid) OR (\"Scope\" = 'tenant' AND \"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"AgentId\" = '00000000-0000-0000-0000-000000000000'::uuid) OR (\"Scope\" = 'agent' AND \"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"AgentId\" <> '00000000-0000-0000-0000-000000000000'::uuid)");
                });

            migrationBuilder.CreateTable(
                name: "backup_capacity_reservations",
                columns: table => new
                {
                    AttemptId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_capacity_reservations", x => x.AttemptId);
                    table.CheckConstraint("ck_backup_capacity_reservations_ids", "\"AttemptId\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"AgentId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_backup_capacity_reservations_backup_run_attempts_AttemptId_~",
                        columns: x => new { x.AttemptId, x.TenantId },
                        principalTable: "backup_run_attempts",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_backup_capacity_reservations_AttemptId_TenantId",
                table: "backup_capacity_reservations",
                columns: new[] { "AttemptId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_backup_capacity_reservations_TenantId_AgentId",
                table: "backup_capacity_reservations",
                columns: new[] { "TenantId", "AgentId" });

            migrationBuilder.Sql("""
                CREATE INDEX ix_backup_run_attempts_capacity_lease ON public.backup_run_attempts ("LeaseExpiresAt") WHERE "Status" IN (2, 3);

                CREATE OR REPLACE FUNCTION public.backup_capacity_reservation_account()
                 RETURNS trigger
                 LANGUAGE plpgsql
                AS $function$
                DECLARE
                    delta integer := CASE WHEN TG_OP = 'INSERT' THEN 1 ELSE -1 END;
                    target_tenant uuid := CASE WHEN TG_OP = 'INSERT' THEN NEW."TenantId" ELSE OLD."TenantId" END;
                    target_agent uuid := CASE WHEN TG_OP = 'INSERT' THEN NEW."AgentId" ELSE OLD."AgentId" END;
                    no_scope uuid := '00000000-0000-0000-0000-000000000000';
                BEGIN
                    INSERT INTO public.backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
                    VALUES ('global', no_scope, no_scope, 0, now()) ON CONFLICT ("Scope", "TenantId", "AgentId") DO NOTHING;
                    UPDATE public.backup_capacity_counters SET "Held" = GREATEST("Held" + delta, 0), "UpdatedAt" = now()
                    WHERE "Scope" = 'global' AND "TenantId" = no_scope AND "AgentId" = no_scope;
                    INSERT INTO public.backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
                    VALUES ('tenant', target_tenant, no_scope, 0, now()) ON CONFLICT ("Scope", "TenantId", "AgentId") DO NOTHING;
                    UPDATE public.backup_capacity_counters SET "Held" = GREATEST("Held" + delta, 0), "UpdatedAt" = now()
                    WHERE "Scope" = 'tenant' AND "TenantId" = target_tenant AND "AgentId" = no_scope;
                    INSERT INTO public.backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
                    VALUES ('agent', target_tenant, target_agent, 0, now()) ON CONFLICT ("Scope", "TenantId", "AgentId") DO NOTHING;
                    UPDATE public.backup_capacity_counters SET "Held" = GREATEST("Held" + delta, 0), "UpdatedAt" = now()
                    WHERE "Scope" = 'agent' AND "TenantId" = target_tenant AND "AgentId" = target_agent;
                    RETURN NULL;
                END
                $function$;

                CREATE TRIGGER trg_backup_capacity_reservation
                AFTER INSERT OR DELETE ON public.backup_capacity_reservations
                FOR EACH ROW EXECUTE FUNCTION public.backup_capacity_reservation_account();

                CREATE OR REPLACE FUNCTION public.backup_attempt_capacity()
                 RETURNS trigger
                 LANGUAGE plpgsql
                AS $function$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        IF NEW."Status" IN (2, 3) THEN
                            INSERT INTO public.backup_capacity_reservations ("AttemptId", "TenantId", "AgentId", "ReservedAt")
                            VALUES (NEW."Id", NEW."TenantId", NEW."AgentId", now()) ON CONFLICT ("AttemptId") DO NOTHING;
                        END IF;
                    ELSIF NEW."Status" IS DISTINCT FROM OLD."Status" THEN
                        IF NEW."Status" IN (2, 3) THEN
                            IF OLD."Status" NOT IN (2, 3) THEN
                                INSERT INTO public.backup_capacity_reservations ("AttemptId", "TenantId", "AgentId", "ReservedAt")
                                VALUES (NEW."Id", NEW."TenantId", NEW."AgentId", now()) ON CONFLICT ("AttemptId") DO NOTHING;
                            END IF;
                        ELSE
                            DELETE FROM public.backup_capacity_reservations WHERE "AttemptId" = NEW."Id";
                        END IF;
                    END IF;
                    RETURN NULL;
                END
                $function$;

                CREATE TRIGGER trg_backup_attempt_capacity
                AFTER INSERT OR UPDATE OF "Status" ON public.backup_run_attempts
                FOR EACH ROW EXECUTE FUNCTION public.backup_attempt_capacity();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP TRIGGER IF EXISTS trg_backup_attempt_capacity ON public.backup_run_attempts; DROP TRIGGER IF EXISTS trg_backup_capacity_reservation ON public.backup_capacity_reservations; DROP FUNCTION IF EXISTS public.backup_attempt_capacity(); DROP FUNCTION IF EXISTS public.backup_capacity_reservation_account(); DROP INDEX IF EXISTS public.ix_backup_run_attempts_capacity_lease;""");
            migrationBuilder.DropTable(
                name: "backup_capacity_counters");

            migrationBuilder.DropTable(
                name: "backup_capacity_reservations");
        }
    }
}

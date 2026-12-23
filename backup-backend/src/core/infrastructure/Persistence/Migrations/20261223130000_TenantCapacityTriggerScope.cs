using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261223130000_TenantCapacityTriggerScope")]
    public partial class TenantCapacityTriggerScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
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
                    BEGIN
                        INSERT INTO public.backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
                        VALUES ('global', no_scope, no_scope, 0, now()) ON CONFLICT ("Scope", "TenantId", "AgentId") DO NOTHING;
                        UPDATE public.backup_capacity_counters SET "Held" = GREATEST("Held" + delta, 0), "UpdatedAt" = now()
                        WHERE "Scope" = 'global' AND "TenantId" = no_scope AND "AgentId" = no_scope;
                        IF NOT FOUND THEN
                            RAISE EXCEPTION 'The global capacity counter could not be updated; capacity reservation changes must run as a platform operation.';
                        END IF;
                    EXCEPTION WHEN insufficient_privilege THEN
                        RAISE EXCEPTION 'The global capacity counter is not writable in this session; capacity reservation changes must run as a platform operation.';
                    END;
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
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}

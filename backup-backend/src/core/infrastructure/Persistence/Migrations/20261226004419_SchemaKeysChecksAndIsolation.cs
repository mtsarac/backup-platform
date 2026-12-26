using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SchemaKeysChecksAndIsolation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DatabaseSessionSettings.MigrationPlatformScopeSql);

            migrationBuilder.DropForeignKey(
                name: "FK_download_sessions_backup_shares_ShareId",
                table: "download_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_storage_capacity_snapshots_storage_connections_ConnectionId",
                table: "storage_capacity_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_storage_connections_TenantId",
                table: "storage_connections");

            migrationBuilder.DropIndex(
                name: "IX_storage_capacity_tasks_TenantId",
                table: "storage_capacity_tasks");

            migrationBuilder.DropIndex(
                name: "IX_storage_capacity_snapshots_ConnectionId",
                table: "storage_capacity_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_storage_capacity_snapshots_TenantId",
                table: "storage_capacity_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_restore_plan_prechecks_TenantId",
                table: "restore_plan_prechecks");

            migrationBuilder.DropIndex(
                name: "IX_restore_parts_TenantId",
                table: "restore_parts");

            migrationBuilder.DropIndex(
                name: "IX_restore_operations_TenantId",
                table: "restore_operations");

            migrationBuilder.DropIndex(
                name: "IX_restore_attempts_TenantId",
                table: "restore_attempts");

            migrationBuilder.DropIndex(
                name: "IX_replica_repair_refusals_TenantId",
                table: "replica_repair_refusals");

            migrationBuilder.DropIndex(
                name: "IX_recovery_codes_UserId",
                table: "recovery_codes");

            migrationBuilder.DropIndex(
                name: "IX_notification_deliveries_TenantId",
                table: "notification_deliveries");

            migrationBuilder.DropIndex(
                name: "IX_notification_conditions_TenantId",
                table: "notification_conditions");

            migrationBuilder.DropIndex(
                name: "IX_notification_channels_TenantId",
                table: "notification_channels");

            migrationBuilder.DropIndex(
                name: "IX_download_sessions_ShareId",
                table: "download_sessions");

            migrationBuilder.DropIndex(
                name: "IX_download_sessions_TenantId",
                table: "download_sessions");

            migrationBuilder.DropIndex(
                name: "IX_backup_shares_TenantId",
                table: "backup_shares");

            migrationBuilder.DropIndex(
                name: "IX_backup_schedule_occurrences_TenantId",
                table: "backup_schedule_occurrences");

            migrationBuilder.DropIndex(
                name: "IX_backup_runs_TenantId",
                table: "backup_runs");

            migrationBuilder.DropIndex(
                name: "IX_backup_run_attempts_TenantId",
                table: "backup_run_attempts");

            migrationBuilder.DropIndex(
                name: "IX_backup_replicas_TenantId",
                table: "backup_replicas");

            migrationBuilder.DropIndex(
                name: "IX_backup_lifecycle_facts_TenantId",
                table: "backup_lifecycle_facts");

            migrationBuilder.DropIndex(
                name: "IX_backup_jobs_TenantId",
                table: "backup_jobs");

            migrationBuilder.DropIndex(
                name: "IX_backup_destination_outcomes_TenantId",
                table: "backup_destination_outcomes");

            migrationBuilder.DropIndex(
                name: "IX_backup_chains_TenantId",
                table: "backup_chains");

            migrationBuilder.DropIndex(
                name: "IX_backup_artifacts_TenantId",
                table: "backup_artifacts");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_bandwidth_profiles_Id_TenantId",
                table: "bandwidth_profiles",
                columns: new[] { "Id", "TenantId" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_upload_bandwidth_limits_scope",
                table: "upload_bandwidth_limits",
                sql: "\"Scope\" IN ('Tenant','Agent','Job')");

            migrationBuilder.CreateIndex(
                name: "IX_storage_capacity_snapshots_ConnectionId_TenantId",
                table: "storage_capacity_snapshots",
                columns: new[] { "ConnectionId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_download_sessions_ShareId_TenantId",
                table: "download_sessions",
                columns: new[] { "ShareId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_bandwidth_profile_assignments_ProfileId_TenantId",
                table: "bandwidth_profile_assignments",
                columns: new[] { "ProfileId", "TenantId" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_bandwidth_profile_assignments_scope",
                table: "bandwidth_profile_assignments",
                sql: "\"Scope\" IN ('Tenant','Agent','Job')");

            migrationBuilder.CreateIndex(
                name: "ix_backup_runs_last_success",
                table: "backup_runs",
                columns: new[] { "TenantId", "JobId", "CompletedAt" },
                filter: "\"Status\" = 4");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_runs_size_anomaly_status",
                table: "backup_runs",
                sql: "\"SizeAnomalyStatus\" IS NULL OR \"SizeAnomalyStatus\" IN ('BaselinePending','Normal','SizeAnomalyWarning')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_destination_outcomes_execution_location",
                table: "backup_destination_outcomes",
                sql: "\"ExecutionLocation\" IN ('Backend','Agent')");

            migrationBuilder.CreateIndex(
                name: "IX_backup_chains_JobId_TenantId",
                table: "backup_chains",
                columns: new[] { "JobId", "TenantId" });

            migrationBuilder.AddForeignKey(
                name: "FK_backup_chains_backup_jobs_JobId_TenantId",
                table: "backup_chains",
                columns: new[] { "JobId", "TenantId" },
                principalTable: "backup_jobs",
                principalColumns: new[] { "Id", "TenantId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_bandwidth_profile_assignments_bandwidth_profiles_ProfileId_~",
                table: "bandwidth_profile_assignments",
                columns: new[] { "ProfileId", "TenantId" },
                principalTable: "bandwidth_profiles",
                principalColumns: new[] { "Id", "TenantId" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_download_sessions_backup_shares_ShareId_TenantId",
                table: "download_sessions",
                columns: new[] { "ShareId", "TenantId" },
                principalTable: "backup_shares",
                principalColumns: new[] { "Id", "TenantId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_storage_capacity_snapshots_storage_connections_ConnectionId~",
                table: "storage_capacity_snapshots",
                columns: new[] { "ConnectionId", "TenantId" },
                principalTable: "storage_connections",
                principalColumns: new[] { "Id", "TenantId" },
                onDelete: ReferentialAction.Cascade);
            migrationBuilder.Sql("""
                ALTER TABLE public."backup_chains" ADD CONSTRAINT "FK_backup_chains_agents_AgentId_TenantId"
                    FOREIGN KEY ("AgentId", "TenantId") REFERENCES public."agents" ("Id", "TenantId") ON DELETE RESTRICT;
                ALTER TABLE public."backup_replicas" ADD CONSTRAINT "FK_backup_replicas_agents_OwningAgentId_TenantId"
                    FOREIGN KEY ("OwningAgentId", "TenantId") REFERENCES public."agents" ("Id", "TenantId") ON DELETE RESTRICT;
                ALTER TABLE public."backup_destination_outcomes" ADD CONSTRAINT "FK_backup_destination_outcomes_backup_runs_RunId_TenantId"
                    FOREIGN KEY ("RunId", "TenantId") REFERENCES public."backup_runs" ("Id", "TenantId") ON DELETE RESTRICT;
                """);
            foreach (var statement in TenantPolicyConvention.EnableStatements("transfer_schedule_windows"))
                migrationBuilder.Sql(statement);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE public."backup_destination_outcomes" DROP CONSTRAINT "FK_backup_destination_outcomes_backup_runs_RunId_TenantId";
                ALTER TABLE public."backup_replicas" DROP CONSTRAINT "FK_backup_replicas_agents_OwningAgentId_TenantId";
                ALTER TABLE public."backup_chains" DROP CONSTRAINT "FK_backup_chains_agents_AgentId_TenantId";
                """);
            foreach (var statement in TenantPolicyConvention.DisableStatements("transfer_schedule_windows"))
                migrationBuilder.Sql(statement);

            migrationBuilder.DropForeignKey(
                name: "FK_backup_chains_backup_jobs_JobId_TenantId",
                table: "backup_chains");

            migrationBuilder.DropForeignKey(
                name: "FK_bandwidth_profile_assignments_bandwidth_profiles_ProfileId_~",
                table: "bandwidth_profile_assignments");

            migrationBuilder.DropForeignKey(
                name: "FK_download_sessions_backup_shares_ShareId_TenantId",
                table: "download_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_storage_capacity_snapshots_storage_connections_ConnectionId~",
                table: "storage_capacity_snapshots");

            migrationBuilder.DropCheckConstraint(
                name: "ck_upload_bandwidth_limits_scope",
                table: "upload_bandwidth_limits");

            migrationBuilder.DropIndex(
                name: "IX_storage_capacity_snapshots_ConnectionId_TenantId",
                table: "storage_capacity_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_download_sessions_ShareId_TenantId",
                table: "download_sessions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_bandwidth_profiles_Id_TenantId",
                table: "bandwidth_profiles");

            migrationBuilder.DropIndex(
                name: "IX_bandwidth_profile_assignments_ProfileId_TenantId",
                table: "bandwidth_profile_assignments");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bandwidth_profile_assignments_scope",
                table: "bandwidth_profile_assignments");

            migrationBuilder.DropIndex(
                name: "ix_backup_runs_last_success",
                table: "backup_runs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_runs_size_anomaly_status",
                table: "backup_runs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_destination_outcomes_execution_location",
                table: "backup_destination_outcomes");

            migrationBuilder.DropIndex(
                name: "IX_backup_chains_JobId_TenantId",
                table: "backup_chains");

            migrationBuilder.CreateIndex(
                name: "IX_storage_connections_TenantId",
                table: "storage_connections",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_storage_capacity_tasks_TenantId",
                table: "storage_capacity_tasks",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_storage_capacity_snapshots_ConnectionId",
                table: "storage_capacity_snapshots",
                column: "ConnectionId");

            migrationBuilder.CreateIndex(
                name: "IX_storage_capacity_snapshots_TenantId",
                table: "storage_capacity_snapshots",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_restore_plan_prechecks_TenantId",
                table: "restore_plan_prechecks",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_restore_parts_TenantId",
                table: "restore_parts",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_restore_operations_TenantId",
                table: "restore_operations",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_restore_attempts_TenantId",
                table: "restore_attempts",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_replica_repair_refusals_TenantId",
                table: "replica_repair_refusals",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_recovery_codes_UserId",
                table: "recovery_codes",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_notification_deliveries_TenantId",
                table: "notification_deliveries",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_notification_conditions_TenantId",
                table: "notification_conditions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_notification_channels_TenantId",
                table: "notification_channels",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_download_sessions_ShareId",
                table: "download_sessions",
                column: "ShareId");

            migrationBuilder.CreateIndex(
                name: "IX_download_sessions_TenantId",
                table: "download_sessions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_shares_TenantId",
                table: "backup_shares",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_schedule_occurrences_TenantId",
                table: "backup_schedule_occurrences",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_runs_TenantId",
                table: "backup_runs",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_run_attempts_TenantId",
                table: "backup_run_attempts",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_replicas_TenantId",
                table: "backup_replicas",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_lifecycle_facts_TenantId",
                table: "backup_lifecycle_facts",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_jobs_TenantId",
                table: "backup_jobs",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_destination_outcomes_TenantId",
                table: "backup_destination_outcomes",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_chains_TenantId",
                table: "backup_chains",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_artifacts_TenantId",
                table: "backup_artifacts",
                column: "TenantId");

            migrationBuilder.AddForeignKey(
                name: "FK_download_sessions_backup_shares_ShareId",
                table: "download_sessions",
                column: "ShareId",
                principalTable: "backup_shares",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_storage_capacity_snapshots_storage_connections_ConnectionId",
                table: "storage_capacity_snapshots",
                column: "ConnectionId",
                principalTable: "storage_connections",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}

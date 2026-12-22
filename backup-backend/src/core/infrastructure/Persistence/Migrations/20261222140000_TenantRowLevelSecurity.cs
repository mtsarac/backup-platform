using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261222140000_TenantRowLevelSecurity")]
    public partial class TenantRowLevelSecurity : Migration
    {
        private static readonly string[] ProtectedTables =
        [
            "agent_capabilities", "agent_connectivity", "agent_credentials", "agent_enrollment_tokens", "agents",
            "audit_events", "backup_artifacts", "backup_capacity_counters", "backup_capacity_reservations",
            "backup_chains", "backup_deletion_records", "backup_destination_outcomes", "backup_jobs",
            "backup_lifecycle_facts", "backup_plan_entries", "backup_replicas", "backup_run_attempts", "backup_runs",
            "backup_schedule_occurrences", "backup_shares", "backup_storage_cleanups", "bandwidth_profile_assignments",
            "bandwidth_profiles", "discovery_agent_states", "discovery_databases", "discovery_instances",
            "download_sessions", "google_drive_file_metadata", "google_drive_oauth_states", "notification_channels",
            "notification_conditions", "notification_deliveries", "notification_events", "notification_policies",
            "quota_reservations", "replica_repair_operations", "restore_attempts", "restore_operations",
            "restore_parts", "restore_plan_prechecks", "restore_replica_pins", "storage_capacity_snapshots",
            "storage_capacity_tasks", "storage_connections", "tenant_agent_enrollment_policies",
            "tenant_memberships", "tenant_recovery_keys", "tenant_storage_usage", "tenant_subscriptions",
            "tenant_wrap_keys", "tenants", "transfer_checkpoints", "upload_bandwidth_grants",
            "upload_bandwidth_limits", "user_notifications", "workspace_moves", "workspace_storage_bindings"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in ProtectedTables)
            {
                foreach (var statement in TenantPolicyConvention.EnableStatements(table))
                {
                    migrationBuilder.Sql(statement);
                }
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in ProtectedTables.Reverse())
            {
                foreach (var statement in TenantPolicyConvention.DisableStatements(table))
                {
                    migrationBuilder.Sql(statement);
                }
            }
        }
    }
}

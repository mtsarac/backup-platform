namespace BackupPlatform.Infrastructure.Persistence;

public enum MappedTableAccess
{
    TenantPolicy,
    SharedPlatform,
    TenantSensitiveSpecialCase
}

public sealed record MappedTable(string Name, MappedTableAccess Access, string Policy, string AuthorizationBasis);

public static class MappedTableInventory
{
    private const string TenantPolicyText = "read and write: TenantId equals the session tenant, or a platform operation";
    private const string TenantPolicyBasis = "the row carries the owning tenant identifier";
    private const string SharedPolicyText = "none, no row level security";
    private const string SharedBasis = "a platform-wide row without a tenant identifier, reached through the platform operations context or before a tenant identity exists";
    private const string PlatformOnlyText = "read and write: a platform operation only";
    private const string PlatformOnlyBasis = "cross-tenant coordination state with no tenant owner; only the platform operations path may read or change it";
    private const string WorkspacePolicyText = "read and write: WorkspaceId equals the session tenant, or a platform operation";
    private const string WorkspaceBasis = "a workspace row is keyed by its tenant's workspace identifier, which is the tenant identifier; a tenant addresses only its own workspace and platform storage moves run as a platform operation";

    private static readonly string[] TenantPolicyTables =
    [
        "agent_capabilities", "agent_connectivity", "agent_credentials", "agent_enrollment_tokens", "agent_logs", "agents",
        "backup_artifacts", "backup_capacity_reservations", "backup_chains", "backup_destination_outcomes",
        "backup_jobs", "backup_lifecycle_facts", "backup_replicas", "backup_run_attempts", "backup_runs",
        "backup_schedule_occurrences", "backup_shares", "backup_storage_cleanups", "bandwidth_profile_assignments",
        "bandwidth_profiles", "central_upload_sessions", "discovery_agent_states", "discovery_databases", "discovery_instances",
        "download_sessions", "google_drive_file_metadata", "google_drive_oauth_states", "notification_channels",
        "notification_conditions", "notification_deliveries", "notification_policies", "quota_reservations",
        "replica_repair_operations", "replica_repair_refusals", "restore_attempts", "restore_operations", "restore_parts",
        "restore_plan_prechecks", "restore_replica_pins", "storage_capacity_snapshots", "storage_capacity_tasks",
        "storage_connections", "tenant_agent_enrollment_policies", "tenant_recovery_keys", "tenant_storage_usage",
        "tenant_subscriptions", "tenant_wrap_keys", "transfer_checkpoints", "upload_bandwidth_grants",
        "upload_bandwidth_limits", "workspace_moves", "workspace_storage_bindings"
    ];

    private static readonly string[] SharedPlatformTables =
    [
        "account_email_tokens", "demo_request_email_optins", "demo_requests", "known_sign_ins",
        "login_throttle_entries", "notification_history_settings", "notification_transport_settings",
        "passkey_challenges", "passkey_credentials", "password_credentials", "plans", "platform_agent_settings",
        "platform_alert_conditions", "platform_alert_deliveries", "platform_alert_settings",
        "platform_failed_run_digest_state",
        "platform_audit_retention_settings", "platform_secrets", "quota_policies", "recovery_codes",
        "storage_areas", "totp_credentials", "user_sessions", "users"
    ];

    private static readonly MappedTable[] SpecialCases =
    [
        new("audit_events", MappedTableAccess.TenantSensitiveSpecialCase,
            "read and write: TenantId equals the session tenant, or a platform operation",
            "a tenant audit row belongs to one tenant; platform audit rows carry no tenant and are read only by platform operations"),
        new("backup_capacity_counters", MappedTableAccess.TenantSensitiveSpecialCase,
            "read and write: TenantId equals the session tenant and is not the global row, or a platform operation",
            "tenant and agent counters belong to one tenant; the global counter is shared admission state changed only by the platform admission path under row locks"),
        new("backup_deletion_records", MappedTableAccess.TenantSensitiveSpecialCase,
            "read and write: TenantId equals the session tenant, or a platform operation",
            "deletion records are tenant data with their own tenant filter"),
        new("backup_plan_entries", MappedTableAccess.TenantSensitiveSpecialCase,
            "read and write: the backup job of the row is visible to the session tenant, or a platform operation",
            "a plan entry has no tenant column; it inherits the tenant of its backup job"),
        new("backup_transfer_leases", MappedTableAccess.TenantSensitiveSpecialCase,
            PlatformOnlyText, PlatformOnlyBasis),
        new("google_drive_staging_reservations", MappedTableAccess.TenantSensitiveSpecialCase,
            PlatformOnlyText, PlatformOnlyBasis),
        new("job_credential_claims", MappedTableAccess.TenantSensitiveSpecialCase,
            PlatformOnlyText, PlatformOnlyBasis),
        new("notification_events", MappedTableAccess.TenantSensitiveSpecialCase,
            "read: TenantId equals the session tenant, the event of a notification of the signed-in user, or a platform operation; write: TenantId equals the session tenant, or a platform operation",
            "a notification event belongs to one tenant; platform-wide events carry no tenant; a user reads only the events of their own notifications"),
        new("platform_failed_run_digest_entries", MappedTableAccess.TenantSensitiveSpecialCase,
            PlatformOnlyText, PlatformOnlyBasis),
        new("tenant_memberships", MappedTableAccess.TenantSensitiveSpecialCase,
            "read: TenantId equals the session tenant, UserId is the signed-in user, or a platform operation; write: TenantId equals the session tenant, or a platform operation",
            "the bootstrap membership lookup runs with the signed-in user before a tenant identity exists; a tenant sees only its own memberships and only the user sees their own rows"),
        new("tenants", MappedTableAccess.TenantSensitiveSpecialCase,
            "read: Id equals the session tenant, a tenant of the signed-in user's membership, or a platform operation; write: Id equals the session tenant, or a platform operation",
            "the tenant record itself; the bootstrap list reads the tenants of the signed-in user's own memberships, and a tenant may only address its own row"),
        new("transfer_schedule_windows", MappedTableAccess.TenantSensitiveSpecialCase,
            "read and write: the bandwidth profile of the row is visible to the session tenant, or a platform operation",
            "a schedule window has no tenant column; it inherits the tenant of its bandwidth profile"),
        new("user_notifications", MappedTableAccess.TenantSensitiveSpecialCase,
            "read: UserId is the signed-in user, the notification event belongs to the session tenant, or a platform operation; write: the notification event belongs to the session tenant, or a platform operation; update: UserId is the signed-in user",
            "a user notification has no tenant column; its event carries the tenant, the recipient reads and acknowledges only own rows, and server side routing writes rows inside the tenant transaction"),
        new("workspace_fences", MappedTableAccess.TenantSensitiveSpecialCase,
            WorkspacePolicyText, WorkspaceBasis),
        new("workspace_mount_access", MappedTableAccess.TenantSensitiveSpecialCase,
            WorkspacePolicyText, WorkspaceBasis)
    ];

    public static IReadOnlyList<MappedTable> Tables { get; } = Build();

    public static MappedTable For(string table) =>
        Tables.FirstOrDefault(entry => entry.Name == table)
        ?? throw new InvalidOperationException($"Mapped table \"{table}\" is missing from the inventory.");

    private static MappedTable[] Build() =>
        TenantPolicyTables.Select(name => new MappedTable(name, MappedTableAccess.TenantPolicy, TenantPolicyText, TenantPolicyBasis))
            .Concat(SharedPlatformTables.Select(name => new MappedTable(name, MappedTableAccess.SharedPlatform, SharedPolicyText, SharedBasis)))
            .Concat(SpecialCases)
            .OrderBy(entry => entry.Name, StringComparer.Ordinal)
            .ToArray();
}

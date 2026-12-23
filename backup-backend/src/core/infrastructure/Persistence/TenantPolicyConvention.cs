namespace BackupPlatform.Infrastructure.Persistence;

public static class TenantPolicyConvention
{
    public const string ReadPolicy = "tenant_read";
    public const string WritePolicy = "tenant_write";

    public static string Predicate(string table) => table switch
    {
        "tenants" => $"(\"Id\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "backup_plan_entries" =>
            $"EXISTS (SELECT 1 FROM public.\"backup_jobs\" AS plan_entry_job WHERE plan_entry_job.\"Id\" = \"JobId\" AND (plan_entry_job.\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql}))",
        "user_notifications" =>
            $"EXISTS (SELECT 1 FROM public.\"notification_events\" AS notification_event WHERE notification_event.\"Id\" = \"EventId\" AND (notification_event.\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql}))",
        "workspace_fences" or "workspace_mount_access" =>
            $"(\"WorkspaceId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "backup_capacity_counters" =>
            $"((\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} AND \"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid) OR {DatabaseSessionSettings.PlatformOperationSql})",
        "backup_transfer_leases" or "job_credential_claims" or "google_drive_staging_reservations" =>
            $"({DatabaseSessionSettings.PlatformOperationSql})",
        _ => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})"
    };

    public static IReadOnlyList<string> EnableStatements(string table)
    {
        var predicate = Predicate(table);
        return
        [
            $"ALTER TABLE public.\"{table}\" ENABLE ROW LEVEL SECURITY;",
            $"ALTER TABLE public.\"{table}\" FORCE ROW LEVEL SECURITY;",
            $"CREATE POLICY {ReadPolicy} ON public.\"{table}\" FOR SELECT USING ({predicate});",
            $"CREATE POLICY {WritePolicy} ON public.\"{table}\" FOR ALL USING ({predicate}) WITH CHECK ({predicate});"
        ];
    }

    public static IReadOnlyList<string> DisableStatements(string table) =>
    [
        $"DROP POLICY IF EXISTS {WritePolicy} ON public.\"{table}\";",
        $"DROP POLICY IF EXISTS {ReadPolicy} ON public.\"{table}\";",
        $"ALTER TABLE public.\"{table}\" NO FORCE ROW LEVEL SECURITY;",
        $"ALTER TABLE public.\"{table}\" DISABLE ROW LEVEL SECURITY;"
    ];
}

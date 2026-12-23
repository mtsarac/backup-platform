namespace BackupPlatform.Infrastructure.Persistence;

public sealed record TenantPolicy(string Name, string Command, string Using, string? WithCheck);

public static class TenantPolicyConvention
{
    public const string ReadPolicy = "tenant_read";
    public const string WritePolicy = "tenant_write";
    public const string UpdatePolicy = "tenant_update";

    private static string NotificationEventOfTenantSql =>
        $"EXISTS (SELECT 1 FROM public.\"notification_events\" AS notification_event WHERE notification_event.\"Id\" = user_notifications.\"EventId\" AND notification_event.\"TenantId\" = {DatabaseSessionSettings.TenantIdSql})";

    public static string ReadPredicate(string table) => table switch
    {
        "tenants" => $"(\"Id\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql} OR EXISTS (SELECT 1 FROM public.\"tenant_memberships\" AS tenant_membership WHERE tenant_membership.\"TenantId\" = tenants.\"Id\" AND tenant_membership.\"UserId\" = {DatabaseSessionSettings.UserIdSql}))",
        "tenant_memberships" => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql} OR \"UserId\" = {DatabaseSessionSettings.UserIdSql})",
        "user_notifications" => $"(\"UserId\" = {DatabaseSessionSettings.UserIdSql} OR {DatabaseSessionSettings.PlatformOperationSql} OR {NotificationEventOfTenantSql})",
        "notification_events" => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "backup_plan_entries" =>
            $"EXISTS (SELECT 1 FROM public.\"backup_jobs\" AS plan_entry_job WHERE plan_entry_job.\"Id\" = \"JobId\" AND (plan_entry_job.\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql}))",
        "workspace_fences" or "workspace_mount_access" =>
            $"(\"WorkspaceId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "backup_capacity_counters" =>
            $"((\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} AND \"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid) OR {DatabaseSessionSettings.PlatformOperationSql})",
        "backup_transfer_leases" or "job_credential_claims" or "google_drive_staging_reservations" =>
            $"({DatabaseSessionSettings.PlatformOperationSql})",
        _ => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})"
    };

    public static string WritePredicate(string table) => table switch
    {
        "tenants" => $"(\"Id\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "tenant_memberships" => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "user_notifications" =>
            $"({DatabaseSessionSettings.PlatformOperationSql} OR {NotificationEventOfTenantSql})",
        "backup_transfer_leases" or "job_credential_claims" or "google_drive_staging_reservations" =>
            $"({DatabaseSessionSettings.PlatformOperationSql})",
        _ => ReadPredicate(table)
    };

    public static string? UpdatePredicate(string table) => table switch
    {
        "user_notifications" => $"(\"UserId\" = {DatabaseSessionSettings.UserIdSql})",
        _ => null
    };

    public static IReadOnlyList<TenantPolicy> Policies(string table)
    {
        var write = WritePredicate(table);
        var policies = new List<TenantPolicy>
        {
            new(ReadPolicy, "SELECT", ReadPredicate(table), null),
            new(WritePolicy, "ALL", write, write)
        };
        if (UpdatePredicate(table) is { } update) policies.Add(new(UpdatePolicy, "UPDATE", update, update));
        return policies;
    }

    public static IReadOnlyList<string> EnableStatements(string table)
    {
        var statements = new List<string>
        {
            $"ALTER TABLE public.\"{table}\" ENABLE ROW LEVEL SECURITY;",
            $"ALTER TABLE public.\"{table}\" FORCE ROW LEVEL SECURITY;"
        };
        foreach (var policy in Policies(table))
        {
            var withCheck = policy.WithCheck is { } check ? $" WITH CHECK ({check})" : string.Empty;
            statements.Add($"CREATE POLICY {policy.Name} ON public.\"{table}\" FOR {policy.Command} USING ({policy.Using}){withCheck};");
        }
        return statements;
    }

    public static IReadOnlyList<string> DisableStatements(string table) =>
    [
        $"DROP POLICY IF EXISTS {UpdatePolicy} ON public.\"{table}\";",
        $"DROP POLICY IF EXISTS {WritePolicy} ON public.\"{table}\";",
        $"DROP POLICY IF EXISTS {ReadPolicy} ON public.\"{table}\";",
        $"ALTER TABLE public.\"{table}\" NO FORCE ROW LEVEL SECURITY;",
        $"ALTER TABLE public.\"{table}\" DISABLE ROW LEVEL SECURITY;"
    ];
}

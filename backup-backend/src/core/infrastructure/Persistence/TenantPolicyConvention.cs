namespace BackupPlatform.Infrastructure.Persistence;

public sealed record TenantPolicy(string Name, string Command, string? Using, string? WithCheck);

public static class TenantPolicyConvention
{
    public const string ReadPolicy = "tenant_read";
    public const string WritePolicy = "tenant_write";
    public const string UpdatePolicy = "tenant_update";
    public const string InsertPolicy = "tenant_insert";

    private static string OwnUserNotificationOfEventSql =>
        $"EXISTS (SELECT 1 FROM public.\"user_notifications\" AS user_notification WHERE user_notification.\"EventId\" = notification_events.\"Id\" AND user_notification.\"UserId\" = {DatabaseSessionSettings.UserIdSql})";

    public static string ReadPredicate(string table) => table switch
    {
        "tenants" => $"(\"Id\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql} OR EXISTS (SELECT 1 FROM public.\"tenant_memberships\" AS tenant_membership WHERE tenant_membership.\"TenantId\" = tenants.\"Id\" AND tenant_membership.\"UserId\" = {DatabaseSessionSettings.UserIdSql}))",
        "tenant_memberships" => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql} OR \"UserId\" = {DatabaseSessionSettings.UserIdSql})",
        "user_notifications" => $"(\"UserId\" = {DatabaseSessionSettings.UserIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "notification_events" => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql} OR {OwnUserNotificationOfEventSql})",
        "backup_plan_entries" =>
            $"EXISTS (SELECT 1 FROM public.\"backup_jobs\" AS plan_entry_job WHERE plan_entry_job.\"Id\" = \"JobId\" AND (plan_entry_job.\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql}))",
        "transfer_schedule_windows" =>
            $"EXISTS (SELECT 1 FROM public.\"bandwidth_profiles\" AS window_profile WHERE window_profile.\"Id\" = \"ProfileId\" AND (window_profile.\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql}))",
        "workspace_fences" or "workspace_mount_access" =>
            $"(\"WorkspaceId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "backup_capacity_counters" =>
            $"((\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} AND \"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid) OR {DatabaseSessionSettings.PlatformOperationSql})",
        "backup_transfer_leases" or "job_credential_claims" or "google_drive_staging_reservations" or "platform_failed_run_digest_entries" =>
            $"({DatabaseSessionSettings.PlatformOperationSql})",
        _ => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})"
    };

    public static string WritePredicate(string table) => table switch
    {
        "tenants" => $"(\"Id\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "tenant_memberships" => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "notification_events" => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql} OR {DatabaseSessionSettings.PlatformOperationSql})",
        "user_notifications" or "backup_transfer_leases" or "job_credential_claims" or "google_drive_staging_reservations" or "platform_failed_run_digest_entries" =>
            $"({DatabaseSessionSettings.PlatformOperationSql})",
        _ => ReadPredicate(table)
    };

    public static string? UpdatePredicate(string table) => table switch
    {
        "user_notifications" => $"(\"UserId\" = {DatabaseSessionSettings.UserIdSql})",
        _ => null
    };

    public static string? InsertPredicate(string table) => table switch
    {
        "user_notifications" => $"(\"TenantId\" = {DatabaseSessionSettings.TenantIdSql})",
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
        if (InsertPredicate(table) is { } insert) policies.Add(new(InsertPolicy, "INSERT", null, insert));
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
            var usingClause = policy.Using is { } usingExpression ? $" USING ({usingExpression})" : string.Empty;
            var checkClause = policy.WithCheck is { } check ? $" WITH CHECK ({check})" : string.Empty;
            statements.Add($"CREATE POLICY {policy.Name} ON public.\"{table}\" FOR {policy.Command}{usingClause}{checkClause};");
        }
        return statements;
    }

    public static IReadOnlyList<string> DisableStatements(string table) =>
    [
        $"DROP POLICY IF EXISTS {InsertPolicy} ON public.\"{table}\";",
        $"DROP POLICY IF EXISTS {UpdatePolicy} ON public.\"{table}\";",
        $"DROP POLICY IF EXISTS {WritePolicy} ON public.\"{table}\";",
        $"DROP POLICY IF EXISTS {ReadPolicy} ON public.\"{table}\";",
        $"ALTER TABLE public.\"{table}\" NO FORCE ROW LEVEL SECURITY;",
        $"ALTER TABLE public.\"{table}\" DISABLE ROW LEVEL SECURITY;"
    ];
}

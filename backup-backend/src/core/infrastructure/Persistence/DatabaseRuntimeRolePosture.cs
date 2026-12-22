using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Infrastructure.Persistence;

public static class DatabaseRuntimeRolePosture
{
    private const string TableKinds = "'r', 'p', 'S', 'v', 'm'";

    public static async Task ValidateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await ValidateAsync(connection, await DatabaseTableNamesAsync(connection, cancellationToken), cancellationToken);
    }

    public static async Task ValidateAsync(NpgsqlConnection connection, IReadOnlyCollection<string>? mappedTables = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var currentUser = await ReadCurrentUserAsync(connection, cancellationToken);
        var roles = await ReadReachableRolesAsync(connection, cancellationToken);
        var failures = new List<string>();

        foreach (var role in roles)
        {
            var direct = role.Name == currentUser;
            var subject = direct ? $"runtime role \"{currentUser}\""
                : $"runtime role \"{currentUser}\" through membership of \"{role.Name}\"";
            if (role.Superuser) failures.Add($"{subject} is a superuser");
            if (role.BypassRls) failures.Add($"{subject} has BYPASSRLS");
            if (role.CreateDatabase) failures.Add($"{subject} has CREATEDB");
            if (role.CreateRole) failures.Add($"{subject} has CREATEROLE");
            if (role.Replication) failures.Add($"{subject} has REPLICATION");
        }

        var reachable = roles.Select(role => role.Name).ToHashSet(StringComparer.Ordinal);
        await CheckRelationsAsync(connection, currentUser, reachable, failures, cancellationToken);
        await CheckSchemasAsync(connection, currentUser, reachable, failures, cancellationToken);
        await CheckDatabaseAsync(connection, currentUser, reachable, failures, cancellationToken);
        await CheckRowLevelSecurityAsync(connection, failures, cancellationToken);
        if (mappedTables is not null) CheckInventory(mappedTables, failures);

        var distinct = failures.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length > 0)
            throw new InvalidOperationException($"Database runtime role posture check failed: {string.Join("; ", distinct)}.");
    }

    private static async Task<string> ReadCurrentUserAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT current_user", connection);
        return (string)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<List<RoleRow>> ReadReachableRolesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
            WITH RECURSIVE reachable AS (
                SELECT oid FROM pg_roles WHERE rolname = current_user
                UNION
                SELECT membership.roleid FROM pg_auth_members membership JOIN reachable ON membership.member = reachable.oid
            )
            SELECT role.rolname, role.rolsuper, role.rolbypassrls, role.rolcreatedb, role.rolcreaterole, role.rolreplication
            FROM pg_roles role JOIN reachable ON reachable.oid = role.oid
            ORDER BY role.rolname
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var roles = new List<RoleRow>();
        while (await reader.ReadAsync(cancellationToken))
            roles.Add(new RoleRow(reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5)));
        return roles;
    }

    private static async Task CheckRelationsAsync(NpgsqlConnection connection, string currentUser, HashSet<string> reachable, List<string> failures, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT namespace.nspname,
                   relation.relname,
                   relation.relkind::text,
                   pg_get_userbyid(relation.relowner),
                   CASE WHEN acl.grantee IS NULL THEN NULL
                        WHEN acl.grantee = 0 THEN 'PUBLIC'
                        ELSE pg_get_userbyid(acl.grantee) END,
                   acl.privilege_type
            FROM pg_class relation
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            LEFT JOIN LATERAL aclexplode(relation.relacl) acl ON TRUE
            WHERE relation.relkind IN ({TableKinds})
              AND namespace.nspname NOT LIKE 'pg\_%'
              AND namespace.nspname <> 'information_schema'
            ORDER BY namespace.nspname, relation.relname, acl.privilege_type
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var granted = new Dictionary<string, (string Kind, HashSet<string> Privileges)>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            var schema = reader.GetString(0);
            var name = reader.GetString(1);
            var kind = reader.GetString(2) switch
            {
                "r" => "table",
                "p" => "partitioned table",
                "S" => "sequence",
                "v" => "view",
                "m" => "materialized view",
                var other => $"relation ({other})"
            };
            var owner = reader.GetString(3);
            var target = $"{kind} \"{schema}.{name}\"";
            var key = $"{schema}.{name}";
            if (!granted.TryGetValue(key, out var entry)) granted[key] = entry = (kind, new HashSet<string>(StringComparer.Ordinal));
            if (reachable.Contains(owner))
                failures.Add($"runtime role \"{currentUser}\" owns {target}");
            if (reader.IsDBNull(4)) continue;
            var grantee = reader.GetString(4);
            if (grantee != "PUBLIC" && !reachable.Contains(grantee)) continue;
            var privilege = reader.GetString(5);
            entry.Privileges.Add(privilege);
            var allowed = kind == "sequence"
                ? privilege is "USAGE" or "SELECT"
                : privilege is "SELECT" or "INSERT" or "UPDATE" or "DELETE";
            if (!allowed)
                failures.Add($"runtime role \"{currentUser}\" has unexpected privilege {privilege} on {target} granted to {grantee}");
        }
        foreach (var (key, entry) in granted.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (key == "public.__EFMigrationsHistory") continue;
            if (entry.Kind is not ("table" or "partitioned table" or "sequence")) continue;
            var required = entry.Kind == "sequence" ? new[] { "USAGE", "SELECT" } : new[] { "SELECT", "INSERT", "UPDATE", "DELETE" };
            foreach (var privilege in required.Where(privilege => !entry.Privileges.Contains(privilege)))
                failures.Add($"runtime role \"{currentUser}\" is missing the {privilege} grant on {entry.Kind} \"{key}\"");
        }
    }

    private static async Task CheckSchemasAsync(NpgsqlConnection connection, string currentUser, HashSet<string> reachable, List<string> failures, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT namespace.nspname,
                   pg_get_userbyid(namespace.nspowner),
                   CASE WHEN acl.grantee IS NULL THEN NULL
                        WHEN acl.grantee = 0 THEN 'PUBLIC'
                        ELSE pg_get_userbyid(acl.grantee) END,
                   acl.privilege_type
            FROM pg_namespace namespace
            LEFT JOIN LATERAL aclexplode(namespace.nspacl) acl ON TRUE
            WHERE namespace.nspname NOT LIKE 'pg\_%'
              AND namespace.nspname <> 'information_schema'
            ORDER BY namespace.nspname, acl.privilege_type
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var name = reader.GetString(0);
            var owner = reader.GetString(1);
            if (reachable.Contains(owner))
                failures.Add($"runtime role \"{currentUser}\" owns schema \"{name}\"");
            if (reader.IsDBNull(2)) continue;
            var grantee = reader.GetString(2);
            if (grantee != "PUBLIC" && !reachable.Contains(grantee)) continue;
            var privilege = reader.GetString(3);
            if (privilege != "USAGE")
                failures.Add($"runtime role \"{currentUser}\" has unexpected privilege {privilege} on schema \"{name}\" granted to {grantee}");
        }
    }

    private static async Task CheckDatabaseAsync(NpgsqlConnection connection, string currentUser, HashSet<string> reachable, List<string> failures, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT database.datname,
                   pg_get_userbyid(database.datdba),
                   CASE WHEN acl.grantee IS NULL THEN NULL
                        WHEN acl.grantee = 0 THEN 'PUBLIC'
                        ELSE pg_get_userbyid(acl.grantee) END,
                   acl.privilege_type
            FROM pg_database database
            LEFT JOIN LATERAL aclexplode(database.datacl) acl ON TRUE
            WHERE database.datname = current_database()
            ORDER BY acl.privilege_type
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var name = reader.GetString(0);
            var owner = reader.GetString(1);
            if (reachable.Contains(owner))
                failures.Add($"runtime role \"{currentUser}\" owns database \"{name}\"");
            if (reader.IsDBNull(2)) continue;
            var grantee = reader.GetString(2);
            if (grantee != "PUBLIC" && !reachable.Contains(grantee)) continue;
            var privilege = reader.GetString(3);
            if (privilege == "CREATE")
                failures.Add($"runtime role \"{currentUser}\" has CREATE on database \"{name}\" granted to {grantee}");
        }
    }

    private static async Task<IReadOnlyCollection<string>> DatabaseTableNamesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT relation.relname
            FROM pg_class relation
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = 'public'
              AND relation.relkind IN ('r', 'p')
              AND relation.relname <> '__EFMigrationsHistory'
            ORDER BY relation.relname
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var tables = new List<string>();
        while (await reader.ReadAsync(cancellationToken)) tables.Add(reader.GetString(0));
        return tables;
    }

    private static void CheckInventory(IReadOnlyCollection<string> mappedTables, List<string> failures)
    {
        var mapped = mappedTables.ToHashSet(StringComparer.Ordinal);
        var inventory = MappedTableInventory.Tables.Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var table in mapped.Except(inventory).Order(StringComparer.Ordinal))
            failures.Add($"mapped table \"{table}\" is missing from the inventory");
        foreach (var table in inventory.Except(mapped).Order(StringComparer.Ordinal))
            failures.Add($"inventory table \"{table}\" does not exist in the database");
    }

    private sealed class UnresolvedTenantContext : ITenantContext
    {
        internal static readonly UnresolvedTenantContext Instance = new();

        private UnresolvedTenantContext() { }

        public TenantId? TenantId => null;
    }

    private static async Task CheckRowLevelSecurityAsync(NpgsqlConnection connection, List<string> failures, CancellationToken cancellationToken)
    {
        var protection = new Dictionary<string, (bool Enabled, bool Forced)>(StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand("""
            SELECT relation.relname, relation.relrowsecurity, relation.relforcerowsecurity
            FROM pg_class relation
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = 'public' AND relation.relkind IN ('r', 'p')
            """, connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                protection[reader.GetString(0)] = (reader.GetBoolean(1), reader.GetBoolean(2));
        }

        var policies = new Dictionary<string, List<PolicyRow>>(StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand("SELECT tablename, policyname, permissive, roles, cmd, qual, with_check FROM pg_policies WHERE schemaname = 'public'", connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var table = reader.GetString(0);
                if (!policies.TryGetValue(table, out var rows)) policies[table] = rows = [];
                rows.Add(new PolicyRow(reader.GetString(1), reader.GetString(2), reader.GetFieldValue<string[]>(3), reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
            }
        }

        foreach (var entry in MappedTableInventory.Tables)
        {
            if (entry.Access == MappedTableAccess.SharedPlatform)
            {
                if (protection.TryGetValue(entry.Name, out var shared) && shared.Enabled)
                    failures.Add($"shared platform table \"{entry.Name}\" has row level security");
                continue;
            }
            if (!protection.TryGetValue(entry.Name, out var state))
            {
                failures.Add($"protected table \"{entry.Name}\" is missing from the database");
                continue;
            }
            if (!state.Enabled) failures.Add($"protected table \"{entry.Name}\" has row level security disabled");
            if (!state.Forced) failures.Add($"protected table \"{entry.Name}\" has row level security not forced");
            var actual = policies.TryGetValue(entry.Name, out var rows) ? rows : [];
            foreach (var expected in new[] { TenantPolicyConvention.ReadPolicy, TenantPolicyConvention.WritePolicy })
            {
                if (actual.All(row => row.Name != expected))
                    failures.Add($"protected table \"{entry.Name}\" is missing its expected policy \"{expected}\"");
            }
            var canonical = await ExpectedExpressionsAsync(connection, entry.Name, cancellationToken);
            foreach (var row in actual)
            {
                if (row.Name is not (TenantPolicyConvention.ReadPolicy or TenantPolicyConvention.WritePolicy))
                    failures.Add($"protected table \"{entry.Name}\" has an unexpected policy \"{row.Name}\"");
                else if (row.Permissive != "PERMISSIVE" || !row.Roles.Contains("public"))
                    failures.Add($"protected table \"{entry.Name}\" policy \"{row.Name}\" is not a permissive public policy");
                else if (row.Name == TenantPolicyConvention.ReadPolicy && row.Command != "SELECT")
                    failures.Add($"protected table \"{entry.Name}\" read policy is not for SELECT");
                else if (row.Name == TenantPolicyConvention.WritePolicy && row.Command != "ALL")
                    failures.Add($"protected table \"{entry.Name}\" write policy is not for ALL");
                else if (row.Name == TenantPolicyConvention.ReadPolicy && row.Qual != canonical.Qual)
                    failures.Add($"protected table \"{entry.Name}\" read policy expression differs from the expected tenant scope");
                else if (row.Name == TenantPolicyConvention.WritePolicy && (row.Qual != canonical.Qual || row.WithCheck != canonical.WithCheck))
                    failures.Add($"protected table \"{entry.Name}\" write policy expression differs from the expected tenant scope");
            }
        }
    }

    private static async Task<(string? Qual, string? WithCheck)> ExpectedExpressionsAsync(NpgsqlConnection connection, string table, CancellationToken cancellationToken)
    {
        var predicate = TenantPolicyConvention.Predicate(table);
        await using (var create = new NpgsqlCommand("""
            CREATE TEMP TABLE rls_policy_probe (
                "Id" uuid, "TenantId" uuid, "Scope" text, "JobId" uuid, "EventId" uuid, "WorkspaceId" uuid
            )
            """, connection))
            await create.ExecuteNonQueryAsync(cancellationToken);
        try
        {
            await using (var policy = new NpgsqlCommand($"""
                CREATE POLICY probe_read ON rls_policy_probe FOR SELECT USING ({predicate});
                CREATE POLICY probe_write ON rls_policy_probe FOR ALL USING ({predicate}) WITH CHECK ({predicate});
                """, connection))
                await policy.ExecuteNonQueryAsync(cancellationToken);
            await using var read = new NpgsqlCommand("""
                SELECT policyname, qual, with_check FROM pg_policies
                WHERE schemaname LIKE 'pg_temp%' AND tablename = 'rls_policy_probe'
                """, connection);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            string? qual = null;
            string? withCheck = null;
            while (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetString(0) == "probe_read") qual = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (reader.GetString(0) == "probe_write") withCheck = reader.IsDBNull(2) ? null : reader.GetString(2);
            }
            return (qual, withCheck);
        }
        finally
        {
            await using var drop = new NpgsqlCommand("DROP TABLE IF EXISTS rls_policy_probe", connection);
            await drop.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private sealed record RoleRow(string Name, bool Superuser, bool BypassRls, bool CreateDatabase, bool CreateRole, bool Replication);

    private sealed record PolicyRow(string Name, string Permissive, string[] Roles, string Command, string? Qual, string? WithCheck);
}

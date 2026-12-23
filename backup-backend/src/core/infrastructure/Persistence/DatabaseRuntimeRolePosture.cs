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
        await CheckEffectiveGrantsAsync(connection, currentUser, failures, cancellationToken);
        await CheckRowLevelSecurityAsync(connection, currentUser, failures, cancellationToken);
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
            if (reachable.Contains(owner))
                failures.Add($"runtime role \"{currentUser}\" owns {target}");
            if (reader.IsDBNull(4)) continue;
            var grantee = reader.GetString(4);
            if (grantee != "PUBLIC" && !reachable.Contains(grantee)) continue;
            var privilege = reader.GetString(5);
            var allowed = kind == "sequence"
                ? privilege is "USAGE" or "SELECT"
                : privilege is "SELECT" or "INSERT" or "UPDATE" or "DELETE";
            if (!allowed)
                failures.Add($"runtime role \"{currentUser}\" has unexpected privilege {privilege} on {target} granted to {grantee}");
        }
    }

    private static async Task CheckEffectiveGrantsAsync(NpgsqlConnection connection, string currentUser, List<string> failures, CancellationToken cancellationToken)
    {
        var inventory = MappedTableInventory.Tables.Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
        await using (var tables = new NpgsqlCommand("""
            SELECT namespace.nspname, relation.relname, privilege.name,
                   has_table_privilege(current_user, relation.oid, privilege.name)
            FROM pg_class relation
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            CROSS JOIN (VALUES ('SELECT'), ('INSERT'), ('UPDATE'), ('DELETE')) privilege(name)
            WHERE namespace.nspname IN ('public', 'quartz') AND relation.relkind IN ('r', 'p')
            ORDER BY namespace.nspname, relation.relname, privilege.name
            """, connection))
        await using (var reader = await tables.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var schema = reader.GetString(0);
                var table = reader.GetString(1);
                if (schema == "public" && !inventory.Contains(table)) continue;
                if (schema == "public" && table == "user_notifications" && reader.GetString(2) == "UPDATE") continue;
                if (!reader.GetBoolean(3))
                    failures.Add($"runtime role \"{currentUser}\" is missing the {reader.GetString(2)} grant on table \"{schema}.{table}\"");
            }
        }

        await using (var tableWideUpdate = new NpgsqlCommand("""
            SELECT has_table_privilege(current_user, relation.oid, 'UPDATE')
            FROM pg_class relation
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = 'public' AND relation.relname = 'user_notifications'
            """, connection))
        {
            if ((bool)(await tableWideUpdate.ExecuteScalarAsync(cancellationToken))!)
                failures.Add($"runtime role \"{currentUser}\" has a table wide UPDATE grant on table \"public.user_notifications\"");
        }
        var updatableColumns = new HashSet<string>(StringComparer.Ordinal) { "ReadAt", "EmailHandledAt", "RecognizedAt" };
        await using (var columns = new NpgsqlCommand("""
            SELECT attribute.attname, has_column_privilege(current_user, relation.oid, attribute.attnum, 'UPDATE')
            FROM pg_class relation
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            JOIN pg_attribute attribute ON attribute.attrelid = relation.oid
            WHERE namespace.nspname = 'public' AND relation.relname = 'user_notifications'
              AND attribute.attnum > 0 AND NOT attribute.attisdropped
            ORDER BY attribute.attnum
            """, connection))
        await using (var reader = await columns.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var column = reader.GetString(0);
                if (reader.GetBoolean(1) == updatableColumns.Contains(column)) continue;
                failures.Add(reader.GetBoolean(1)
                    ? $"runtime role \"{currentUser}\" has an UPDATE grant on column \"user_notifications.{column}\""
                    : $"runtime role \"{currentUser}\" is missing the UPDATE grant on column \"user_notifications.{column}\"");
            }
        }

        await using (var sequences = new NpgsqlCommand("""
            SELECT namespace.nspname, sequence.relname,
                   has_sequence_privilege(current_user, sequence.oid, 'USAGE'),
                   has_sequence_privilege(current_user, sequence.oid, 'SELECT')
            FROM pg_class sequence
            JOIN pg_namespace namespace ON namespace.oid = sequence.relnamespace
            WHERE namespace.nspname IN ('public', 'quartz') AND sequence.relkind = 'S'
            ORDER BY namespace.nspname, sequence.relname
            """, connection))
        await using (var reader = await sequences.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var name = $"\"{reader.GetString(0)}.{reader.GetString(1)}\"";
                if (!reader.GetBoolean(2)) failures.Add($"runtime role \"{currentUser}\" is missing the USAGE grant on sequence {name}");
                if (!reader.GetBoolean(3)) failures.Add($"runtime role \"{currentUser}\" is missing the SELECT grant on sequence {name}");
            }
        }

        await using (var schemas = new NpgsqlCommand("""
            SELECT namespace.nspname, has_schema_privilege(current_user, namespace.oid, 'USAGE')
            FROM pg_namespace namespace
            WHERE namespace.nspname IN ('public', 'quartz')
            ORDER BY namespace.nspname
            """, connection))
        await using (var reader = await schemas.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!reader.GetBoolean(1))
                    failures.Add($"runtime role \"{currentUser}\" is missing the USAGE grant on schema \"{reader.GetString(0)}\"");
            }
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

    private const string ProbeSearchPath = "pg_catalog";

    private static async Task CheckRowLevelSecurityAsync(NpgsqlConnection connection, string currentUser, List<string> failures, CancellationToken cancellationToken)
    {
        var previousSearchPath = await SearchPathAsync(connection, cancellationToken);
        await SetSearchPathAsync(connection, ProbeSearchPath, cancellationToken);
        try
        {
            var canProbe = await CheckTempPrivilegeAsync(connection, currentUser, failures, cancellationToken)
                && await CanUsePublicSchemaAsync(connection, cancellationToken);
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
                var expectedPolicies = TenantPolicyConvention.Policies(entry.Name);
                foreach (var expected in expectedPolicies)
                {
                    if (actual.All(row => row.Name != expected.Name))
                        failures.Add($"protected table \"{entry.Name}\" is missing its expected policy \"{expected.Name}\"");
                }
                Dictionary<string, (string? Qual, string? WithCheck)>? canonical = canProbe ? await ExpectedExpressionsAsync(connection, entry.Name, cancellationToken) : null;
                foreach (var row in actual)
                {
                    var expected = expectedPolicies.FirstOrDefault(policy => policy.Name == row.Name);
                    if (expected is null)
                    {
                        failures.Add($"protected table \"{entry.Name}\" has an unexpected policy \"{row.Name}\"");
                        continue;
                    }
                    var label = row.Name == TenantPolicyConvention.ReadPolicy ? "read policy"
                        : row.Name == TenantPolicyConvention.WritePolicy ? "write policy"
                        : $"policy \"{row.Name}\"";
                    if (row.Permissive != "PERMISSIVE" || !row.Roles.Contains("public"))
                        failures.Add($"protected table \"{entry.Name}\" policy \"{row.Name}\" is not a permissive public policy");
                    else if (row.Command != expected.Command)
                        failures.Add($"protected table \"{entry.Name}\" {label} is not for {expected.Command}");
                    else if (canonical is not null && canonical.TryGetValue(expected.Name, out var expression)
                        && (row.Qual != expression.Qual || row.WithCheck != expression.WithCheck))
                        failures.Add($"protected table \"{entry.Name}\" {label} expression differs from the expected tenant scope: expected {expression.Qual} / {expression.WithCheck}, found {row.Qual} / {row.WithCheck}");
                }
            }
        }
        finally
        {
            await SetSearchPathAsync(connection, previousSearchPath, CancellationToken.None);
        }
    }

    private static async Task<string> SearchPathAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SHOW search_path", connection);
        return (string)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task SetSearchPathAsync(NpgsqlConnection connection, string searchPath, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT set_config('search_path', @searchPath, false)", connection);
        command.Parameters.AddWithValue("searchPath", searchPath);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> CheckTempPrivilegeAsync(NpgsqlConnection connection, string currentUser, List<string> failures, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT has_database_privilege(current_user, current_database(), 'TEMP'), current_database()", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        if (reader.GetBoolean(0)) return true;
        failures.Add($"runtime role \"{currentUser}\" has no TEMP privilege on database \"{reader.GetString(1)}\", which is needed to compare row level security policy expressions");
        return false;
    }

    private static async Task<Dictionary<string, (string? Qual, string? WithCheck)>> ExpectedExpressionsAsync(NpgsqlConnection connection, string table, CancellationToken cancellationToken)
    {
        try
        {
            var columns = await ProbeColumnsAsync(connection, table, cancellationToken);
            await using (var create = new NpgsqlCommand($"CREATE TEMP TABLE pg_temp.\"{table}\" ({columns})", connection))
                await create.ExecuteNonQueryAsync(cancellationToken);
            foreach (var policy in TenantPolicyConvention.Policies(table))
            {
                var usingClause = policy.Using is { } usingExpression ? $" USING ({usingExpression})" : string.Empty;
                var withCheck = policy.WithCheck is { } check ? $" WITH CHECK ({check})" : string.Empty;
                await using var statement = new NpgsqlCommand($"CREATE POLICY {policy.Name} ON pg_temp.\"{table}\" FOR {policy.Command}{usingClause}{withCheck}", connection);
                await statement.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var read = new NpgsqlCommand("""
                SELECT policyname, qual, with_check FROM pg_policies
                WHERE schemaname = (SELECT nspname FROM pg_namespace WHERE oid = pg_my_temp_schema()) AND tablename = @table
                """, connection);
            read.Parameters.AddWithValue("table", table);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            var expressions = new Dictionary<string, (string? Qual, string? WithCheck)>(StringComparer.Ordinal);
            while (await reader.ReadAsync(cancellationToken))
                expressions[reader.GetString(0)] = (reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
            return expressions;
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP TABLE IF EXISTS pg_temp.\"{table}\"", connection);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static async Task<string> ProbeColumnsAsync(NpgsqlConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT format('%I %s', attribute.attname, format_type(attribute.atttypid, attribute.atttypmod))
            FROM pg_attribute attribute
            JOIN pg_class relation ON relation.oid = attribute.attrelid
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = 'public' AND relation.relname = @table
              AND attribute.attnum > 0 AND NOT attribute.attisdropped
            ORDER BY attribute.attnum
            """, connection);
        command.Parameters.AddWithValue("table", table);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = new List<string>();
        while (await reader.ReadAsync(cancellationToken)) columns.Add(reader.GetString(0));
        return string.Join(", ", columns);
    }

    private static async Task<bool> CanUsePublicSchemaAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT has_schema_privilege(current_user, 'public', 'USAGE')", connection);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private sealed record RoleRow(string Name, bool Superuser, bool BypassRls, bool CreateDatabase, bool CreateRole, bool Replication);

    private sealed record PolicyRow(string Name, string Permissive, string[] Roles, string Command, string? Qual, string? WithCheck);
}

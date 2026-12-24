using System.Data;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Connectivity;
using Microsoft.Data.SqlClient;

namespace BackupPlatform.BackupProviders.MSSQL.Discovery;

internal static class SqlServerDiscovery
{
    private const string ServerPropertiesSql = """
        SELECT
            CONVERT(nvarchar(256), SERVERPROPERTY(N'ServerName')),
            CONVERT(nvarchar(256), SERVERPROPERTY(N'MachineName')),
            CONVERT(nvarchar(256), SERVERPROPERTY(N'InstanceName')),
            CONVERT(nvarchar(128), SERVERPROPERTY(N'ProductVersion')),
            CONVERT(nvarchar(128), SERVERPROPERTY(N'ProductLevel')),
            CONVERT(nvarchar(128), SERVERPROPERTY(N'ProductUpdateLevel')),
            CONVERT(nvarchar(128), SERVERPROPERTY(N'Edition')),
            CONVERT(int, SERVERPROPERTY(N'EngineEdition')),
            CONVERT(nvarchar(512), SERVERPROPERTY(N'InstanceDefaultBackupPath'));
        """;

    private const string HostInfoSql = "SELECT host_platform FROM sys.dm_os_host_info;";

    private const string DatabaseColumns = """
        SELECT d.database_id, d.name, d.state, d.user_access, d.recovery_model, d.compatibility_level,
               d.is_read_only, d.is_encrypted, d.source_database_id, d.recovery_model_desc
        FROM sys.databases AS d
        """;

    private const string ListDatabasesSql = DatabaseColumns + " ORDER BY d.database_id;";
    private const string FindDatabaseSql = DatabaseColumns + " WHERE d.name = @name;";

    private const string BackupPermissionSql = "SELECT CONVERT(int, HAS_PERMS_BY_NAME(@name, N'DATABASE', N'BACKUP DATABASE'));";

    private const string VerifyPermissionSql = "SELECT CONVERT(int, HAS_PERMS_BY_NAME(NULL, NULL, N'CREATE ANY DATABASE'));";

    public const int MaxDatabaseNameLength = 128;

    public static async Task<SqlServerInstanceInfo> ReadInstanceAsync(SqlServerSession session, CancellationToken cancellationToken)
    {
        var rows = await session.QueryAsync(
            "read-server-properties",
            ServerPropertiesSql,
            bind: null,
            reader => new RawServerProperties(
                ServerName: GetString(reader, 0),
                MachineName: GetString(reader, 1),
                InstanceName: GetString(reader, 2),
                ProductVersion: GetString(reader, 3),
                ProductLevel: GetString(reader, 4),
                ProductUpdateLevel: GetString(reader, 5),
                Edition: GetString(reader, 6),
                EngineEdition: GetInt(reader, 7),
                InstanceDefaultBackupPath: GetString(reader, 8)),
            cancellationToken).ConfigureAwait(false);

        var raw = rows.Count == 1
            ? rows[0]
            : throw new DatabaseProviderException(DatabaseFailureKind.Unexpected, "SQL Server returned no server metadata.");

        var platform = SqlServerHostPlatform.Unknown;
        if (SqlServerVersion.TryParse(raw.ProductVersion, out var version) && version.Major >= 14)
        {
            platform = await ReadHostPlatformAsync(session, cancellationToken).ConfigureAwait(false);
        }

        return SqlServerMetadataMapper.MapInstance(raw, platform);
    }

    public static async Task<IReadOnlyList<SqlServerDatabaseInfo>> ListDatabasesAsync(SqlServerSession session, CancellationToken cancellationToken)
    {
        var rows = await session.QueryAsync(
            "list-databases", ListDatabasesSql, bind: null, ReadDatabase, cancellationToken).ConfigureAwait(false);
        return rows.Select(SqlServerMetadataMapper.MapDatabase).ToArray();
    }

    public static async Task<SqlServerDatabaseInfo?> FindDatabaseAsync(SqlServerSession session, string name, CancellationToken cancellationToken)
    {
        if (name.Length > MaxDatabaseNameLength)
        {
            return null;
        }

        var rows = await session.QueryAsync(
            "find-database", FindDatabaseSql, parameters => BindName(parameters, name), ReadDatabase, cancellationToken).ConfigureAwait(false);
        return rows.Count == 0 ? null : SqlServerMetadataMapper.MapDatabase(rows[0]);
    }

    public static async Task<SqlServerBackupPermission> ProbeBackupPermissionAsync(SqlServerSession session, string name, CancellationToken cancellationToken)
    {
        if (name.Length > MaxDatabaseNameLength)
        {
            return SqlServerBackupPermission.Unknown;
        }

        var rows = await session.QueryAsync(
            "probe-backup-permission", BackupPermissionSql, parameters => BindName(parameters, name), reader => GetInt(reader, 0), cancellationToken)
            .ConfigureAwait(false);
        return rows.Count == 1 ? MapPermission(rows[0]) : SqlServerBackupPermission.Unknown;
    }

    public static async Task<SqlServerBackupPermission> ProbeVerifyPermissionAsync(SqlServerSession session, CancellationToken cancellationToken)
    {
        var rows = await session.QueryAsync(
            "probe-verify-permission", VerifyPermissionSql, bind: null, reader => GetInt(reader, 0), cancellationToken).ConfigureAwait(false);
        return rows.Count == 1 ? MapPermission(rows[0]) : SqlServerBackupPermission.Unknown;
    }

    internal static SqlServerBackupPermission MapPermission(int? hasPermission) => hasPermission switch
    {
        1 => SqlServerBackupPermission.Granted,
        0 => SqlServerBackupPermission.Denied,
        _ => SqlServerBackupPermission.Unknown
    };

    private static async Task<SqlServerHostPlatform> ReadHostPlatformAsync(SqlServerSession session, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await session.QueryAsync(
                "read-host-platform", HostInfoSql, bind: null, reader => GetString(reader, 0), cancellationToken).ConfigureAwait(false);
            return rows.Count == 1 ? SqlServerMetadataMapper.MapHostPlatform(rows[0]) : SqlServerHostPlatform.Unknown;
        }
        catch (DatabaseProviderException exception) when (exception.Kind == DatabaseFailureKind.PermissionDenied)
        {
            return SqlServerHostPlatform.Unknown;
        }
    }

    private static void BindName(SqlParameterCollection parameters, string name) =>
        parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, MaxDatabaseNameLength) { Value = name });

    private static RawDatabaseRow ReadDatabase(SqlDataReader reader) => new(
        DatabaseId: GetInt(reader, 0) ?? 0,
        Name: GetString(reader, 1),
        State: GetInt(reader, 2),
        UserAccess: GetInt(reader, 3),
        RecoveryModel: GetInt(reader, 4),
        CompatibilityLevel: GetInt(reader, 5),
        IsReadOnly: GetBool(reader, 6),
        IsEncrypted: GetBool(reader, 7),
        SourceDatabaseId: GetInt(reader, 8),
        RecoveryModelDescription: GetString(reader, 9));

    private static string? GetString(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);

    private static int? GetInt(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToInt32(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);

    private static bool? GetBool(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToBoolean(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);
}

using System.Globalization;
using BackupPlatform.BackupProviders.Abstractions.Database;
using Npgsql;

namespace BackupPlatform.BackupProviders.PostgreSql.Connectivity;

internal sealed class PostgreSqlConnectionTarget
{
    public const int DefaultPort = 5432;

    private readonly string _password;

    private PostgreSqlConnectionTarget(string host, int port, string userName, string password, SslMode sslMode, int connectTimeoutSeconds, int commandTimeoutSeconds)
    {
        Host = host;
        Port = port;
        UserName = userName;
        _password = password;
        SslMode = sslMode;
        ConnectTimeoutSeconds = connectTimeoutSeconds;
        CommandTimeoutSeconds = commandTimeoutSeconds;
    }

    public string Host { get; }
    public int Port { get; }
    public string UserName { get; }
    public SslMode SslMode { get; }
    public int ConnectTimeoutSeconds { get; }
    public int CommandTimeoutSeconds { get; }

    public static PostgreSqlConnectionTarget Create(DatabaseConnectionSettings settings, DatabaseCredential credential)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credential);
        if (settings.Endpoint.InstanceName is not null)
        {
            throw new DatabaseProviderException(DatabaseFailureKind.InvalidConfiguration, "PostgreSQL has no named instances; use a host and a port.");
        }

        if (credential is not PasswordDatabaseCredential password)
        {
            throw new DatabaseProviderException(DatabaseFailureKind.InvalidConfiguration, "PostgreSQL requires a user name and password credential.");
        }

        var options = settings.Options;
        var ssl = options.RequireEncryption ? (options.TrustServerCertificate ? SslMode.Require : SslMode.VerifyFull) : SslMode.Prefer;
        var (host, port) = SplitPort(settings.Endpoint.Host, settings.Endpoint.Port ?? DefaultPort);
        return new PostgreSqlConnectionTarget(host, port, password.UserName, password.Password.Reveal(), ssl,
            (int)options.ConnectTimeout.TotalSeconds, (int)options.CommandTimeout.TotalSeconds);
    }

    private static (string Host, int Port) SplitPort(string host, int port)
    {
        var colon = host.IndexOf(':');
        if (colon < 0 || colon != host.LastIndexOf(':'))
        {
            return (host, port);
        }

        if (colon == 0 || !int.TryParse(host.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var embedded) || embedded is < 1 or > 65535)
        {
            throw new DatabaseProviderException(DatabaseFailureKind.InvalidConfiguration, "The host must be a name or address, optionally followed by :port.");
        }

        return (host[..colon], embedded);
    }

    public NpgsqlConnectionStringBuilder ToNpgsql(string database) => new()
    {
        Host = Host,
        Port = Port,
        Database = database,
        Username = UserName,
        Password = _password,
        SslMode = SslMode,
        Timeout = ConnectTimeoutSeconds,
        CommandTimeout = CommandTimeoutSeconds,
        Pooling = false,
        ApplicationName = "backup-platform-agent",
        IncludeErrorDetail = false
    };

    public string ToConninfo(string database) => string.Join(' ',
        $"host={QuoteConninfo(Host)}", $"port={Port}", $"dbname={QuoteConninfo(database)}", $"user={QuoteConninfo(UserName)}",
        $"sslmode={SslMode switch { SslMode.VerifyFull => "verify-full", SslMode.Require => "require", _ => "prefer" }}",
        $"connect_timeout={ConnectTimeoutSeconds}", "application_name=backup-platform-agent");

    public string Password => _password;

    internal static string QuoteConninfo(string value)
    {
        if (value.Contains('\0'))
        {
            throw new DatabaseProviderException(DatabaseFailureKind.InvalidConfiguration, "A connection value contains an invalid character.");
        }

        return "'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";
    }

    public override string ToString() => $"{UserName}@{Host}:{Port}";
}

namespace BackupPlatform.BackupProviders.Abstractions.Database;

public sealed record DatabaseEndpoint
{
    public DatabaseEndpoint(string host, int? port = null, string? instanceName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (host.Any(char.IsControl) || host.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Host names must not contain whitespace or control characters.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "Ports are 1..65535.");
        }

        if (port is not null && host.Contains('\\'))
        {
            throw new ArgumentException("A host naming an instance (host\\instance) cannot also carry a port: the port would silently win and could reach a different instance.", nameof(port));
        }

        if (instanceName is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
            if (instanceName.Any(char.IsControl))
            {
                throw new ArgumentException("Instance names must not contain control characters.", nameof(instanceName));
            }

            if (port is not null)
            {
                throw new ArgumentException("An endpoint addresses an instance by name or by port, not both.", nameof(instanceName));
            }
        }

        Host = host;
        Port = port;
        InstanceName = instanceName;
    }

    public string Host { get; }
    public int? Port { get; }

    public string? InstanceName { get; }

    public string? ExpectedInstanceName => InstanceName ?? (Host.IndexOf('\\') is var slash and >= 0 && slash < Host.Length - 1 ? Host[(slash + 1)..] : null);
}

public sealed record DatabaseConnectionOptions
{
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan MaximumConnectTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaximumCommandTimeout = TimeSpan.FromHours(1);

    public DatabaseConnectionOptions(
        TimeSpan? connectTimeout = null,
        TimeSpan? commandTimeout = null,
        bool requireEncryption = true,
        bool trustServerCertificate = false)
    {
        ConnectTimeout = Validate(connectTimeout ?? DefaultConnectTimeout, MaximumConnectTimeout, nameof(connectTimeout));
        CommandTimeout = Validate(commandTimeout ?? DefaultCommandTimeout, MaximumCommandTimeout, nameof(commandTimeout));
        RequireEncryption = requireEncryption;
        TrustServerCertificate = trustServerCertificate;
    }

    public TimeSpan ConnectTimeout { get; }

    public TimeSpan CommandTimeout { get; }

    public bool RequireEncryption { get; }

    public bool TrustServerCertificate { get; }

    private static TimeSpan Validate(TimeSpan value, TimeSpan maximum, string parameterName)
    {
        if (value < TimeSpan.FromSeconds(1) || value > maximum)
        {
            throw new ArgumentOutOfRangeException(parameterName, value, $"Timeouts must be between 1 second and {maximum}.");
        }

        return TimeSpan.FromSeconds(Math.Ceiling(value.TotalSeconds));
    }
}

public sealed record DatabaseConnectionSettings
{
    public DatabaseConnectionSettings(DatabaseEndpoint endpoint, DatabaseConnectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        Endpoint = endpoint;
        Options = options ?? new DatabaseConnectionOptions();
    }

    public DatabaseEndpoint Endpoint { get; }
    public DatabaseConnectionOptions Options { get; }
}

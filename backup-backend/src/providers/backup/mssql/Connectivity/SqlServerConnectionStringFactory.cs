using BackupPlatform.BackupProviders.Abstractions.Database;
using Microsoft.Data.SqlClient;

namespace BackupPlatform.BackupProviders.MSSQL.Connectivity;

internal static class SqlServerConnectionStringFactory
{
    public const string ApplicationName = "BackupPlatform.Agent";

    public static SqlConnectionStringBuilder Create(DatabaseConnectionSettings settings, DatabaseCredential credential)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credential);

        var builder = new SqlConnectionStringBuilder
        {
            DataSource = DataSource(settings.Endpoint),
            InitialCatalog = "master",
            ApplicationName = ApplicationName,
            ConnectTimeout = (int)settings.Options.ConnectTimeout.TotalSeconds,
            Encrypt = settings.Options.RequireEncryption ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = settings.Options.TrustServerCertificate,
            Pooling = false,
            ConnectRetryCount = 0,
            Enlist = false,
            MultipleActiveResultSets = false
        };

        switch (credential)
        {
            case IntegratedDatabaseCredential:
                builder.IntegratedSecurity = true;
                break;
            case PasswordDatabaseCredential password:
                builder.UserID = password.UserName;
                builder.Password = password.Password.Reveal();
                break;
            default:
                throw new ArgumentException("Unsupported credential type.", nameof(credential));
        }

        return builder;
    }

    private static string DataSource(DatabaseEndpoint endpoint) =>
        endpoint switch
        {
            { Port: { } port } => $"tcp:{endpoint.Host},{port}",
            { InstanceName: { } instance } => $"tcp:{endpoint.Host}\\{instance}",
            _ => $"tcp:{endpoint.Host}"
        };
}

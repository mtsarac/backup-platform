namespace BackupPlatform.BackupProviders.Abstractions.Database;

public enum DatabaseFailureKind
{
    Unexpected = 0,
    Unreachable,
    Timeout,
    AuthenticationFailed,
    PermissionDenied,
    InvalidConfiguration,
    ServerCertificateUntrusted,
    ServerTlsUnavailable
}

public sealed class DatabaseProviderException : Exception
{
    public DatabaseProviderException(DatabaseFailureKind kind, string userMessage, Exception? innerException = null)
        : base(userMessage, innerException)
    {
        Kind = kind;
    }

    public DatabaseFailureKind Kind { get; }
}

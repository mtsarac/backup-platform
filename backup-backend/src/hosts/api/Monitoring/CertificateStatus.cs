namespace BackupPlatform.Api.Monitoring;

public static class CertificateStates
{
    public const string Valid = "valid";
    public const string Expiring = "expiring";
    public const string Expired = "expired";
    public const string Unreachable = "unreachable";
    public const string Unknown = "unknown";
    public const string Unusable = "unusable";
}

public static class CertificateSources
{
    public const string AgentMtls = "agent_mtls";
    public const string Issuer = "issuer";
    public const string Credential = "agent_credential";
}

public static class CertificateStatus
{
    public static string State(DateTimeOffset? expiresAt, DateTimeOffset now, TimeSpan warningWindow)
    {
        if (expiresAt is null) return CertificateStates.Unknown;
        if (expiresAt <= now) return CertificateStates.Expired;
        return expiresAt - now <= warningWindow ? CertificateStates.Expiring : CertificateStates.Valid;
    }

    public static string AggregateState(int expired, int expiring, int unknown) =>
        expired > 0 ? CertificateStates.Expired
        : expiring > 0 ? CertificateStates.Expiring
        : unknown > 0 ? CertificateStates.Unknown
        : CertificateStates.Valid;

    public static int? DaysRemaining(DateTimeOffset? expiresAt, DateTimeOffset now) =>
        expiresAt is null ? null : (int)Math.Floor((expiresAt.Value - now).TotalDays);
}

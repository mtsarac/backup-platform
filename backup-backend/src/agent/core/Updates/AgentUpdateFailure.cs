namespace BackupPlatform.Agent.Core.Updates;

public static class AgentUpdateFailure
{
    public const string InvalidManifest = "invalid_manifest";
    public const string UntrustedKey = "untrusted_key";
    public const string InvalidTrustKey = "invalid_trust_key";
    public const string InvalidSignature = "invalid_signature";
    public const string PackageSize = "package_size";
    public const string PackageHash = "package_hash";
    public const string UnsafeArchive = "unsafe_archive";
    private const string DataKey = "agent_update_failure";

    public static InvalidDataException Reject(string code)
    {
        var exception = new InvalidDataException("Agent update validation failed.");
        exception.Data[DataKey] = code;
        return exception;
    }

    public static string Reason(Exception exception) => exception.Data[DataKey] is string code && code is
        InvalidManifest or UntrustedKey or InvalidTrustKey or InvalidSignature or PackageSize or PackageHash or UnsafeArchive
        ? code : "unexpected";
}

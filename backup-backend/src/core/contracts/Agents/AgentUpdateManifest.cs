using System.Security.Cryptography;
using System.Text;

namespace BackupPlatform.Contracts.Agents;

public sealed record AgentUpdateManifest
{
    public required AgentUpdateManifestPayload Payload { get; init; }
    public required string KeyId { get; init; }
    public required string SignatureBase64 { get; init; }
}

public sealed record AgentUpdateManifestPayload
{
    public required string Version { get; init; }
    public required string Platform { get; init; }
    public required string PackageSha256 { get; init; }
    public required long PackageSize { get; init; }
    public required string DownloadUrl { get; init; }
    public required DateTimeOffset PublishedAt { get; init; }

    public byte[] ComputeCanonicalBytes()
    {
        var canonical = $"{Platform}:{Version}:{PackageSha256.ToLowerInvariant()}:{PackageSize}:{DownloadUrl}:{PublishedAt.ToUnixTimeSeconds()}";
        return Encoding.UTF8.GetBytes(canonical);
    }
}

public enum AgentUpdateEligibility
{
    Eligible,
    AlreadyUpToDate,
    CurrentIsNewer
}

public static class AgentUpdatePolicy
{
    public static bool IsEligible(Version current, Version target, out AgentUpdateEligibility reason)
    {
        if (current >= target)
        {
            reason = current == target ? AgentUpdateEligibility.AlreadyUpToDate : AgentUpdateEligibility.CurrentIsNewer;
            return false;
        }

        reason = AgentUpdateEligibility.Eligible;
        return true;
    }
}

using System.Security.Cryptography;
using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Tests.Support;

internal static class TestAgentUpdateManifestSigner
{
    public static AgentUpdateManifest Sign(AgentUpdateManifestPayload payload, ECDsa privateKey, string keyId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(privateKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);

        var data = payload.ComputeCanonicalBytes();
        var signature = privateKey.SignData(data, HashAlgorithmName.SHA256);

        return new AgentUpdateManifest
        {
            Payload = payload,
            KeyId = keyId,
            SignatureBase64 = Convert.ToBase64String(signature)
        };
    }
}

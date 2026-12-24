namespace BackupPlatform.Contracts.Agents;

public static class AgentAuthorizationScheme
{
    public const string Name = "BackupAgent";

    public static string FormatHeaderValue(Guid credentialId, string secret) =>
        $"{Name} {AgentSecretReference.Format(credentialId, secret)}";

    public static bool TryParseHeaderValue(string? headerValue, out Guid credentialId, out string secret)
    {
        credentialId = Guid.Empty;
        secret = string.Empty;
        var prefixLength = Name.Length + 1;
        if (headerValue is null
            || headerValue.Length != prefixLength + AgentSecretReference.ReferenceLength
            || !headerValue.StartsWith(Name, StringComparison.OrdinalIgnoreCase)
            || headerValue[Name.Length] != ' ')
        {
            return false;
        }
        return AgentSecretReference.TryParse(headerValue[prefixLength..], out credentialId, out secret);
    }
}

using System.Security.Cryptography;
using System.Text;

namespace BackupPlatform.Contracts.Agents;

public static class AgentCapabilitySupportNames
{
    public const string Unknown = "Unknown";
    public const string Supported = "Supported";
    public const string Unsupported = "Unsupported";
}

public sealed record AgentCapabilityReport
{
    public string Identifier { get; init; } = string.Empty;
    public string Support { get; init; } = AgentCapabilitySupportNames.Unknown;
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}

public sealed record AgentCapabilitySyncRequest
{
    public string Revision { get; init; } = string.Empty;
    public IReadOnlyList<AgentCapabilityReport> Capabilities { get; init; } = [];
}

public sealed record AgentCapabilitySyncResponse
{
    public string Revision { get; init; } = string.Empty;
    public bool Changed { get; init; }
}

public static class AgentCapabilityRevision
{
    public const string Prefix = "c1-";

    public const int Length = 51;

    private const int HashBytes = 24;

    public static string Compute(IEnumerable<AgentCapabilityReport> capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        var ordered = capabilities.OrderBy(static capability => capability.Identifier, StringComparer.Ordinal).ToList();
        var canonical = new StringBuilder();
        foreach (var capability in ordered)
        {
            Append(canonical, capability.Identifier);
            Append(canonical, capability.Support);
            var metadata = capability.Metadata is { Count: > 0 } entries
                ? entries.OrderBy(static entry => entry.Key, StringComparer.Ordinal).ToList()
                : [];
            canonical.Append(metadata.Count).Append(';');
            foreach (var entry in metadata)
            {
                Append(canonical, entry.Key);
                Append(canonical, entry.Value);
            }
            canonical.Append('\n');
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Prefix + Convert.ToHexStringLower(hash.AsSpan(0, HashBytes));
    }

    private static void Append(StringBuilder builder, string? value)
    {
        value ??= string.Empty;
        builder.Append(value.Length).Append(':').Append(value).Append(';');
    }
}

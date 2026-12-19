using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace BackupPlatform.Api.Observability;

public sealed class MetricsOptions
{
    public const string SectionName = "Metrics";
    public const string MetricsPath = "/metrics";

    public bool Enabled { get; set; }

    public string? Token { get; set; }

    public string? Listener { get; set; }

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!Enabled) return problems;
        if (string.IsNullOrWhiteSpace(Listener))
        {
            if (string.IsNullOrWhiteSpace(Token)) problems.Add("Metrics:Token is required when Metrics:Enabled is true and Metrics:Listener is not configured.");
        }
        else if (!TryParseListener(Listener, out _, out var reason)) problems.Add($"Metrics:Listener {reason}");
        return problems;
    }

    public void ThrowIfInvalid()
    {
        var problems = Validate();
        if (problems.Count != 0) throw new InvalidOperationException("Invalid metrics options: " + string.Join(" ", problems));
    }

    public bool IsAuthorized(string? authorization)
    {
        if (Token is not { Length: > 0 } expected || authorization is null) return false;
        const string scheme = "Bearer ";
        if (!authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return false;
        var presented = authorization[scheme.Length..].Trim();
        return FixedTimeEquals(expected, presented);
    }

    private static bool FixedTimeEquals(string expected, string presented)
    {
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    public static bool TryParseListener(string value, out Uri? address, out string reason)
    {
        address = null;
        reason = "must be an absolute http or https URL with a loopback or private address and no path.";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https")) return false;
        if (parsed.UserInfo.Length != 0 || parsed.Query.Length != 0 || parsed.Fragment.Length != 0) return false;
        if (parsed.AbsolutePath is not ("/" or "")) return false;
        if (parsed.Port is <= 0 or > 65535) return false;
        var host = parsed.Host;
        if (host.Length > 1 && host[0] == '[' && host[^1] == ']') host = host[1..^1];
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            address = parsed;
            return true;
        }
        if (!IPAddress.TryParse(host, out var ip)) return false;
        if (!IsLoopbackOrPrivate(ip)) return false;
        address = parsed;
        return true;
    }

    private static bool IsLoopbackOrPrivate(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return true;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254);
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || (address.GetAddressBytes()[0] & 0xFE) == 0xFC;
        return false;
    }
}

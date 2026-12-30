using System.Net;

namespace BackupPlatform.StorageProviders.Abstractions;

public static class OutboundAddressPolicy
{
    private static readonly IPAddress CloudMetadataIpv6 = IPAddress.Parse("fd00:ec2::254");
    private static readonly IPAddress CloudMetadataIpv4 = IPAddress.Parse("169.254.169.254");
    private static readonly IPNetwork[] Restricted = new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.168.0.0/16",
        "192.88.99.0/24", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/4", "240.0.0.0/4",
        "::/96", "64:ff9b:1::/48", "100::/64", "2001::/32", "2001:db8::/32", "3fff::/20", "5f00::/16", "fc00::/7", "fe80::/10", "fec0::/10", "ff00::/8"
    }.Select(IPNetwork.Parse).ToArray();

    public static bool IsRestricted(IPAddress address)
    {
        address = Normalize(address);
        return Restricted.Any(network => network.Contains(address));
    }

    public static IReadOnlyList<string> DefaultPrivateNetworks { get; } = ["10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];

    public static bool IsCloudMetadata(IPAddress address)
    {
        address = Normalize(address);
        return address.Equals(CloudMetadataIpv6) || address.Equals(CloudMetadataIpv4);
    }

    public static bool IsPermitted(IPAddress address, IReadOnlyCollection<IPNetwork> allowed)
    {
        address = Normalize(address);
        return !IsRestricted(address) || allowed.Any(network => network.Contains(address));
    }

    public static IPAddress Normalize(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (bytes.Length != 16) return address;
        if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b && bytes[4..12].All(b => b == 0)) return new IPAddress(bytes[12..16]);
        if (bytes[0] == 0x20 && bytes[1] == 0x02) return new IPAddress(bytes[2..6]);
        return address;
    }
}

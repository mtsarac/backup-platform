using System.Net;
using System.Net.Sockets;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.Sftp;

public static class SftpNetworkValidator
{
    public static async Task<IPAddress> ResolveAndPinAsync(
        string host,
        SftpNetworkOptions network,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentNullException.ThrowIfNull(network);

        cancellationToken.ThrowIfCancellationRequested();

        var unbracketedHost = host.StartsWith('[') && host.EndsWith(']') && host.Length > 2
            ? host[1..^1]
            : host;

        IPAddress[] addresses;
        if (IPAddress.TryParse(unbracketedHost, out var parsedIp))
        {
            addresses = [Unmap(parsedIp)];
        }
        else
        {
            try
            {
                var resolved = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
                addresses = resolved.Select(Unmap).ToArray();
            }
            catch (SocketException ex)
            {
                throw new StorageException(StorageFailureKind.NetworkUnavailable, "Failed to resolve SFTP host name.", ex);
            }
        }

        if (addresses.Length == 0)
        {
            throw new StorageException(StorageFailureKind.NetworkUnavailable, "No IP addresses resolved for SFTP host.");
        }

        var selected = addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses[0];

        AssertIpPermitted(selected, network.AllowedPrivateNetworks);

        return selected;
    }

    private static IPAddress Unmap(IPAddress ip)
    {
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    }

    public static void AssertIpPermitted(IPAddress ip, string[] allowedPrivateNetworks)
    {
        ArgumentNullException.ThrowIfNull(ip);
        ArgumentNullException.ThrowIfNull(allowedPrivateNetworks);

        if (OutboundAddressPolicy.IsCloudMetadata(ip))
            throw new StorageException(StorageFailureKind.NetworkDenied, "Target SFTP IP address is a cloud metadata address.");
        var allowed = new List<IPNetwork>(allowedPrivateNetworks.Length);
        foreach (var cidr in allowedPrivateNetworks)
        {
            if (IPNetwork.TryParse(cidr, out var network))
            {
                allowed.Add(network.BaseAddress.IsIPv4MappedToIPv6 && network.PrefixLength >= 96
                    ? new IPNetwork(network.BaseAddress.MapToIPv4(), network.PrefixLength - 96)
                    : network);
            }
        }

        if (!OutboundAddressPolicy.IsPermitted(ip, allowed))
        {
            throw new StorageException(
                StorageFailureKind.NetworkDenied,
                "Target SFTP IP address belongs to a private, loopback, or link-local network and is not explicitly allowed.");
        }
    }
}

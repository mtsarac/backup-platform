using System.Net;
using System.Net.Sockets;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.Ftp;

public static class FtpNetworkValidator
{
    public static async Task<IPAddress> ResolveAsync(string host, FtpNetworkOptions network, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentNullException.ThrowIfNull(network);
        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = [literal.IsIPv4MappedToIPv6 ? literal.MapToIPv4() : literal];
        }
        else
        {
            try
            {
                addresses = [.. (await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false))
                    .Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)];
            }
            catch (SocketException exception)
            {
                throw new StorageException(StorageFailureKind.NetworkUnavailable, "The FTP host name could not be resolved.", exception);
            }
        }
        if (addresses.Length == 0)
            throw new StorageException(StorageFailureKind.NetworkUnavailable, "The FTP host name could not be resolved.");
        var selected = addresses.FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
        if (OutboundAddressPolicy.IsCloudMetadata(selected))
            throw new StorageException(StorageFailureKind.NetworkDenied, "The FTP host is a cloud metadata address.");
        IPNetwork[] allowed;
        try { allowed = network.AllowedPrivateNetworks.Select(IPNetwork.Parse).ToArray(); }
        catch (FormatException exception) { throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP network allowlist is invalid.", exception); }
        if (!OutboundAddressPolicy.IsPermitted(selected, allowed))
            throw new StorageException(StorageFailureKind.NetworkDenied, "The FTP host is on a private, loopback or link-local network that is not allowed.");
        return selected;
    }
}

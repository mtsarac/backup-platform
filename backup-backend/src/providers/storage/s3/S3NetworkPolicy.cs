using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.S3;

public sealed class S3NetworkPolicy
{
    private readonly IPNetwork[] _allowed;
    private readonly TimeSpan _connectTimeout;

    public S3NetworkPolicy(IEnumerable<string> allowedPrivateNetworks, TimeSpan connectTimeout)
    {
        ArgumentNullException.ThrowIfNull(allowedPrivateNetworks);
        if (connectTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(connectTimeout));
        _allowed = allowedPrivateNetworks.Select(IPNetwork.Parse).ToArray();
        _connectTimeout = connectTimeout;
    }

    public SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false, UseProxy = false, ConnectCallback = ConnectAsync };

    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var literal = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        IPAddress[] answers;
        if (IPAddress.TryParse(literal, out var parsed)) answers = [parsed];
        else
        {
            try { answers = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false); }
            catch (SocketException) { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The S3 endpoint host could not be resolved."); }
        }
        if (answers.Length == 0) throw new StorageException(StorageFailureKind.NetworkUnavailable, "The S3 endpoint host could not be resolved.");
        var normalized = answers.Select(OutboundAddressPolicy.Normalize).ToArray();
        if (!normalized.All(address => OutboundAddressPolicy.IsPermitted(address, _allowed)))
            throw new StorageException(StorageFailureKind.NetworkDenied, "Access to this network destination is not permitted by operator policy.");
        return normalized;
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_connectTimeout);
        try
        {
            var addresses = await ResolveAsync(context.DnsEndPoint.Host, limit.Token).ConfigureAwait(false);
            Exception? last = null;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), limit.Token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (SocketException exception) { socket.Dispose(); last = exception; }
                catch { socket.Dispose(); throw; }
            }
            throw new StorageException(StorageFailureKind.NetworkUnavailable, "The S3 storage is unavailable.", last);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageFailureKind.Timeout, "The S3 connection timed out.");
        }
    }
}

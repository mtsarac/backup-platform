using System.Net;
using System.Net.Sockets;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Notifications;

public sealed class NotificationNetworkException(string code, Exception? inner = null) : Exception("Outbound notification network failure: " + code, inner)
{
    public const string Denied = "network_denied";
    public const string DnsFailed = "dns_failed";
    public const string ConnectFailed = "connect_failed";

    public string Code { get; } = code;
}

public sealed class NotificationNetworkGuard(NotificationOptions options, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
{
    private readonly IPNetwork[] _allowed = options.AllowedPrivateNetworks.Select(IPNetwork.Parse).ToArray();
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve = resolve ?? Dns.GetHostAddressesAsync;

    public bool IsHttpsPortAllowed(int port) => options.IsHttpsPortAllowed(port);

    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var literal = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        IPAddress[] answers;
        if (IPAddress.TryParse(literal, out var parsed))
        {
            answers = [parsed];
        }
        else
        {
            try { answers = await _resolve(host, cancellationToken).ConfigureAwait(false); }
            catch (SocketException exception) { throw new NotificationNetworkException(NotificationNetworkException.DnsFailed, exception); }
        }
        if (answers.Length == 0) throw new NotificationNetworkException(NotificationNetworkException.DnsFailed);
        var normalized = answers.Select(OutboundAddressPolicy.Normalize).ToArray();
        if (!normalized.All(address => OutboundAddressPolicy.IsPermitted(address, _allowed)))
            throw new NotificationNetworkException(NotificationNetworkException.Denied);
        return normalized;
    }

    public async Task<Socket> ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        var addresses = await ResolveAsync(host, cancellationToken).ConfigureAwait(false);
        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken).ConfigureAwait(false);
                return socket;
            }
            catch (SocketException exception)
            {
                socket.Dispose();
                last = exception;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw new NotificationNetworkException(NotificationNetworkException.ConnectFailed, last);
    }
}

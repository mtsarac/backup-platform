using System.Net;
using System.Net.Sockets;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Transport;

public sealed class AgentOutboundGuard(
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
    TimeSpan? connectTimeout = null,
    Func<IPEndPoint, CancellationToken, ValueTask<Stream>>? connect = null)
{
    private static readonly IPNetwork[] CustomerNetworks = new[]
    {
        "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7", "127.0.0.0/8", "::1/128"
    }.Select(IPNetwork.Parse).ToArray();
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve = resolve ?? Dns.GetHostAddressesAsync;
    private readonly Func<IPEndPoint, CancellationToken, ValueTask<Stream>> _connect = connect ?? OpenSocketAsync;
    private readonly TimeSpan _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);

    public static bool IsPermitted(IPAddress address)
    {
        address = OutboundAddressPolicy.Normalize(address);
        if (OutboundAddressPolicy.IsCloudMetadata(address)) return false;
        return !OutboundAddressPolicy.IsRestricted(address) || CustomerNetworks.Any(network => network.Contains(address));
    }

    public static HttpMessageHandler CreateHandler() => Wrap(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = new AgentOutboundGuard().ConnectAsync
    });

    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var literal = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        IPAddress[] answers;
        if (IPAddress.TryParse(literal, out var parsed)) answers = [parsed];
        else
        {
            try { answers = await _resolve(host, cancellationToken).ConfigureAwait(false); }
            catch (SocketException exception) { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The destination host could not be resolved.", exception); }
        }
        if (answers.Length == 0) throw new StorageException(StorageFailureKind.NetworkUnavailable, "The destination host could not be resolved.");
        var normalized = answers.Select(OutboundAddressPolicy.Normalize).ToArray();
        if (!normalized.All(IsPermitted))
            throw new StorageException(StorageFailureKind.NetworkDenied, "Access to this network destination is not permitted.");
        return normalized;
    }

    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var addresses = await ResolveAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
        Exception? last = null;
        foreach (var address in addresses)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(_connectTimeout);
            try
            {
                return await _connect(new IPEndPoint(address, context.DnsEndPoint.Port), limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                last = new TimeoutException("The connection timed out.");
            }
            catch (SocketException exception) { last = exception; }
            catch { throw; }
        }
        throw new StorageException(last is TimeoutException ? StorageFailureKind.Timeout : StorageFailureKind.NetworkUnavailable,
            last is TimeoutException ? "The connection timed out." : "The destination is unavailable.", last);
    }

    private static async ValueTask<Stream> OpenSocketAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static HttpMessageHandler Wrap(HttpMessageHandler inner) => new DenialUnwrappingHandler(inner);

    private static StorageException? FindDenied(Exception? exception)
    {
        while (exception is not null)
        {
            if (exception is StorageException { Kind: StorageFailureKind.NetworkDenied } denied) return denied;
            exception = exception.InnerException;
        }
        return null;
    }

    private sealed class DenialUnwrappingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try { return await base.SendAsync(request, cancellationToken).ConfigureAwait(false); }
            catch (HttpRequestException exception) when (FindDenied(exception) is { } denied)
            {
                throw denied;
            }
        }
    }
}

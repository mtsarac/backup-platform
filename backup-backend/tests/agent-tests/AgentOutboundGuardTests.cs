using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using BackupPlatform.Agent.Transport;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BackupPlatform.AgentTests;

public sealed class AgentOutboundGuardTests
{
    private static readonly TimeSpan Connect = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("169.254.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b:1::a9fe:a9fe")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("ff02::1")]
    [InlineData("100.64.0.1")]
    public async Task DangerousNetworksAreRefused(string address)
    {
        Assert.False(AgentOutboundGuard.IsPermitted(IPAddress.Parse(address)));
        var guard = new AgentOutboundGuard((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Parse(address)]), Connect);
        var error = await Assert.ThrowsAsync<StorageException>(() => guard.ResolveAsync("destination.example", default));
        Assert.Equal(StorageFailureKind.NetworkDenied, error.Kind);
    }

    [Theory]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.1.1")]
    [InlineData("192.168.1.1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("8.8.8.8")]
    [InlineData("::ffff:8.8.8.8")]
    public async Task CustomerNetworksAndPublicAddressesStayAllowed(string address)
    {
        Assert.True(AgentOutboundGuard.IsPermitted(IPAddress.Parse(address)));
        var guard = new AgentOutboundGuard((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Parse(address)]), Connect);
        var resolved = Assert.Single(await guard.ResolveAsync("destination.example", default));
        Assert.Equal(OutboundAddressPolicy.Normalize(IPAddress.Parse(address)), resolved);
    }

    [Fact]
    public async Task ANameThatResolvesDifferentlyAtTheApiAndTheAgentIsRefusedOnTheAgent()
    {
        const string host = "split-horizon.example";
        var apiAnswer = IPAddress.Parse("8.8.8.8");
        var agentAnswer = IPAddress.Parse("169.254.169.254");
        Assert.True(OutboundAddressPolicy.IsPermitted(apiAnswer, []));
        Assert.False(OutboundAddressPolicy.IsPermitted(agentAnswer, []));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepted = listener.AcceptTcpClientAsync();
        var guard = new AgentOutboundGuard((_, _) => Task.FromResult<IPAddress[]>([agentAnswer]), Connect);
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectCallback = guard.ConnectAsync };
        using var http = new HttpClient(handler);

        await ExpectDenied(() => http.GetAsync($"http://{host}:{((IPEndPoint)listener.LocalEndpoint).Port}/", HttpCompletionOption.ResponseHeadersRead, default));

        await Task.Delay(300);
        Assert.False(accepted.IsCompleted, "a connection reached the listener");
    }

    [Fact]
    public async Task TheCheckedAddressIsTheOneThatConnects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepted = listener.AcceptTcpClientAsync();
        var requested = new List<string>();
        var guard = new AgentOutboundGuard((host, _) =>
        {
            requested.Add(host);
            return Task.FromResult<IPAddress[]>([IPAddress.Loopback]);
        }, Connect);
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectCallback = guard.ConnectAsync };
        using var http = new HttpClient(handler);
        var closer = Task.Run(async () =>
        {
            using var client = await accepted;
            await using var stream = client.GetStream();
            var response = "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), default);
        });

        using var response = await http.GetAsync($"http://storage.example:{((IPEndPoint)listener.LocalEndpoint).Port}/", HttpCompletionOption.ResponseHeadersRead, default);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(["storage.example"], requested);
        await closer;
        Assert.True(accepted.IsCompleted);
    }

    [Fact]
    public async Task ARedirectToARefusedAddressOpensNoConnection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var response = "HTTP/1.1 302 Found\r\nLocation: http://169.254.169.254/latest/meta-data/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), default);
        });

        var guard = new AgentOutboundGuard((host, _) => Task.FromResult<IPAddress[]>(host == "storage.example"
            ? [IPAddress.Loopback]
            : [IPAddress.Parse("169.254.169.254")]), Connect);
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = true, UseProxy = false, ConnectCallback = guard.ConnectAsync };
        using var http = new HttpClient(handler);

        await ExpectDenied(() => http.GetAsync($"http://storage.example:{port}/", HttpCompletionOption.ResponseHeadersRead, default));
        await server;
    }

    [Fact]
    public void AgentHttpHandlersDisableProxiesAndRedirects()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var handler = AgentMtlsTransport.CreateHandler(services);
        var wrapper = Assert.IsAssignableFrom<DelegatingHandler>(handler);
        var sockets = Assert.IsType<SocketsHttpHandler>(wrapper.InnerHandler);
        Assert.False(sockets.UseProxy);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.NotNull(sockets.ConnectCallback);
    }

    [Fact]
    public async Task TheAgentHandlerExposesADeniedDestinationAsAStorageFailure()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var handler = AgentMtlsTransport.CreateHandler(services);
        using var http = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<StorageException>(() => http.GetAsync("http://169.254.169.254/latest/meta-data/", HttpCompletionOption.ResponseHeadersRead, default));
        Assert.Equal(StorageFailureKind.NetworkDenied, error.Kind);
    }

    private static async Task ExpectDenied(Func<Task> send)
    {
        try { await send(); }
        catch (HttpRequestException exception)
        {
            var denied = Assert.IsType<StorageException>(exception.InnerException);
            Assert.Equal(StorageFailureKind.NetworkDenied, denied.Kind);
            return;
        }
        Assert.Fail("the request was not refused");
    }

    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("fd00:ec2::254")]
    public void SftpAlsoRefusesCloudMetadataAddresses(string address)
    {
        var error = Assert.Throws<StorageException>(() => BackupPlatform.StorageProviders.Sftp.SftpNetworkValidator.AssertIpPermitted(
            IPAddress.Parse(address), [.. BackupPlatform.StorageProviders.Sftp.SftpNetworkOptions.AgentDefaultPrivateNetworks]));
        Assert.Equal(StorageFailureKind.NetworkDenied, error.Kind);
    }
}

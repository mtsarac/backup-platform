using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Transport;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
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
    [InlineData("100.64.0.1")]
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
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), default);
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
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), default);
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
    public async Task ASilentFirstAddressGetsItsOwnTimeoutAndTheSecondAddressIsTried()
    {
        var first = IPAddress.Parse("10.0.0.1");
        var second = IPAddress.Parse("10.0.0.2");
        var attempts = new List<IPAddress>();
        var guard = new AgentOutboundGuard((_, _) => Task.FromResult<IPAddress[]>([first, second]),
            TimeSpan.FromMilliseconds(100),
            async (endpoint, token) =>
            {
                attempts.Add(endpoint.Address);
                if (endpoint.Address.Equals(first)) await Task.Delay(Timeout.Infinite, token);
                return new ResponseStream(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            });
        using var handler = AgentOutboundGuard.Wrap(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, ConnectCallback = guard.ConnectAsync
        });
        using var http = new HttpClient(handler);

        using var response = await http.GetAsync("http://destination.example/", HttpCompletionOption.ResponseHeadersRead, default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([first, second], attempts);
    }

    [Fact]
    public void TheGuardedStorageClientUsesTheSystemProxyAndNoRedirectsOrClientCertificates()
    {
        using var handler = AgentOutboundGuard.CreateHandler();
        var wrapper = Assert.IsAssignableFrom<DelegatingHandler>(handler);
        var sockets = Assert.IsType<SocketsHttpHandler>(wrapper.InnerHandler);
        Assert.True(sockets.UseProxy);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.NotNull(sockets.ConnectCallback);
        Assert.Null(sockets.SslOptions.ClientCertificates);
        Assert.Null(sockets.SslOptions.LocalCertificateSelectionCallback);
    }

    [Fact]
    public void ApiClientsKeepTheOriginalHandlerWithSystemProxyAndNoGuard()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var handler = AgentMtlsTransport.CreateHandler(services);
        var sockets = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.True(sockets.UseProxy);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.Null(sockets.ConnectCallback);
    }

    [Fact]
    public async Task AnApiClientStillReachesARefusedRangeThroughAConfiguredProxy()
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
        var seen = new List<string?>();
        var server = Task.Run(async () =>
        {
            using var client = await proxy.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var buffer = new byte[4096];
            var builder = new StringBuilder();
            while (!builder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var length = await stream.ReadAsync(buffer, default);
                if (length == 0) break;
                builder.Append(Encoding.ASCII.GetString(buffer, 0, length));
            }
            seen.Add(builder.ToString().Split('\r', '\n').FirstOrDefault());
            var response = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), default);
        });

        using var services = new ServiceCollection().BuildServiceProvider();
        using var handler = AgentMtlsTransport.CreateHandler(services);
        var sockets = Assert.IsType<SocketsHttpHandler>(handler);
        sockets.Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}");
        using var http = new HttpClient(handler);

        using var response = await http.GetAsync("http://100.64.0.1/api/agent/", HttpCompletionOption.ResponseHeadersRead, default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await server;
        Assert.Contains("http://100.64.0.1/api/agent/", seen[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRealFactoryRefusesAPresignedUrlToTheMetadataAddress()
    {
        const string denied = "http://169.254.169.254/latest/meta-data/";
        using var api = new FakeHttpHandler
        {
            Respond = (request, _) => Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(new TaskStorageAccessResponse
            {
                ProviderType = "s3",
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                GetUrl = denied,
                HeadUrl = denied
            }, JsonSerializerOptions.Web)))
        };
        using var apiHttp = new HttpClient(api);
        using var guarded = AgentOutboundGuard.CreateHandler();
        Assert.IsType<SocketsHttpHandler>(Assert.IsAssignableFrom<DelegatingHandler>(guarded).InnerHandler).Proxy = null;
        using var storageHttp = new HttpClient(guarded);
        var factory = new HttpTaskStorageProviderFactory(apiHttp, new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
            new FakeCredentialStore(TestIdentity.Create()), storageHttp: storageHttp);
        var part = new RestoreTaskPart
        {
            Ordinal = 1, ArtifactId = Guid.NewGuid(), ReplicaId = Guid.NewGuid(),
            Source = new RestoreTaskSource
            {
                Access = "AgentDirect", StorageProvider = "s3", StorageTarget = Guid.NewGuid().ToString("D"),
                StorageKey = "backups/part-1.bak", SizeBytes = 1, Checksum = new string('a', 64)
            }
        };
        var task = new RestoreTaskSnapshot
        {
            OperationId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), TenantId = Guid.NewGuid(), LeaseToken = Guid.NewGuid(),
            Parts = [part], Target = new RestoreTaskTarget { Host = "database.test" }
        };

        var provider = factory.CreateRestore(task, part);

        var error = await Assert.ThrowsAsync<StorageException>(() => provider.GetMetadataAsync(new StorageObjectKey(part.Source.StorageKey), default));
        Assert.Equal(StorageFailureKind.NetworkDenied, error.Kind);
        Assert.DoesNotContain(api.Requests, request => request.Uri.Host == "169.254.169.254");
    }

    [Fact]
    public async Task APresignedRequestThroughAConfiguredProxyReachesTheTarget()
    {
        const string target = "http://s3.example.test/bucket/object?grant=get";
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
        var seen = new List<string?>();
        var server = Task.Run(async () =>
        {
            using var client = await proxy.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var buffer = new byte[4096];
            var builder = new StringBuilder();
            while (!builder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var length = await stream.ReadAsync(buffer, default);
                if (length == 0) break;
                builder.Append(Encoding.ASCII.GetString(buffer, 0, length));
            }
            seen.Add(builder.ToString().Split('\r', '\n').FirstOrDefault());
            var body = "replica bytes";
            var response = $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), default);
        });

        using var api = new FakeHttpHandler
        {
            Respond = (request, _) => Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(new TaskStorageAccessResponse
            {
                ProviderType = "s3",
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                GetUrl = target,
                HeadUrl = target
            }, JsonSerializerOptions.Web)))
        };
        using var apiHttp = new HttpClient(api);
        using var guarded = AgentOutboundGuard.CreateHandler();
        Assert.IsType<SocketsHttpHandler>(Assert.IsAssignableFrom<DelegatingHandler>(guarded).InnerHandler).Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}");
        using var storageHttp = new HttpClient(guarded);
        var factory = new HttpTaskStorageProviderFactory(apiHttp, new AgentBackendEndpoint(new Uri("https://backup.example.test/")),
            new FakeCredentialStore(TestIdentity.Create()), storageHttp: storageHttp);
        var part = new RestoreTaskPart
        {
            Ordinal = 1, ArtifactId = Guid.NewGuid(), ReplicaId = Guid.NewGuid(),
            Source = new RestoreTaskSource
            {
                Access = "AgentDirect", StorageProvider = "s3", StorageTarget = Guid.NewGuid().ToString("D"),
                StorageKey = "backups/part-1.bak", SizeBytes = 13, Checksum = new string('a', 64)
            }
        };
        var task = new RestoreTaskSnapshot
        {
            OperationId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), TenantId = Guid.NewGuid(), LeaseToken = Guid.NewGuid(),
            Parts = [part], Target = new RestoreTaskTarget { Host = "database.test" }
        };

        var provider = factory.CreateRestore(task, part);
        await using var content = await provider.OpenReadAsync(new StorageObjectKey(part.Source.StorageKey), default);
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy);

        Assert.Equal("replica bytes", Encoding.ASCII.GetString(copy.ToArray()));
        await server;
        Assert.Contains(target, seen[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheGuardedHandlerExposesADeniedDestinationAsAStorageFailure()
    {
        using var handler = AgentOutboundGuard.CreateHandler();
        using var http = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<StorageException>(() => http.GetAsync("http://169.254.169.254/latest/meta-data/", HttpCompletionOption.ResponseHeadersRead, default));
        Assert.Equal(StorageFailureKind.NetworkDenied, error.Kind);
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

    private sealed class ResponseStream(byte[] response) : MemoryStream(response, writable: false)
    {
        public override void Write(byte[] buffer, int offset, int count) { }
        public override void Write(ReadOnlySpan<byte> buffer) { }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.CompletedTask;
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}

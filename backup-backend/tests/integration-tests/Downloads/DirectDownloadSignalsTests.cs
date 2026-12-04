using System.Net;
using BackupPlatform.Api.Downloads;
using System.Text;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Downloads;
using BackupPlatform.Domain.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace BackupPlatform.IntegrationTests;

public sealed class DirectDownloadSignalsTests
{
    private const string Head = "v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\nm=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n";
    private const string Mdns = "a=candidate:1 1 udp 2113937151 7f0c2b1e-3c1d-4f6a-9b7e-0a1b2c3d4e5f.local 54321 typ host generation 0 network-cost 999\r\n";
    private const string Tail = "a=fingerprint:sha-256 AA:BB\r\n";

    [Theory]
    [InlineData("2113937151", "999999999999999999999999999999999999")]
    [InlineData("2113937151", "4294967296")]
    [InlineData("2113937151", "0")]
    [InlineData(" 1 udp ", " 257 udp ")]
    [InlineData(" 54321 typ", " 65536 typ")]
    public async Task OutOfRangeCandidateFieldIsBadRequest(string original, string invalid)
    {
        var now = DateTimeOffset.UtcNow;
        var tenant = TenantId.New();
        var checksum = new string('b', 64);
        var artifact = new BackupArtifact(Guid.NewGuid(), tenant, Guid.NewGuid(), 1024, checksum, checksum, "sha256", now, "{}", "{}");
        var replica = new BackupReplica(Guid.NewGuid(), tenant, artifact.Id, "central", "default", "backup.bak", 1024, checksum, "sha256", "Verified", "ReadBack", now, now, BackupStorageExecutionLocation.Backend, null);
        artifact.AddReplica(replica);
        var session = new DownloadSession(Guid.NewGuid(), artifact, replica, Guid.NewGuid(), "backup.bak", now, TimeSpan.FromHours(1));
        var sdp = Head + Mdns.Replace(original, invalid) + Tail;
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Method = "POST";
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { sdp })));
        var result = await new DirectDownloadSignals(TimeProvider.System).BrowserAsync(context, session);
        Assert.IsType<BadRequest>(result);
    }

    [Fact]
    public void MdnsHostCandidateGainsOneCandidateAtTheObservedClientAddress()
    {
        var result = DirectDownloadSignals.WithObservedHostCandidates(Head + Mdns + Tail, IPAddress.Parse("192.168.122.1"));
        Assert.Equal(Head + Mdns + "a=candidate:o1 1 udp 2113937150 192.168.122.1 54321 typ host generation 0 network-cost 999\r\n" + Tail, result);
    }

    [Fact]
    public void IPv4MappedClientAddressIsWrittenAsIPv4()
    {
        var result = DirectDownloadSignals.WithObservedHostCandidates(Head + Mdns + Tail, IPAddress.Parse("::ffff:10.1.2.3"));
        Assert.Contains(" 10.1.2.3 54321 typ host", result);
    }

    [Fact]
    public void OfferWithoutMdnsCandidateOrWithoutClientAddressIsUnchanged()
    {
        var plain = Head + "a=candidate:1 1 udp 2113937151 192.168.1.25 54321 typ host\r\n" + Tail;
        Assert.Equal(plain, DirectDownloadSignals.WithObservedHostCandidates(plain, IPAddress.Parse("192.168.122.1")));
        Assert.Equal(Head + Mdns + Tail, DirectDownloadSignals.WithObservedHostCandidates(Head + Mdns + Tail, null));
    }

    [Fact]
    public void ServerReflexiveAndTcpCandidatesAreNeverDuplicated()
    {
        var sdp = Head + "a=candidate:2 1 udp 1677729535 x.local 1 typ srflx raddr 0.0.0.0 rport 0\r\na=candidate:3 1 tcp 1 x.local 9 typ host tcptype active\r\n" + Tail;
        Assert.Equal(sdp, DirectDownloadSignals.WithObservedHostCandidates(sdp, IPAddress.Parse("192.168.122.1")));
    }
}

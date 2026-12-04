using System.Net;
using BackupPlatform.Api.Downloads;
using System.Text;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Downloads;
using BackupPlatform.Domain.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using BackupPlatform.Contracts.Downloads;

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
    public async Task BrowserOfferDropsUnrelatedPublicCandidatesBeforeAgentReceivesIt()
    {
        var (result, offer) = await Submit("a=candidate:1 1 udp 1 8.8.8.8 1234 typ host\r\na=candidate:2 1 udp 1 10.0.0.1 1234 typ host\r\n", "203.0.113.1");
        Assert.IsType<Ok<DownloadSignal>>(result);
        Assert.DoesNotContain("8.8.8.8", offer);
        Assert.Contains("10.0.0.1", offer);
    }


    [Fact]
    public async Task CandidateAfterExtraCarriageReturnIsStillFiltered()
    {
        var (result, offer) = await Submit("\ra=candidate:1 1 udp 1 8.8.8.8 1234 typ host\r\na=candidate:2 1 udp 1 10.0.0.1 1234 typ host\r\n", "203.0.113.1");
        Assert.IsType<Ok<DownloadSignal>>(result);
        Assert.DoesNotContain("8.8.8.8", offer);
    }

    [Fact]
    public async Task CandidateWithEmbeddedCarriageReturnIsDropped()
    {
        var (result, offer) = await Submit("a=candidate:1 1 udp 1 8.8.8.8 1234 typ host \rxx\r\na=candidate:2 1 udp 1 10.0.0.1 1234 typ host\r\n", "203.0.113.1");
        Assert.IsType<Ok<DownloadSignal>>(result);
        Assert.DoesNotContain("8.8.8.8", offer);
    }

    [Theory]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.15.255.255", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("192.169.1.1", false)]
    [InlineData("203.0.113.1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.0.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::1", false)]
    [InlineData("2001:db8::1", false)]
    public async Task OnlyPermittedCandidateAddressesAreForwarded(string address, bool allowed)
    {
        var (result, offer) = await Submit($"a=candidate:1 1 udp 1 {address} 1234 typ host\r\n", "203.0.113.1");
        if (allowed)
        {
            Assert.IsType<Ok<DownloadSignal>>(result);
            Assert.Contains($" {address} ", offer);
        }
        else
        {
            Assert.IsType<BadRequest>(result);
            Assert.Null(offer);
        }
    }

    [Fact]
    public async Task BrowserPeerIPv6AndRewrittenMdnsAreAllowed()
    {
        var (result, offer) = await Submit(Mdns, "2001:db8::1");
        Assert.IsType<Ok<DownloadSignal>>(result);
        Assert.Contains(" 2001:db8::1 54321 typ host", offer);
        Assert.DoesNotContain(".local", offer);
    }

    [Fact]
    public async Task BrowserPeerIPv6NumericCandidateIsAllowed()
    {
        var (result, offer) = await Submit("a=candidate:1 1 udp 1 2001:db8::1 1234 typ host\r\n", "2001:db8::1");
        Assert.IsType<Ok<DownloadSignal>>(result);
        Assert.Contains(" 2001:db8::1 ", offer);
    }

    [Fact]
    public async Task OverflowingMdnsPriorityDoesNotThrow()
    {
        var (result, offer) = await Submit(Mdns.Replace("2113937151", "999999999999999999999999"), "203.0.113.1");
        Assert.IsType<BadRequest>(result);
        Assert.Null(offer);
    }

    private static async Task<(IResult Result, string? Offer)> Submit(string candidates, string client)
    {
        var now = DateTimeOffset.UtcNow;
        var tenant = TenantId.New();
        var checksum = new string('b', 64);
        var artifact = new BackupArtifact(Guid.NewGuid(), tenant, Guid.NewGuid(), 1024, checksum, checksum, "sha256", now, "{}", "{}");
        var replica = new BackupReplica(Guid.NewGuid(), tenant, artifact.Id, "central", "default", "backup.bak", 1024,
            checksum, "sha256", "Verified", "ReadBack", now, now, BackupStorageExecutionLocation.Backend, null);
        artifact.AddReplica(replica);
        var session = new DownloadSession(Guid.NewGuid(), artifact, replica, Guid.NewGuid(), "backup.bak", now, TimeSpan.FromHours(1));
        var signals = new DirectDownloadSignals(TimeProvider.System);
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.ContentType = "application/json";
        http.Connection.RemoteIpAddress = IPAddress.Parse(client);
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new DownloadSignal(Head + candidates + Tail))));
        return (await signals.BrowserAsync(http, session), signals.Offer(session.Id));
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

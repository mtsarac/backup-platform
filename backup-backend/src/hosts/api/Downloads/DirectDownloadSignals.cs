using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using BackupPlatform.Contracts.Downloads;
using BackupPlatform.Domain.Downloads;

namespace BackupPlatform.Api.Downloads;

/// <summary>Ephemeral SDP only: a restart fails closed, and sessions remain fenced by the durable download lease.</summary>
public sealed partial class DirectDownloadSignals(TimeProvider time)
{
    [GeneratedRegex(@"^a=candidate:(\S+) (\d+) udp (\d+) \S+\.local (\d+) typ host([^\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex MdnsHostCandidate();

    [GeneratedRegex(@"^a=(?:candidate|remote-candidates)[^\r\n]*(?:\r?\n)?", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex CandidateLine();

    private sealed record Entry(string Offer, string? Answer, DateTimeOffset ExpiresAt);
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public async Task<IResult> BrowserAsync(HttpContext http, DownloadSession session)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (session.IsTerminal || !session.IsPinned(time.GetUtcNow())) return Results.Conflict(new { error = session.FailureCode ?? "download_expired" });
        if (HttpMethods.IsPost(http.Request.Method))
        {
            DownloadSignal? signal;
            try { signal = await http.Request.ReadFromJsonAsync<DownloadSignal>(http.RequestAborted); }
            catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException or BadHttpRequestException) { return Results.BadRequest(); }
            if (signal?.Sdp is null || !ValidSdp(signal.Sdp)) return Results.BadRequest();
            var offer = RestrictCandidates(WithObservedHostCandidates(signal.Sdp, http.Connection.RemoteIpAddress), http.Connection.RemoteIpAddress);
            if (offer is null) return Results.BadRequest();
            foreach (var item in _entries) if (item.Value.ExpiresAt <= time.GetUtcNow()) _entries.TryRemove(item.Key, out _);
            return _entries.TryAdd(session.Id, new Entry(offer, null, session.ExpiresAt))
                ? Results.Ok(new DownloadSignal(null)) : Results.Conflict(new { error = "download_already_started" });
        }
        return Results.Ok(new DownloadSignal(_entries.TryGetValue(session.Id, out var entry) ? entry.Answer : null));
    }

    public static string WithObservedHostCandidates(string sdp, IPAddress? client)
    {
        if (client is null) return sdp;
        var address = client.IsIPv4MappedToIPv6 ? client.MapToIPv4() : client;
        var result = MdnsHostCandidate().Replace(sdp, match => uint.TryParse(match.Groups[3].Value, out var priority)
            ? match.Value + "\r\n" + $"a=candidate:o{match.Groups[1].Value} {match.Groups[2].Value} udp {Math.Max(1, (long)priority - 1)} {address} {match.Groups[4].Value} typ host{match.Groups[5].Value}"
            : match.Value);
        return result.Length <= 60000 ? result : sdp;
    }

    public static string? RestrictCandidates(string sdp, IPAddress? peer)
    {
        var peerAddress = peer is { IsIPv4MappedToIPv6: true } ? peer.MapToIPv4() : peer;
        var kept = 0;
        var result = CandidateLine().Replace(sdp, match =>
        {
            if (!match.Value.StartsWith("a=candidate:", StringComparison.OrdinalIgnoreCase)) return string.Empty;
            var fields = match.Value.TrimEnd('\r', '\n').Split(' ');
            if (fields.Length < 8 || !fields[2].Equals("udp", StringComparison.OrdinalIgnoreCase)
                || !ushort.TryParse(fields[5], out var port) || port == 0 || !IPAddress.TryParse(fields[4], out var address)) return string.Empty;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (!address.Equals(peerAddress) && !IsPrivateIPv4(address)) return string.Empty;
            kept++;
            return match.Value;
        });
        return kept == 0 ? null : result;
    }

    private static bool IsPrivateIPv4(IPAddress address)
    {
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168;
    }

    public string? Offer(Guid sessionId) => _entries.TryGetValue(sessionId, out var entry) && entry.ExpiresAt > time.GetUtcNow() ? entry.Offer : null;
    public bool Answer(Guid sessionId, string sdp)
    {
        if (!ValidSdp(sdp) || !_entries.TryGetValue(sessionId, out var entry) || entry.Answer is not null || entry.ExpiresAt <= time.GetUtcNow()) return false;
        return _entries.TryUpdate(sessionId, entry with { Answer = sdp }, entry);
    }
    public void Release(Guid sessionId) => _entries.TryRemove(sessionId, out _);

    internal static bool ValidSdp(string? sdp) => sdp is { Length: > 0 and <= 60000 }
        && !HasStrayControl(sdp)
        && (sdp.StartsWith("v=0\r\n", StringComparison.Ordinal) || sdp.StartsWith("v=0\n", StringComparison.Ordinal))
        && sdp.Contains("m=application ", StringComparison.Ordinal)
        && sdp.Contains("UDP/DTLS/SCTP", StringComparison.Ordinal)
        && sdp.Contains("a=fingerprint:sha-256 ", StringComparison.Ordinal)
        && !sdp.Contains(" typ relay", StringComparison.Ordinal)
        && !sdp.Contains("m=audio ", StringComparison.Ordinal) && !sdp.Contains("m=video ", StringComparison.Ordinal)
        && MdnsHostCandidate().Matches(sdp).All(match =>
            uint.TryParse(match.Groups[2].Value, out var component) && component is >= 1 and <= 256
            && uint.TryParse(match.Groups[3].Value, out var priority) && priority > 0
            && ushort.TryParse(match.Groups[4].Value, out var port) && port > 0);

    private static bool HasStrayControl(string sdp)
    {
        for (var i = 0; i < sdp.Length; i++)
        {
            var c = sdp[i];
            if (c == '\n' || c == '\r' && i + 1 < sdp.Length && sdp[i + 1] == '\n') continue;
            if (char.IsControl(c)) return true;
        }
        return false;
    }
}

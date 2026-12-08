using System.Net;
using System.Security.Cryptography;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Infrastructure.Agents;
using BackupPlatform.Encryption;

namespace BackupPlatform.IntegrationTests;

public sealed class AgentUpdateApiTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Only_trusted_signed_releases_are_published_immutably_and_survive_store_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-update-test-" + Guid.NewGuid().ToString("N"));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            await using var world = await AgentWorld.CreateAsync(fixture, configuration: new Dictionary<string, string?>
            {
                ["AgentUpdates:PackagesDirectory"] = root,
                ["AgentUpdates:TrustedKeys:release-key"] = key.ExportSubjectPublicKeyInfoPem()
            });
            var administrator = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
            var bytes = "release package bytes"u8.ToArray();
            var payload = new AgentUpdateManifestPayload
            {
                Version = "2.0.0", MinimumSupportedVersion = "1.0.0", Platform = "linux-x64", PackageSize = bytes.Length,
                PackageSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), PublishedAt = world.Clock.GetUtcNow(),
                DownloadUrl = "/api/agent/updates/packages/linux-x64/2.0.0"
            };
            var forged = AgentUpdateManifestSigner.Sign(payload, attacker, "release-key");
            using var rejected = await PublishAsync(administrator, forged, bytes);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            var manifest = AgentUpdateManifestSigner.Sign(payload, key, "release-key");
            using var accepted = await PublishAsync(administrator, manifest, bytes);
            Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
            using var audit = await administrator.GetAsync("/api/platform/audit?pageSize=50");
            Assert.Contains(AgentWorld.ReadJson(audit).GetProperty("items").EnumerateArray(),
                entry => entry.GetProperty("action").GetString() == "agent_update.published" && entry.GetProperty("targetId").GetString() == "linux-x64/2.0.0");
            var store = new FileAgentUpdateManifestStore(root);
            Assert.Equal(manifest, await store.GetLatestManifestAsync("linux-x64"));
            await using (var stored = store.OpenPackage("linux-x64", "2.0.0")) { using var copy = new MemoryStream(); await stored!.CopyToAsync(copy); Assert.Equal(bytes, copy.ToArray()); }
            var changed = AgentUpdateManifestSigner.Sign(payload with { PublishedAt = payload.PublishedAt.AddSeconds(1) }, key, "release-key");
            using var conflict = await PublishAsync(administrator, changed, bytes);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var wrongHash = payload with { Version = "2.0.1", DownloadUrl = "/api/agent/updates/packages/linux-x64/2.0.1", PackageSha256 = new string('a', 64) };
            using var wrongPackage = await PublishAsync(administrator, AgentUpdateManifestSigner.Sign(wrongHash, key, "release-key"), bytes);
            Assert.Equal(HttpStatusCode.BadRequest, wrongPackage.StatusCode);
            Assert.Equal("package_hash_mismatch", AgentWorld.ReadJson(wrongPackage).GetProperty("error").GetString());
            Assert.Null(new FileAgentUpdateManifestStore(root).OpenPackage("linux-x64", "2.0.1"));
            var ordinaryUser = await world.SignInAsync(await world.SeedUserAsync());
            using var denied = await ordinaryUser.SendAsync(HttpMethod.Put, "/api/platform/agent-updates/linux-x64/2.0.0/retirement");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var retired = await administrator.SendAsync(HttpMethod.Put, "/api/platform/agent-updates/linux-x64/2.0.0/retirement");
            Assert.Equal(HttpStatusCode.NoContent, retired.StatusCode);
            Assert.Null(await store.GetLatestManifestAsync("linux-x64"));
            Assert.Null(store.OpenPackage("linux-x64", "2.0.0"));
            using var restored = await administrator.SendAsync(HttpMethod.Delete, "/api/platform/agent-updates/linux-x64/2.0.0/retirement");
            Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
            Assert.Equal(manifest, await store.GetLatestManifestAsync("linux-x64"));
            using var auditAfter = await administrator.GetAsync("/api/platform/audit?pageSize=50");
            var actions = AgentWorld.ReadJson(auditAfter).GetProperty("items").EnumerateArray().Select(entry => entry.GetProperty("action").GetString()).ToArray();
            Assert.Contains("agent_update.retired", actions);
            Assert.Contains("agent_update.restored", actions);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Releases_that_no_agent_could_install_are_refused_at_publication_and_a_malformed_trusted_key_is_a_server_fault()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-update-test-" + Guid.NewGuid().ToString("N"));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            await using var world = await AgentWorld.CreateAsync(fixture, configuration: new Dictionary<string, string?>
            {
                ["AgentUpdates:PackagesDirectory"] = root,
                ["AgentUpdates:TrustedKeys:release-key"] = key.ExportSubjectPublicKeyInfoPem(),
                ["AgentUpdates:TrustedKeys:broken-key"] = "-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----"
            });
            var administrator = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
            var bytes = "release package bytes"u8.ToArray();
            AgentUpdateManifestPayload Payload(string version, string? url = null) => new()
            {
                Version = version, MinimumSupportedVersion = "0.0.0", Platform = "linux-x64", PackageSize = bytes.Length,
                PackageSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), PublishedAt = world.Clock.GetUtcNow(),
                DownloadUrl = url ?? $"/api/agent/updates/packages/linux-x64/{version}"
            };
            using var retiredSeries = await PublishAsync(administrator, AgentUpdateManifestSigner.Sign(Payload("1.0.5"), key, "release-key"), bytes);
            Assert.Equal(HttpStatusCode.BadRequest, retiredSeries.StatusCode);
            Assert.Equal("invalid_manifest", AgentWorld.ReadJson(retiredSeries).GetProperty("error").GetString());
            using var foreignUrl = await PublishAsync(administrator, AgentUpdateManifestSigner.Sign(Payload("0.4.0", "https://elsewhere.example/package"), key, "release-key"), bytes);
            Assert.Equal(HttpStatusCode.BadRequest, foreignUrl.StatusCode);
            Assert.Equal("invalid_manifest", AgentWorld.ReadJson(foreignUrl).GetProperty("error").GetString());
            Assert.Null(await new FileAgentUpdateManifestStore(root).GetLatestManifestAsync("linux-x64"));
            using var broken = await PublishAsync(administrator, AgentUpdateManifestSigner.Sign(Payload("0.4.0"), key, "broken-key"), bytes);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, broken.StatusCode);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    /// <summary>The package travels as the raw request body and the signed manifest as a base64 header, the shape the API streams to disk.</summary>
    private static async Task<HttpResponseMessage> PublishAsync(BrowserSession administrator, AgentUpdateManifest manifest, byte[] package)
    {
        using var tokenResponse = await administrator.Client.GetAsync("/api/auth/antiforgery");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/platform/agent-updates") { Content = new ByteArrayContent(package) };
        request.Content.Headers.ContentType = new("application/octet-stream");
        request.Headers.Add("X-Agent-Update-Manifest", Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))));
        request.Headers.Add("X-CSRF-TOKEN", AgentWorld.ReadJson(tokenResponse).GetProperty("requestToken").GetString()!);
        return await administrator.Client.SendAsync(request);
    }
}

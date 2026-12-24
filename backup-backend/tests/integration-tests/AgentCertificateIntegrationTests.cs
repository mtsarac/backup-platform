using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BackupPlatform.Agents.Credentials;
using BackupPlatform.Api.Security;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

public sealed class AgentCertificateIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task OnlyAnAuthenticatedAgentCanObtainACertificateForItsOwnIdentity()
    {
        using var authorityKey = RSA.Create(2048);
        var issuerRequest = new CertificateRequest("CN=agent-test-ca", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = issuerRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
        await using var world = await AgentWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.AddSingleton(new AgentCertificateAuthority(authority, TimeProvider.System, TimeSpan.FromDays(7)));
        });
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=attacker-chosen-name", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
        using var denied = await world.Anonymous.PostAsJsonAsync("/api/agent/certificate/enroll", new { signingRequestPem = csr });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var response = await world.SendAgentAsync(HttpMethod.Post, "/api/agent/certificate/enroll", agent.CredentialId, agent.Secret, body: new { signingRequestPem = csr });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var pem = AgentWorld.ReadJson(response).GetProperty("certificatePem").GetString()!;
        using var certificate = X509Certificate2.CreateFromPem(pem);
        Assert.DoesNotContain("attacker", certificate.Subject);
        var identity = world.Factory.Services.GetRequiredService<AgentCertificateAuthority>().Validate(certificate);
        Assert.NotNull(identity);
        Assert.Equal(agent.AgentId, identity.AgentId.Value);
        Assert.Equal(agent.CredentialId, identity.CredentialId);
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        using var audit = await admin.GetAsync($"/api/platform/audit?tenantId={agent.TenantId}&pageSize=50");
        Assert.Contains(AgentWorld.ReadJson(audit).GetProperty("items").EnumerateArray(),
            entry => entry.GetProperty("action").GetString() == "agent.certificate_issued" && entry.GetProperty("targetId").GetString() == agent.AgentId.ToString());
    }

    [Fact]
    public async Task IssuingACertificateRecordsItsExpiryAndARenewalReplacesIt()
    {
        var clock = new MutableClock();
        using var authorityKey = RSA.Create(2048);
        var issuerRequest = new CertificateRequest("CN=agent-test-ca", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = issuerRequest.CreateSelfSigned(clock.GetUtcNow().AddMinutes(-5), clock.GetUtcNow().AddDays(365));
        await using var world = await AgentWorld.CreateAsync(fixture, clock: clock, configureServices: services =>
            services.AddSingleton(new AgentCertificateAuthority(authority, clock, TimeSpan.FromDays(7))));
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);

        using (var first = await IssueCertificateAsync(world, agent))
            Assert.Equal(first.NotAfter.ToUniversalTime(), await CertificateExpiryOfAsync(world, agent.AgentId));

        var renewedAt = clock.GetUtcNow().AddDays(2);
        var renewedExpiry = renewedAt.AddDays(5);
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IAgentRegistryStore>().RecordCertificateIssuedAsync(
                new TenantId(agent.TenantId), new AgentId(agent.AgentId), agent.CredentialId, "renewed", renewedExpiry, renewedAt, default);
        }

        Assert.Equal(renewedExpiry, await CertificateExpiryOfAsync(world, agent.AgentId));
    }

    private static async Task<X509Certificate2> IssueCertificateAsync(AgentWorld world, EnrolledAgent agent)
    {
        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=backup-agent", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
        using var response = await world.SendAgentAsync(HttpMethod.Post, "/api/agent/certificate/enroll", agent.CredentialId, agent.Secret, body: new { signingRequestPem = csr });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return X509Certificate2.CreateFromPem(AgentWorld.ReadJson(response).GetProperty("certificatePem").GetString()!);
    }

    private static async Task<DateTimeOffset?> CertificateExpiryOfAsync(AgentWorld world, Guid agentId)
    {
        await using var context = world.Database.CreatePlatformContext();
        return (await context.Agents.AsNoTracking().SingleAsync(row => row.Id == new AgentId(agentId))).CertificateExpiresAt;
    }

    private static async Task<Agent> AgentRowAsync(AgentWorld world, Guid agentId)
    {
        await using var context = world.Database.CreatePlatformContext();
        return await context.Agents.AsNoTracking().SingleAsync(row => row.Id == new AgentId(agentId));
    }

    private static async Task<int> CredentialGenerationAsync(AgentWorld world, Guid credentialId)
    {
        await using var context = world.Database.CreatePlatformContext();
        return (await context.AgentCredentials.AsNoTracking().SingleAsync(row => row.Id == credentialId)).Generation;
    }

    [Fact]
    public async Task CertificateRotationRequiresPendingProofAndImmediatelyFencesTheOldGeneration()
    {
        var clock = new MutableClock();
        using var issuerKey = RSA.Create(2048);
        var issuerRequest = new CertificateRequest("CN=rotation-ca", issuerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var issuer = issuerRequest.CreateSelfSigned(clock.GetUtcNow().AddMinutes(-5), clock.GetUtcNow().AddDays(30));
        await using var world = await AgentWorld.CreateAsync(fixture, clock: clock, configureServices: services =>
            services.AddSingleton(new AgentCertificateAuthority(issuer, clock, TimeSpan.FromDays(7))));
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=ignored", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
        using var enrolled = await world.SendAgentAsync(HttpMethod.Post, "/api/agent/certificate/enroll", agent.CredentialId, agent.Secret, body: new { signingRequestPem = csr });
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        using var oldCertificate = X509Certificate2.CreateFromPem(AgentWorld.ReadJson(enrolled).GetProperty("certificatePem").GetString()!);
        Assert.Equal(oldCertificate.NotAfter.ToUniversalTime(), (await AgentRowAsync(world, agent.AgentId)).CertificateExpiresAt);
        Assert.Equal(200, await CertificateCallAsync("/api/agent/me", "GET", oldCertificate));
        using (var bearerMe = await world.AgentMeAsync(agent.CredentialId, agent.Secret))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, bearerMe.StatusCode);
        }
        using (var bearerRotate = await world.AgentCallAsync(HttpMethod.Post, "/api/agent/credential/rotate", agent.CredentialId, agent.Secret))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, bearerRotate.StatusCode);
        }
        var rotateResponse = await world.Factory.Server.SendAsync(context =>
        {
            context.Request.Scheme = "https";
            context.Request.Method = "POST";
            context.Request.Path = "/api/agent/credential/rotate";
            context.Connection.ClientCertificate = oldCertificate;
        });
        Assert.Equal(201, rotateResponse.Response.StatusCode);
        using var rotateDoc = await System.Text.Json.JsonDocument.ParseAsync(rotateResponse.Response.Body);
        var pendingId = rotateDoc.RootElement.GetProperty("credentialId").GetGuid();
        var pendingSecret = rotateDoc.RootElement.GetProperty("secret").GetString()!;
        clock.Advance(TimeSpan.FromHours(1));
        using (var bearerPendingEnroll = await world.SendAgentAsync(HttpMethod.Post, "/api/agent/certificate/enroll", pendingId, pendingSecret, body: new { signingRequestPem = csr }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, bearerPendingEnroll.StatusCode);
        }
        var csrBytes = System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { signingRequestPem = csr }));
        var rotatedResponse = await world.Factory.Server.SendAsync(context =>
        {
            context.Request.Scheme = "https";
            context.Request.Method = "POST";
            context.Request.Path = "/api/agent/certificate/enroll";
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = csrBytes.Length;
            context.Request.Body = new MemoryStream(csrBytes);
            context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new HasBodyFeature());
            context.Request.Headers.Authorization = BackupPlatform.Contracts.Agents.AgentAuthorizationScheme.FormatHeaderValue(pendingId, pendingSecret);
            context.Connection.ClientCertificate = oldCertificate;
        });
        Assert.Equal(200, rotatedResponse.Response.StatusCode);
        using var rotatedDoc = await System.Text.Json.JsonDocument.ParseAsync(rotatedResponse.Response.Body);
        using var newCertificate = X509Certificate2.CreateFromPem(rotatedDoc.RootElement.GetProperty("certificatePem").GetString()!);
        var afterPending = await AgentRowAsync(world, agent.AgentId);
        Assert.Equal(oldCertificate.NotAfter.ToUniversalTime(), afterPending.CertificateExpiresAt);
        Assert.Equal(newCertificate.NotAfter.ToUniversalTime(), afterPending.PendingCertificateExpiresAt);
        Assert.Equal((pendingId, 2), (afterPending.PendingCertificateCredentialId, (await CredentialGenerationAsync(world, pendingId))));
        Assert.Equal(401, await CertificateCallAsync("/api/agent/me", "GET", newCertificate));
        Assert.Equal(200, await CertificateCallAsync("/api/agent/credential/confirm", "POST", newCertificate));
        var afterConfirm = await AgentRowAsync(world, agent.AgentId);
        Assert.Equal(newCertificate.NotAfter.ToUniversalTime(), afterConfirm.CertificateExpiresAt);
        Assert.Null(afterConfirm.PendingCertificateExpiresAt);
        Assert.Equal(401, await CertificateCallAsync("/api/agent/me", "GET", oldCertificate));
        Assert.Equal(200, await CertificateCallAsync("/api/agent/me", "GET", newCertificate));
        using var revoked = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/agents/{agent.AgentId}/revoke");
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal(401, await CertificateCallAsync("/api/agent/me", "GET", newCertificate));

        async Task<int> CertificateCallAsync(string path, string method, X509Certificate2 certificate)
        {
            var response = await world.Factory.Server.SendAsync(context =>
            {
                context.Request.Scheme = "https";
                context.Request.Method = method;
                context.Request.Path = path;
                context.Connection.ClientCertificate = certificate;
            });
            return response.Response.StatusCode;
        }
    }

    [Theory]
    [InlineData("X-Client-Cert", "UrlEncodedPem")]
    [InlineData("X-Forwarded-Tls-Client-Cert", "UrlEncodedPem")]
    [InlineData("X-Forwarded-Tls-Client-Cert", "Traefik")]
    public async Task ProxyForwardedCertificateIsHonouredOnlyFromTheTrustedProxyAndStillValidatedAgainstTheIssuer(string headerName, string format)
    {
        using var issuerKey = RSA.Create(2048);
        var issuerRequest = new CertificateRequest("CN=proxy-ca", issuerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var issuer = issuerRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
        await using var world = await AgentWorld.CreateAsync(fixture,
            configuration: new Dictionary<string, string?>
            {
                ["Authentication:TrustedProxies"] = "10.9.8.0/24",
                ["Authentication:ClientCertificateHeader:Name"] = headerName,
                ["Authentication:ClientCertificateHeader:Format"] = format
            },
            configureServices: services => services.AddSingleton(new AgentCertificateAuthority(issuer, TimeProvider.System, TimeSpan.FromDays(7))));
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=ignored", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
        using var enrolled = await world.SendAgentAsync(HttpMethod.Post, "/api/agent/certificate/enroll", agent.CredentialId, agent.Secret, body: new { signingRequestPem = csr });
        var valid = AgentWorld.ReadJson(enrolled).GetProperty("certificatePem").GetString()!;
        using var foreignKey = RSA.Create(2048);
        var foreignRequest = new CertificateRequest("CN=foreign", foreignKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        foreignRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var foreign = foreignRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));

        using var validCertificate = X509Certificate2.CreateFromPem(valid);
        var validHeader = format == "Traefik" ? Convert.ToBase64String(validCertificate.RawData) + "," + Convert.ToBase64String(issuer.RawData) : Uri.EscapeDataString(valid);
        var foreignHeader = format == "Traefik" ? Convert.ToBase64String(foreign.RawData) : Uri.EscapeDataString(foreign.ExportCertificatePem());
        Assert.Equal(200, await ForwardedAsync(validHeader, "10.9.8.7"));
        Assert.Equal(401, await ForwardedAsync(validHeader, "203.0.113.5"));
        Assert.Equal(401, await ForwardedAsync(validHeader, null));
        Assert.Equal(401, await ForwardedAsync(foreignHeader, "10.9.8.7"));
        Assert.Equal(401, await ForwardedAsync("not a certificate", "10.9.8.7"));

        async Task<int> ForwardedAsync(string header, string? peer)
        {
            var response = await world.Factory.Server.SendAsync(context =>
            {
                context.Request.Scheme = "https";
                context.Request.Method = "GET";
                context.Request.Path = "/api/agent/me";
                context.Request.Headers[headerName] = header;
                if (peer is not null) context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(peer);
            });
            return response.Response.StatusCode;
        }
    }

    private sealed class HasBodyFeature : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }
}

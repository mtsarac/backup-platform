using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Host;
using BackupPlatform.AgentTests.Support;

namespace BackupPlatform.AgentTests;

public sealed class AgentClientCertificateEnrollmentTests : IDisposable
{
    private const string Password = "pfx-password-for-tests";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"agent-cert-{Guid.NewGuid():N}");
    private readonly FakeHttpHandler _handler = new();
    private readonly IAgentCredentialStore _store;
    private readonly HttpClient _http;

    public AgentClientCertificateEnrollmentTests()
    {
        using var lease = AgentEnrollmentLease.Acquire(_directory);
        _store = AgentCredentialStoreFactory.Create(_directory);
        _store.SaveAsync(TestIdentity.Create(), CancellationToken.None).GetAwaiter().GetResult();
        _http = new HttpClient(_handler) { BaseAddress = new Uri("https://backup.example.test/") };
    }

    public void Dispose()
    {
        _http.Dispose();
        if (Directory.Exists(_directory)) { Directory.Delete(_directory, recursive: true); }
    }

    private string CertificateFile => Path.Combine(_directory, AgentCertificateCommand.CertificateFileName);

    private void IssueFromCsr() => _handler.Respond = (request, _) =>
    {
        var csr = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement.GetProperty("signingRequestPem").GetString()!;
        var loaded = CertificateRequest.LoadSigningRequestPem(csr, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.UnsafeLoadCertificateExtensions, RSASignaturePadding.Pkcs1);
        var caRequest = new CertificateRequest("CN=test-ca", RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var issued = loaded.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7), [1, 2, 3, 4]);
        return Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { certificatePem = issued.ExportCertificatePem() })));
    };

    [Fact]
    public async Task Issues_the_certificate_once_with_the_stored_bearer_and_keeps_the_private_key()
    {
        IssueFromCsr();
        Assert.True(await AgentCertificateCommand.EnsureAsync(_http, _store, _directory, Password, CancellationToken.None));
        var request = Assert.Single(_handler.Requests);
        Assert.Equal("/api/agent/certificate/enroll", request.Uri.AbsolutePath);
        Assert.StartsWith("BackupAgent ", request.Headers["Authorization"], StringComparison.Ordinal);
        using var pfx = X509CertificateLoader.LoadPkcs12FromFile(CertificateFile, Password);
        Assert.True(pfx.HasPrivateKey);

        Assert.True(await AgentCertificateCommand.EnsureAsync(_http, _store, _directory, Password, CancellationToken.None));
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task A_backend_without_a_certificate_authority_needs_no_certificate()
    {
        _handler.Respond = (_, _) => Task.FromResult(FakeHttpHandler.Json(HttpStatusCode.ServiceUnavailable, """{"error":"mtls_not_configured"}"""));
        Assert.False(await AgentCertificateCommand.EnsureAsync(_http, _store, _directory, Password, CancellationToken.None));
        Assert.False(File.Exists(CertificateFile));
    }

    [Fact]
    public async Task A_rejected_request_fails_visibly_and_leaves_no_certificate()
    {
        _handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        await Assert.ThrowsAsync<InvalidOperationException>(() => AgentCertificateCommand.EnsureAsync(_http, _store, _directory, Password, CancellationToken.None));
        Assert.False(File.Exists(CertificateFile));
    }
}

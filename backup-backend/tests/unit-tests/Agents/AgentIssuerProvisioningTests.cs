using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Domain.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.UnitTests.Agents;

[CollectionDefinition("Agent mTLS issuer password", DisableParallelization = true)]
public sealed class AgentIssuerPasswordCollection;

[Collection("Agent mTLS issuer password")]
public sealed class AgentIssuerProvisioningTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bp-agent-ca-").FullName;
    private readonly string? _previousPassword = Environment.GetEnvironmentVariable("AGENT_MTLS_ISSUER_PASSWORD");

    public AgentIssuerProvisioningTests() => Environment.SetEnvironmentVariable("AGENT_MTLS_ISSUER_PASSWORD", null);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AGENT_MTLS_ISSUER_PASSWORD", _previousPassword);
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task InstallProvisionsAnIssuerTheApiLoadsAndNeverRegeneratesIt()
    {
        using var output = new StringWriter();

        var generated = await AgentIssuerProvisioning.EnsureAsync(_directory, null, output);

        Assert.Equal(AgentIssuerProvisioningOutcome.Generated, generated.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(generated.Thumbprint));
        Assert.True(File.Exists(Path.Combine(_directory, AgentIssuerProvisioning.IssuerFileName)));
        Assert.True(File.Exists(Path.Combine(_directory, AgentIssuerProvisioning.PasswordFileName)));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_directory, AgentIssuerProvisioning.IssuerFileName)));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_directory, AgentIssuerProvisioning.PasswordFileName)));
        }

        var identity = new AgentIdentity(new AgentId(Guid.NewGuid()), new TenantId(Guid.NewGuid()), Guid.NewGuid(), 1);
        using (var services = BuildServices(pfxPath: null, directory: _directory))
        {
            var authority = services.GetRequiredService<AgentCertificateAuthority>();
            using var csrKey = RSA.Create(2048);
            var csr = new CertificateRequest("CN=agent", csrKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
            using var issued = X509Certificate2.CreateFromPem(authority.Issue(csr, identity));
            using var provisionedCa = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(Path.Combine(_directory, AgentIssuerProvisioning.CertificateFileName)));
            Assert.Equal(generated.Thumbprint, provisionedCa.Thumbprint);
            Assert.Equal(provisionedCa.Subject, issued.Issuer);
            Assert.Equal(identity, authority.Validate(issued));
        }

        var pfxBefore = await File.ReadAllBytesAsync(Path.Combine(_directory, AgentIssuerProvisioning.IssuerFileName));
        var second = await AgentIssuerProvisioning.EnsureAsync(_directory, null, output);

        Assert.Equal(AgentIssuerProvisioningOutcome.AlreadyPresent, second.Outcome);
        Assert.Equal(generated.Thumbprint, second.Thumbprint);
        Assert.Equal(pfxBefore, await File.ReadAllBytesAsync(Path.Combine(_directory, AgentIssuerProvisioning.IssuerFileName)));
    }

    [Fact]
    public async Task A_password_file_left_by_an_interrupted_first_start_does_not_block_the_next_start()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, AgentIssuerProvisioning.PasswordFileName), "stale");
        using var output = new StringWriter();

        var generated = await AgentIssuerProvisioning.EnsureAsync(_directory, null, output);

        Assert.Equal(AgentIssuerProvisioningOutcome.Generated, generated.Outcome);
        using var services = BuildServices(pfxPath: null, directory: _directory);
        Assert.NotNull(services.GetRequiredService<AgentCertificateAuthority>());
    }

    [Fact]
    public async Task A_half_missing_issuer_stops_without_generating()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, AgentIssuerProvisioning.CertificateFileName), "existing certificate");
        using var output = new StringWriter();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => AgentIssuerProvisioning.EnsureAsync(_directory, null, output));

        Assert.Contains("half missing", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_directory, AgentIssuerProvisioning.IssuerFileName)));
    }

    [Fact]
    public async Task A_missing_certificate_file_comes_back_with_the_same_thumbprint()
    {
        using var output = new StringWriter();
        var generated = await AgentIssuerProvisioning.EnsureAsync(_directory, null, output);
        var pfxPath = Path.Combine(_directory, AgentIssuerProvisioning.IssuerFileName);
        var certificatePath = Path.Combine(_directory, AgentIssuerProvisioning.CertificateFileName);
        var pfxBefore = await File.ReadAllBytesAsync(pfxPath);
        File.Delete(certificatePath);

        var restored = await AgentIssuerProvisioning.EnsureAsync(_directory, null, output);

        Assert.Equal(AgentIssuerProvisioningOutcome.AlreadyPresent, restored.Outcome);
        Assert.Equal(generated.Thumbprint, restored.Thumbprint);
        using var certificate = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(certificatePath));
        Assert.Equal(generated.Thumbprint, certificate.Thumbprint);
        Assert.Equal(pfxBefore, await File.ReadAllBytesAsync(pfxPath));
    }

    [Fact]
    public async Task A_damaged_issuer_pfx_stops_and_is_never_replaced()
    {
        var pfxPath = Path.Combine(_directory, AgentIssuerProvisioning.IssuerFileName);
        await File.WriteAllTextAsync(pfxPath, "not a certificate");
        await File.WriteAllTextAsync(Path.Combine(_directory, AgentIssuerProvisioning.PasswordFileName), "pw");
        var damaged = await File.ReadAllBytesAsync(pfxPath);
        using var output = new StringWriter();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => AgentIssuerProvisioning.EnsureAsync(_directory, null, output));

        Assert.Contains("missing or damaged", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(damaged, await File.ReadAllBytesAsync(pfxPath));
        Assert.False(File.Exists(Path.Combine(_directory, AgentIssuerProvisioning.CertificateFileName)));
    }

    [Fact]
    public async Task An_empty_generated_password_file_stops_provisioning()
    {
        using var output = new StringWriter();
        await AgentIssuerProvisioning.EnsureAsync(_directory, null, output);
        await File.WriteAllTextAsync(Path.Combine(_directory, AgentIssuerProvisioning.PasswordFileName), "");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => AgentIssuerProvisioning.EnsureAsync(_directory, null, output));

        Assert.Contains("has no password", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnExplicitlyConfiguredIssuerIsNeverProvisionedOver()
    {
        using var output = new StringWriter();

        var result = await AgentIssuerProvisioning.EnsureAsync(_directory, "/elsewhere/issuer.pfx", output);

        Assert.Equal(AgentIssuerProvisioningOutcome.ConfiguredElsewhere, result.Outcome);
        Assert.False(File.Exists(Path.Combine(_directory, AgentIssuerProvisioning.IssuerFileName)));
    }

    [Fact]
    public async Task TheExplicitPfxPathWinsOverTheProvisionedDirectory()
    {
        using var output = new StringWriter();
        var generated = await AgentIssuerProvisioning.EnsureAsync(_directory, null, output);
        var externalDirectory = Directory.CreateTempSubdirectory("bp-agent-ca-external-").FullName;
        try
        {
            var externalPath = Path.Combine(externalDirectory, "issuer.pfx");
            using (var key = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=external-ca", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                using var ca = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
                File.WriteAllBytes(externalPath, ca.Export(X509ContentType.Pfx, "issuer-test-pass-123"));
                Environment.SetEnvironmentVariable("AGENT_MTLS_ISSUER_PASSWORD", "issuer-test-pass-123");
                var identity = new AgentIdentity(new AgentId(Guid.NewGuid()), new TenantId(Guid.NewGuid()), Guid.NewGuid(), 1);
                using var services = BuildServices(pfxPath: externalPath, directory: _directory);
                var authority = services.GetRequiredService<AgentCertificateAuthority>();
                using var csrKey = RSA.Create(2048);
                var csr = new CertificateRequest("CN=agent", csrKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
                using var issued = X509Certificate2.CreateFromPem(authority.Issue(csr, identity));
                Assert.Equal(ca.Subject, issued.Issuer);
                Assert.NotEqual("CN=Backup Platform Agent Issuer", issued.Issuer);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENT_MTLS_ISSUER_PASSWORD", null);
            Directory.Delete(externalDirectory, recursive: true);
        }
    }

    private static ServiceProvider BuildServices(string? pfxPath, string directory)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AgentSecurity:Mtls:Enabled"] = "true",
                ["AgentSecurity:Mtls:IssuerPfxPath"] = pfxPath,
                ["AgentSecurity:Mtls:IssuerDirectory"] = directory
            })
            .Build();
        return new ServiceCollection()
            .AddSingleton(TimeProvider.System)
            .AddAgentCertificates(config)
            .BuildServiceProvider();
    }
}

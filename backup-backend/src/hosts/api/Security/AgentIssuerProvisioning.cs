using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace BackupPlatform.Api.Security;

public enum AgentIssuerProvisioningOutcome { Generated, AlreadyPresent, ConfiguredElsewhere }

public sealed record AgentIssuerProvisioningResult(AgentIssuerProvisioningOutcome Outcome, string? Thumbprint);

public static class AgentIssuerProvisioning
{
    public const string DirectoryKey = "AgentSecurity:Mtls:IssuerDirectory";
    public const string IssuerFileName = "issuer.pfx";
    public const string PasswordFileName = "issuer-password.txt";
    public const string CertificateFileName = "issuer.cer";

    public static async Task<AgentIssuerProvisioningResult> EnsureAsync(string directory, string? configuredIssuerPfxPath, TextWriter output, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(configuredIssuerPfxPath))
        {
            await output.WriteLineAsync($"Agent mTLS issuer is configured at {configuredIssuerPfxPath}; nothing was generated in {directory} (its CA was created elsewhere).");
            return new(AgentIssuerProvisioningOutcome.ConfiguredElsewhere, null);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var issuerPath = Path.Combine(directory, IssuerFileName);
        var certificatePath = Path.Combine(directory, CertificateFileName);
        if (File.Exists(issuerPath))
        {
            var existingPassword = ResolvePassword(directory)
                ?? throw new InvalidOperationException($"The agent mTLS issuer at {issuerPath} has no password. Restore {PasswordFileName} or supply an explicit issuer.");
            using var issuer = LoadIssuer(issuerPath, existingPassword);
            var thumbprint = issuer.Thumbprint;
            if (!File.Exists(certificatePath))
                await PrivateFile.WriteAsync(certificatePath, Encoding.UTF8.GetBytes(issuer.ExportCertificatePem()), cancellationToken);
            await output.WriteLineAsync($"Existing agent mTLS issuer {thumbprint} in {directory}; nothing was regenerated.");
            return new(AgentIssuerProvisioningOutcome.AlreadyPresent, thumbprint);
        }
        if (File.Exists(certificatePath))
            throw new InvalidOperationException($"The agent mTLS issuer is half missing: {issuerPath} is missing but {certificatePath} exists. Restore the issuer files or supply an explicit issuer.");

        using var key = RSA.Create(4096);
        var request = new CertificateRequest(new X500DistinguishedName("CN=Backup Platform Agent Issuer"), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, X509SubjectKeyIdentifierHashAlgorithm.Sha1, false));
        var now = DateTimeOffset.UtcNow;
        using var ca = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        PrivateFile.EnsureDirectory(directory);
        await PrivateFile.WriteAsync(Path.Combine(directory, PasswordFileName), Encoding.UTF8.GetBytes(password), cancellationToken);
        await PrivateFile.WriteAsync(issuerPath, ca.Export(X509ContentType.Pfx, password), cancellationToken);
        await PrivateFile.WriteAsync(certificatePath, Encoding.UTF8.GetBytes(ca.ExportCertificatePem()), cancellationToken);
        await output.WriteLineAsync($"Agent mTLS issuer CA {ca.Thumbprint} generated in {directory}: agent certificates issued by the platform chain to it.");
        await output.WriteLineAsync("Back up the whole directory with the server data; losing it means every enrolled agent must re-enroll against a new issuer.");
        return new(AgentIssuerProvisioningOutcome.Generated, ca.Thumbprint);
    }

    internal static X509Certificate2 LoadIssuer(string path, string password)
    {
        X509Certificate2 issuer;
        try
        {
            issuer = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The agent mTLS issuer at {path} is missing or damaged.", exception);
        }
        if (!issuer.HasPrivateKey || issuer.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault()?.CertificateAuthority != true)
        {
            issuer.Dispose();
            throw new InvalidOperationException("The mTLS issuer must be a CA certificate with a private key.");
        }
        return issuer;
    }

    public static string? ResolvePassword(string? directory)
    {
        if (Environment.GetEnvironmentVariable("AGENT_MTLS_ISSUER_PASSWORD") is { Length: > 0 } password) return password;
        if (!string.IsNullOrWhiteSpace(directory))
        {
            var path = Path.Combine(directory, PasswordFileName);
            if (File.Exists(path))
            {
                var filePassword = File.ReadAllText(path).Trim();
                if (filePassword.Length > 0) return filePassword;
            }
        }
        return null;
    }
}

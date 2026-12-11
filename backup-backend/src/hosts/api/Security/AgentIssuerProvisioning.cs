using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BackupPlatform.Api.Security;

public enum AgentIssuerProvisioningOutcome { Generated, AlreadyPresent, ConfiguredElsewhere }

public sealed record AgentIssuerProvisioningResult(AgentIssuerProvisioningOutcome Outcome, string? Thumbprint);

/// <summary>
/// Ensures the install has an agent mTLS issuer CA in <c>AgentSecurity:Mtls:IssuerDirectory</c>. It generates one only when
/// neither an issuer nor an explicitly configured issuer PFX exists: an existing issuer is never replaced, because every
/// enrolled agent certificate chains to it. The PFX password is generated with the CA and stored beside it (0600).
/// </summary>
public static class AgentIssuerProvisioning
{
    public const string DirectoryKey = "AgentSecurity:Mtls:IssuerDirectory";
    public const string IssuerFileName = "issuer.pfx";
    public const string PasswordFileName = "issuer-password.txt";
    public const string CertificateFileName = "issuer.cer";

    public static async Task<AgentIssuerProvisioningResult> EnsureAsync(string directory, string? configuredIssuerPfxPath, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var issuerPath = Path.Combine(directory, IssuerFileName);
        var certificatePath = Path.Combine(directory, CertificateFileName);
        if (File.Exists(issuerPath))
        {
            var thumbprint = File.Exists(certificatePath)
                ? X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(certificatePath, cancellationToken)).Thumbprint
                : null;
            await output.WriteLineAsync($"Existing agent mTLS issuer{(thumbprint is null ? "" : $" {thumbprint}")} in {directory}; nothing was regenerated.");
            return new(AgentIssuerProvisioningOutcome.AlreadyPresent, thumbprint);
        }

        if (!string.IsNullOrWhiteSpace(configuredIssuerPfxPath))
        {
            await output.WriteLineAsync($"Agent mTLS issuer is configured at {configuredIssuerPfxPath}; nothing was generated in {directory} (its CA was created elsewhere).");
            return new(AgentIssuerProvisioningOutcome.ConfiguredElsewhere, null);
        }

        using var key = RSA.Create(4096);
        var request = new CertificateRequest(new X500DistinguishedName("CN=Backup Platform Agent Issuer"), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, X509SubjectKeyIdentifierHashAlgorithm.Sha1, false));
        var now = DateTimeOffset.UtcNow;
        using var ca = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Directory.CreateDirectory(directory);
        await WritePrivateAsync(issuerPath, ca.Export(X509ContentType.Pfx, password), cancellationToken);
        await WritePrivateAsync(Path.Combine(directory, PasswordFileName), System.Text.Encoding.UTF8.GetBytes(password), cancellationToken);
        await File.WriteAllTextAsync(certificatePath, ca.ExportCertificatePem(), cancellationToken);
        await output.WriteLineAsync($"Agent mTLS issuer CA {ca.Thumbprint} generated in {directory}: agent certificates issued by the platform chain to it.");
        await output.WriteLineAsync("Back up the whole directory with the server data; losing it means every enrolled agent must re-enroll against a new issuer.");
        return new(AgentIssuerProvisioningOutcome.Generated, ca.Thumbprint);
    }

    public static string? ResolvePassword(string? directory)
    {
        if (Environment.GetEnvironmentVariable("AGENT_MTLS_ISSUER_PASSWORD") is { Length: > 0 } password) return password;
        if (!string.IsNullOrWhiteSpace(directory))
        {
            var path = Path.Combine(directory, PasswordFileName);
            if (File.Exists(path)) return File.ReadAllText(path).Trim();
        }
        return null;
    }

    private static async Task WritePrivateAsync(string path, byte[] contents, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var stream = new FileStream(path, options);
        await stream.WriteAsync(contents, cancellationToken);
    }
}

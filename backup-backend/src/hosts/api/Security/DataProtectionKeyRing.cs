using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Secrets;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace BackupPlatform.Api.Security;

public static class DataProtectionKeyRing
{
    private static readonly XNamespace Ns = "http://schemas.asp.net/2015/03/dataProtection";
    private const string Section = "Secrets:DataProtection";
    public const string GeneratedCertificateFileName = "data-protection.pfx";
    public const string GeneratedPasswordFileName = "data-protection-password.txt";

    public static void Configure(IDataProtectionBuilder builder, IConfiguration configuration, IHostEnvironment environment)
    {
        var configuredPath = configuration[$"{Section}:CertificatePath"];
        var directory = configuration[$"{Section}:KeysDirectory"];
        string path;
        string? password;
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            if (!environment.IsProduction()) return;
            if (string.IsNullOrWhiteSpace(directory))
                throw new InvalidOperationException($"{Section}:KeysDirectory is required in Production to keep the generated Data Protection certificate.");
            path = Path.Combine(directory, GeneratedCertificateFileName);
            password = ReadGeneratedPassword(directory, path);
        }
        else
        {
            path = configuredPath;
            password = configuration[$"{Section}:CertificatePassword"];
        }

        var current = Load(path, password);
        var previous = (configuration.GetSection($"{Section}:PreviousCertificatePaths").Get<string[]>() ?? [])
            .Select(p => Load(p, password)).ToArray();
        builder.ProtectKeysWithCertificate(current).UnprotectKeysWithAnyCertificate([current, .. previous]);

        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            Rewrap(new DirectoryInfo(directory), current, NullLoggerFactory.Instance);
    }

    public static async Task ProvisionAsync(IConfiguration configuration, IHostEnvironment environment, Func<CancellationToken, Task<bool>> storedSecretsExist, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(configuration[$"{Section}:CertificatePath"])) return;
        if (!environment.IsProduction()) return;
        var directory = configuration[$"{Section}:KeysDirectory"];
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException($"{Section}:KeysDirectory is required in Production to keep the generated Data Protection certificate.");
        var certificatePath = Path.Combine(directory, GeneratedCertificateFileName);
        if (File.Exists(certificatePath))
        {
            using var existing = Load(certificatePath, ReadGeneratedPassword(directory, certificatePath));
            return;
        }
        if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, "key-*.xml").Any())
            throw new InvalidOperationException($"Data Protection keys exist in {directory} but the certificate at {certificatePath} is missing. Restore the certificate and its password file; nothing was generated.");
        if (await storedSecretsExist(cancellationToken))
            throw new InvalidOperationException($"Stored secrets exist but the Data Protection certificate at {certificatePath} is missing. Restore the certificate and its password file; nothing was generated.");

        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=backup-platform-data-protection", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DigitalSignature, true));
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        PrivateFile.EnsureDirectory(directory);
        await PrivateFile.WriteAsync(Path.Combine(directory, GeneratedPasswordFileName), Encoding.UTF8.GetBytes(password), cancellationToken);
        await PrivateFile.WriteAsync(certificatePath, certificate.Export(X509ContentType.Pfx, password), cancellationToken);
    }

    public static async Task<bool> StoredSecretsExistAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connectionString).Options;
        try
        {
            return await new PostgreSqlSecretCiphertextRepository(options, TimeProvider.System).AnyAsync(cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            throw new InvalidOperationException("The database tables are missing; run the database migrations first.", exception);
        }
    }

    private static string ReadGeneratedPassword(string directory, string certificatePath)
    {
        var passwordPath = Path.Combine(directory, GeneratedPasswordFileName);
        if (!File.Exists(passwordPath))
            throw new InvalidOperationException($"The Data Protection certificate at {certificatePath} has no password file at {passwordPath}. Restore both files or supply {Section}:CertificatePath and {Section}:CertificatePassword.");
        var password = File.ReadAllText(passwordPath).Trim();
        if (password.Length == 0)
            throw new InvalidOperationException($"The Data Protection password file at {passwordPath} is empty or damaged. Restore it or supply {Section}:CertificatePath and {Section}:CertificatePassword.");
        return password;
    }

    private static X509Certificate2 Load(string path, string? password)
    {
        if (!File.Exists(path))
            throw new InvalidOperationException($"The Data Protection certificate at {path} is missing. Restore it or supply {Section}:CertificatePath and {Section}:CertificatePassword.");
        try
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, string.IsNullOrEmpty(password) ? null : password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The Data Protection certificate at {path} is damaged or its password is wrong. Restore it or supply {Section}:CertificatePath and {Section}:CertificatePassword.", exception);
        }
    }

    public static int Rewrap(DirectoryInfo directory, X509Certificate2 certificate, ILoggerFactory loggerFactory)
    {
        var encryptor = new CertificateXmlEncryptor(certificate, loggerFactory);
        var rewritten = 0;
        foreach (var file in directory.EnumerateFiles("key-*.xml"))
        {
            var document = XDocument.Load(file.FullName);
            var plain = document.Descendants().Where(e => e.Attributes().Any(a => a.Name.LocalName == "requiresEncryption" && a.Value == "true")).ToList();
            if (plain.Count == 0) continue;
            foreach (var element in plain)
            {
                var info = encryptor.Encrypt(element);
                element.ReplaceWith(new XElement(Ns + "encryptedSecret",
                    new XAttribute("decryptorType", info.DecryptorType.AssemblyQualifiedName!), info.EncryptedElement));
            }
            var temp = file.FullName + ".tmp";
            document.Save(temp);
            File.Move(temp, file.FullName, overwrite: true);
            rewritten++;
        }
        return rewritten;
    }
}

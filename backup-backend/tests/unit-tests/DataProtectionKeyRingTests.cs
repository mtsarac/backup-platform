using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BackupPlatform.Api.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.UnitTests;

public sealed class DataProtectionKeyRingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dpkeys_").FullName;
    private readonly string _certs = Directory.CreateTempSubdirectory("dpcerts_").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        Directory.Delete(_certs, recursive: true);
    }

    private string NewCertificate(string name)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var path = Path.Combine(_certs, name + ".pfx");
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, "pw"));
        return path;
    }

    private IDataProtector Provider(string? certificate, string[]? previous = null, string environment = "Development")
    {
        var values = new Dictionary<string, string?> { ["Secrets:DataProtection:KeysDirectory"] = _dir, ["Secrets:DataProtection:CertificatePassword"] = "pw" };
        if (certificate is not null) values["Secrets:DataProtection:CertificatePath"] = certificate;
        for (var i = 0; i < (previous?.Length ?? 0); i++) values[$"Secrets:DataProtection:PreviousCertificatePaths:{i}"] = previous![i];
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddLogging();
        var builder = services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(_dir));
        DataProtectionKeyRing.Configure(builder, configuration, new FakeEnvironment(environment));
        return services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>().CreateProtector("test");
    }

    private string AllKeyText() => string.Concat(Directory.GetFiles(_dir, "key-*.xml").Select(File.ReadAllText));

    private IConfiguration ProductionConfig() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:DataProtection:KeysDirectory"] = _dir, ["Secrets:DataProtection:CertificatePassword"] = "pw" })
        .Build();

    private Task ProvisionAsync(Func<CancellationToken, Task<bool>>? storedSecretsExist = null) =>
        DataProtectionKeyRing.ProvisionAsync(ProductionConfig(), new FakeEnvironment("Production"), storedSecretsExist ?? (_ => Task.FromResult(false)));

    [Fact]
    public void Existing_plain_keys_are_rewrapped_once_and_keep_decrypting_old_data()
    {
        var cert = NewCertificate("a");
        var sealedBefore = Provider(null).Protect("secret");
        Assert.Contains("masterKey", AllKeyText());

        Assert.Equal("secret", Provider(cert).Unprotect(sealedBefore));
        var text = AllKeyText();
        Assert.DoesNotContain("masterKey", text);
        Assert.Contains("<EncryptedKey", text);
        Assert.Equal("secret", Provider(cert).Unprotect(sealedBefore));
    }

    [Fact]
    public void Rotated_certificate_reads_keys_wrapped_by_the_previous_one_and_the_wrong_one_cannot()
    {
        var a = NewCertificate("a");
        var b = NewCertificate("b");
        var sealedData = Provider(a).Protect("secret");
        Assert.Equal("secret", Provider(b, [a]).Unprotect(sealedData));
        Assert.ThrowsAny<CryptographicException>(() => Provider(b).Unprotect(sealedData));
    }

    [Fact]
    public async Task Production_creates_owner_only_certificate_once_and_keeps_secrets_readable_across_restart()
    {
        await ProvisionAsync();
        var certificatePath = Path.Combine(_dir, DataProtectionKeyRing.GeneratedCertificateFileName);
        var passwordPath = Path.Combine(_dir, DataProtectionKeyRing.GeneratedPasswordFileName);
        Assert.True(File.Exists(certificatePath));
        Assert.True(File.Exists(passwordPath));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_dir));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(certificatePath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(passwordPath));
        }

        var sealedBefore = Provider(null, environment: "Production").Protect("secret");
        Assert.DoesNotContain("masterKey", AllKeyText());
        var certificateBytes = await File.ReadAllBytesAsync(certificatePath);
        var passwordBytes = await File.ReadAllBytesAsync(passwordPath);

        await ProvisionAsync();

        Assert.Equal(certificateBytes, await File.ReadAllBytesAsync(certificatePath));
        Assert.Equal(passwordBytes, await File.ReadAllBytesAsync(passwordPath));
        Assert.Equal("secret", Provider(null, environment: "Production").Unprotect(sealedBefore));
    }

    [Fact]
    public async Task A_supplied_certificate_wins_and_nothing_is_generated()
    {
        var certificate = NewCertificate("supplied");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Secrets:DataProtection:KeysDirectory"] = _dir,
                ["Secrets:DataProtection:CertificatePath"] = certificate,
                ["Secrets:DataProtection:CertificatePassword"] = "pw"
            })
            .Build();

        await DataProtectionKeyRing.ProvisionAsync(configuration, new FakeEnvironment("Production"), _ => throw new InvalidOperationException("no secret check expected"));

        Assert.Empty(Directory.GetFiles(_dir));
        var sealedData = Provider(certificate, environment: "Production").Protect("secret");
        Assert.Contains("<EncryptedKey", AllKeyText());
        Assert.Equal("secret", Provider(certificate, environment: "Production").Unprotect(sealedData));
    }

    [Fact]
    public async Task Existing_keys_with_missing_certificate_stop_without_generating()
    {
        _ = Provider(null).Protect("secret");
        Assert.NotEmpty(Directory.GetFiles(_dir, "key-*.xml"));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => ProvisionAsync());

        Assert.Contains("missing", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_dir, DataProtectionKeyRing.GeneratedCertificateFileName)));
    }

    [Fact]
    public async Task A_damaged_or_half_written_certificate_stops_without_regenerating()
    {
        var certificatePath = Path.Combine(_dir, DataProtectionKeyRing.GeneratedCertificateFileName);
        var passwordPath = Path.Combine(_dir, DataProtectionKeyRing.GeneratedPasswordFileName);
        await File.WriteAllTextAsync(passwordPath, "pw");
        await File.WriteAllTextAsync(certificatePath, "not a certificate");
        var damaged = await File.ReadAllBytesAsync(certificatePath);

        var damagedFailure = await Assert.ThrowsAsync<InvalidOperationException>(() => ProvisionAsync());

        Assert.Contains("damaged", damagedFailure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(damaged, await File.ReadAllBytesAsync(certificatePath));
        File.Delete(passwordPath);
        var halfWrittenFailure = await Assert.ThrowsAsync<InvalidOperationException>(() => ProvisionAsync());
        Assert.Contains("password", halfWrittenFailure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(damaged, await File.ReadAllBytesAsync(certificatePath));
    }

    [Fact]
    public async Task Stored_secrets_with_missing_certificate_stop_without_generating()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => ProvisionAsync(_ => Task.FromResult(true)));

        Assert.Contains("Stored secrets", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task A_password_file_left_by_an_interrupted_first_start_does_not_block_the_next_start()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, DataProtectionKeyRing.GeneratedPasswordFileName), "stale");

        await ProvisionAsync();

        Assert.True(File.Exists(Path.Combine(_dir, DataProtectionKeyRing.GeneratedCertificateFileName)));
        var provider = Provider(null, environment: "Production");
        Assert.Equal("secret", provider.Unprotect(provider.Protect("secret")));
    }

    [Fact]
    public async Task A_read_only_key_folder_names_the_folder_and_write_access()
    {
        if (OperatingSystem.IsWindows()) return;
        var readOnly = Directory.CreateTempSubdirectory("dpkeys_ro_").FullName;
        try
        {
            File.SetUnixFileMode(readOnly, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:DataProtection:KeysDirectory"] = readOnly })
                .Build();

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                DataProtectionKeyRing.ProvisionAsync(configuration, new FakeEnvironment("Production"), _ => Task.FromResult(false)));

            Assert.Contains(readOnly, failure.Message);
            Assert.Contains("API user needs write access", failure.Message);
        }
        finally
        {
            File.SetUnixFileMode(readOnly, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(readOnly, recursive: true);
        }
    }

    [Fact]
    public void Configure_without_a_provisioned_certificate_refuses_to_start()
    {
        Assert.Throws<InvalidOperationException>(() => Provider(null, environment: "Production"));
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}

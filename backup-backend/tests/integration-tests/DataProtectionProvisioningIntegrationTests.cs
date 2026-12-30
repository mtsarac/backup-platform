using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Domain.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

[CollectionDefinition("Certificate provisioning environment", DisableParallelization = true)]
public sealed class CertificateProvisioningEnvironmentCollection;

[Collection("Certificate provisioning environment")]
public sealed class DataProtectionProvisioningIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static Dictionary<string, string?> Settings(string keysDirectory, string issuerDirectory) => new()
    {
        ["Secrets:DataProtection:KeysDirectory"] = keysDirectory,
        ["Secrets:DataProtection:CertificatePath"] = "",
        ["Secrets:DataProtection:CertificatePassword"] = "",
        ["AgentSecurity:Mtls:Enabled"] = "true",
        ["AgentSecurity:Mtls:IssuerDirectory"] = issuerDirectory,
        ["AgentSecurity:Mtls:IssuerPfxPath"] = ""
    };

    private static Action SetEnvironment(Dictionary<string, string?> values)
    {
        var previous = values.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        foreach (var (name, value) in values) Environment.SetEnvironmentVariable(name, value);
        return () => { foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value); };
    }

    private static Dictionary<string, string?> IssuerSettings(string issuerDirectory, string issuerPfxPath = "") => new()
    {
        ["AgentSecurity:Mtls:Enabled"] = "true",
        ["AgentSecurity:Mtls:IssuerDirectory"] = issuerDirectory,
        ["AgentSecurity:Mtls:IssuerPfxPath"] = issuerPfxPath
    };

    private async Task<InvalidOperationException> StartFailureAsync(Dictionary<string, string?> settings, Dictionary<string, string?> environment)
    {
        var restore = SetEnvironment(environment);
        try
        {
            await using var factory = new AuthApiFactory(fixture.ConnectionString, configuration: settings, environment: "Testing");
            return Assert.Throws<InvalidOperationException>(() =>
            {
                using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
            });
        }
        finally
        {
            restore();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Damaged_issuer_stops_the_start(bool supplied)
    {
        var root = Directory.CreateTempSubdirectory("bp-issuer-damaged-").FullName;
        try
        {
            var issuerDirectory = Path.Combine(root, "agent-ca");
            var suppliedPath = Path.Combine(root, "supplied.pfx");
            if (supplied)
                await File.WriteAllTextAsync(suppliedPath, "not a certificate");
            else
            {
                Directory.CreateDirectory(issuerDirectory);
                await File.WriteAllTextAsync(Path.Combine(issuerDirectory, AgentIssuerProvisioning.IssuerFileName), "not a certificate");
                await File.WriteAllTextAsync(Path.Combine(issuerDirectory, AgentIssuerProvisioning.PasswordFileName), "pw");
            }
            var failure = await StartFailureAsync(
                IssuerSettings(supplied ? "" : issuerDirectory, supplied ? suppliedPath : ""),
                new Dictionary<string, string?>
                {
                    ["AgentSecurity__Mtls__Enabled"] = "true",
                    ["AGENT_MTLS_ISSUER_PASSWORD"] = supplied ? "pw" : null,
                    ["AgentSecurity__Mtls__IssuerDirectory"] = supplied ? null : issuerDirectory,
                    ["AgentSecurity__Mtls__IssuerPfxPath"] = supplied ? suppliedPath : null
                });

            Assert.Contains("missing or damaged", failure.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Empty_generated_password_stops_the_start()
    {
        var root = Directory.CreateTempSubdirectory("bp-issuer-empty-password-").FullName;
        try
        {
            var issuerDirectory = Path.Combine(root, "agent-ca");
            await AgentIssuerProvisioning.EnsureAsync(issuerDirectory, null, TextWriter.Null);
            await File.WriteAllTextAsync(Path.Combine(issuerDirectory, AgentIssuerProvisioning.PasswordFileName), "");
            var failure = await StartFailureAsync(
                IssuerSettings(issuerDirectory),
                new Dictionary<string, string?>
                {
                    ["AgentSecurity__Mtls__Enabled"] = "true",
                    ["AGENT_MTLS_ISSUER_PASSWORD"] = null,
                    ["AgentSecurity__Mtls__IssuerDirectory"] = issuerDirectory,
                    ["AgentSecurity__Mtls__IssuerPfxPath"] = null
                });

            Assert.Contains("has no password", failure.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Missing_database_tables_ask_to_run_migrations()
    {
        var administrative = new NpgsqlConnectionStringBuilder(PostgreSqlFixture.GetAdministrativeConnectionString()) { Pooling = false }.ConnectionString;
        var database = "bp1266_missing_tables_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(administrative))
        {
            await connection.OpenAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\" OWNER \"{PostgreSqlFixture.OwnerRole}\"", connection))
                await create.ExecuteNonQueryAsync();
            await using (var grant = new NpgsqlCommand($"GRANT CONNECT ON DATABASE \"{database}\" TO \"{PostgreSqlFixture.RuntimeRole}\"", connection))
                await grant.ExecuteNonQueryAsync();
        }
        try
        {
            var runtime = new NpgsqlConnectionStringBuilder(administrative)
            {
                Database = database,
                Username = PostgreSqlFixture.RuntimeRole,
                Password = PostgreSqlFixture.RuntimePassword,
                Pooling = false
            }.ConnectionString;

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DataProtectionKeyRing.StoredSecretsExistAsync(runtime));

            Assert.Contains("run the database migrations first", failure.Message, StringComparison.OrdinalIgnoreCase);
            var missingDatabase = new NpgsqlConnectionStringBuilder(runtime) { Database = database + "_missing" }.ConnectionString;
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => DataProtectionKeyRing.StoredSecretsExistAsync(missingDatabase));
        }
        finally
        {
            await using var connection = new NpgsqlConnection(administrative);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Production_starts_with_empty_volumes_creates_owner_only_certificates_and_keeps_them_across_restart()
    {
        var root = Directory.CreateTempSubdirectory("bp-dp-provision-").FullName;
        var keysDirectory = Path.Combine(root, "dp-keys");
        var issuerDirectory = Path.Combine(root, "agent-ca");
        var settings = Settings(keysDirectory, issuerDirectory);
        var restore = SetEnvironment(new Dictionary<string, string?>
        {
            ["BACKUP_PLATFORM_CONNECTION_STRING"] = fixture.ConnectionString,
            ["Secrets__DataProtection__KeysDirectory"] = keysDirectory,
            ["Secrets__DataProtection__CertificatePath"] = null,
            ["Secrets__DataProtection__CertificatePassword"] = null,
            ["AgentSecurity__Mtls__Enabled"] = "true",
            ["AgentSecurity__Mtls__IssuerDirectory"] = issuerDirectory,
            ["AgentSecurity__Mtls__IssuerPfxPath"] = null,
            ["AGENT_MTLS_ISSUER_PASSWORD"] = null
        });
        try
        {
            var identity = new AgentIdentity(new AgentId(Guid.NewGuid()), new TenantId(Guid.NewGuid()), Guid.NewGuid(), 1);
            string sealedSecret;
            string issuedPem;
            await using (var factory = new AuthApiFactory(fixture.ConnectionString, configuration: settings, environment: "Production"))
            {
                using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
                using var response = await client.GetAsync("/health/live");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                sealedSecret = factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("secret");
                var authority = factory.Services.GetRequiredService<AgentCertificateAuthority>();
                using var key = RSA.Create(2048);
                var csr = new CertificateRequest("CN=agent", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
                issuedPem = authority.Issue(csr, identity);
            }

            if (!OperatingSystem.IsWindows())
            {
                var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                var directoryMode = mode | UnixFileMode.UserExecute;
                Assert.Equal(directoryMode, File.GetUnixFileMode(keysDirectory));
                Assert.Equal(directoryMode, File.GetUnixFileMode(issuerDirectory));
                Assert.Equal(mode, File.GetUnixFileMode(Path.Combine(keysDirectory, DataProtectionKeyRing.GeneratedCertificateFileName)));
                Assert.Equal(mode, File.GetUnixFileMode(Path.Combine(keysDirectory, DataProtectionKeyRing.GeneratedPasswordFileName)));
                Assert.Equal(mode, File.GetUnixFileMode(Path.Combine(issuerDirectory, AgentIssuerProvisioning.IssuerFileName)));
                Assert.Equal(mode, File.GetUnixFileMode(Path.Combine(issuerDirectory, AgentIssuerProvisioning.PasswordFileName)));
            }

            await using (var factory = new AuthApiFactory(fixture.ConnectionString, configuration: settings, environment: "Production"))
            {
                using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
                using var response = await client.GetAsync("/health/live");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("secret", factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(sealedSecret));
                using var certificate = X509Certificate2.CreateFromPem(issuedPem);
                Assert.Equal(identity, factory.Services.GetRequiredService<AgentCertificateAuthority>().Validate(certificate));
            }
        }
        finally
        {
            restore();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Stored_secrets_with_missing_certificate_stop_start_without_generating()
    {
        var root = Directory.CreateTempSubdirectory("bp-dp-stored-").FullName;
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:DataProtection:KeysDirectory"] = root })
                .Build();
            Assert.False(await DataProtectionKeyRing.StoredSecretsExistAsync(fixture.ConnectionString));
            await fixture.ExecuteAsync("INSERT INTO platform_secrets (\"Name\", \"Ciphertext\", \"CreatedAt\", \"UpdatedAt\") VALUES ('bp1266-test-secret', 'ciphertext', now(), now())");
            try
            {
                Assert.True(await DataProtectionKeyRing.StoredSecretsExistAsync(fixture.ConnectionString));
                var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DataProtectionKeyRing.ProvisionAsync(
                    configuration, new ProvisioningEnvironment(), cancellationToken => DataProtectionKeyRing.StoredSecretsExistAsync(fixture.ConnectionString, cancellationToken)));
                Assert.Contains("Stored secrets", failure.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(Directory.GetFiles(root));
            }
            finally
            {
                await fixture.ExecuteAsync("DELETE FROM platform_secrets WHERE \"Name\" = 'bp1266-test-secret'");
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class ProvisioningEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "BackupPlatform";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

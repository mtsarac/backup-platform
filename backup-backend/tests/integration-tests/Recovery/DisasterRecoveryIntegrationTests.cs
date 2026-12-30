extern alias BpDecrypt;

using System.Net;
using System.Security.Cryptography;
using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Encryption;
using BackupPlatform.IntegrationTests.PostgreSql;
using BpDecrypt::BackupPlatform.Tools;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BackupPlatform.IntegrationTests.Recovery;

public sealed class DisasterRecoveryIntegrationTests(PostgreSqlFixture platform, PostgreSqlProviderFixture provider)
    : IClassFixture<PostgreSqlFixture>, IClassFixture<PostgreSqlProviderFixture>, IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bp643_recovery_").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Path(string name) => System.IO.Path.Combine(_root, name);

    private static string PlatformDatabaseName(PostgreSqlFixture platform) =>
        new NpgsqlConnectionStringBuilder(platform.ConnectionString).Database!;

    private static async Task<(string File, string Code)> IssueAsync(BrowserSession admin, string password)
    {
        using var response = await admin.SendAsync(HttpMethod.Post, "/api/platform/encryption/recovery-file", new { currentPassword = password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = AgentWorld.ReadJson(response);
        return (body.GetProperty("file").GetString()!, body.GetProperty("code").GetString()!);
    }

    private static async Task<(int Code, string Out, string Err)> DecryptAsync(string recoveryFile, string code, string artifact, string output)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var status = await BpDecryptCli.RunAsync(["--in", artifact, "--out", output, "--recovery-file", recoveryFile], stdout, stderr, new StringReader(code + "\n"));
        return (status, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task ALostPlatformServerIsRebuiltFromItsDumpAndKeepsItsAccounts()
    {
        await using (var world = await AgentWorld.CreateAsync(platform))
        {
            var account = await world.SeedUserAsync(platformAdmin: true);
            var dump = await provider.DumpAsync(PlatformDatabaseName(platform), "platform.dump");

            await platform.ExecuteAsync($"DELETE FROM password_credentials WHERE \"UserId\" = '{account.UserId.Value}'; DELETE FROM users WHERE \"Id\" = '{account.UserId.Value}';");

            var recovered = provider.Name("bp_recovered_platform");
            var request = await provider.RequestAsync(recovered, dump);
            var restored = await provider.Restore.ExecuteRestoreAsync(provider.Settings, provider.Credential, request, null, CancellationToken.None);

            Assert.True(restored.Status == DatabaseRestoreStatus.Succeeded, restored.Failure?.ReasonCode + ": " + restored.Failure?.Message);
            Assert.Equal(1, await provider.ScalarAsync<int>(recovered, $"SELECT count(*) FROM users WHERE \"Id\" = '{account.UserId.Value}'"));
            Assert.Equal(1, await provider.ScalarAsync<int>(recovered, $"SELECT count(*) FROM password_credentials WHERE \"UserId\" = '{account.UserId.Value}'"));
            Assert.Equal(0, await provider.ScalarAsync<int>(PlatformDatabaseName(platform), $"SELECT count(*) FROM users WHERE \"Id\" = '{account.UserId.Value}'"));
        }
    }

    [Fact]
    public async Task TheNewestRecoveryFileOpensBackupsFromBeforeAndAfterRenewalWithoutTheServerOrDatabase()
    {
        var source = await provider.DatabaseAsync(populated: true);
        var dump = await provider.DumpAsync(source);
        var artifactPath = Path("customer.dump.bpe");
        var secondArtifactPath = Path("customer-2.dump.bpe");
        await using var world = await AgentWorld.CreateAsync(platform);
        await world.SeedMasterKeyAsync();
        var account = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(account);
        var first = await IssueAsync(admin, account.Password);
        var published = (await world.Factory.Services.GetRequiredService<IPlatformRecoveryKeyProvider>().GetAsync(default))!;
        using var platformRecovery = RSA.Create();
        platformRecovery.ImportSubjectPublicKeyInfo(published.PublicKeySpki, out _);
        using var wrapKey = RSA.Create(4096);

        async Task SealAsync(string from, string to)
        {
            await using var input = File.OpenRead(from);
            await using var artifact = File.Create(to);
            await BpeEncryptor.EncryptAsync(input, artifact, new FileInfo(from).Length,
                [new(BpeRecipientType.PlatformRecovery, 1, platformRecovery), new(BpeRecipientType.TenantWrap, 1, wrapKey)]);
        }

        await SealAsync(dump.AgentPath.Value, artifactPath);
        var renewed = await IssueAsync(admin, account.Password);
        var secondDump = await provider.DumpAsync(source);
        await SealAsync(secondDump.AgentPath.Value, secondArtifactPath);

        var firstFile = Path("first-recovery.pem");
        var newestFile = Path("newest-recovery.pem");
        await File.WriteAllTextAsync(firstFile, first.File);
        await File.WriteAllTextAsync(newestFile, renewed.File);
        var normalized = " " + renewed.Code.ToLowerInvariant().Replace("-", " . ") + " ";
        var firstOutput = Path("customer.dump");
        var secondOutput = Path("customer-2.dump");
        var firstFromNewest = await DecryptAsync(newestFile, normalized, artifactPath, firstOutput);
        var secondFromNewest = await DecryptAsync(newestFile, normalized, secondArtifactPath, secondOutput);

        Assert.Equal((0, 0), (firstFromNewest.Code, secondFromNewest.Code));
        Assert.Equal(new FileInfo(dump.AgentPath.Value).Length, new FileInfo(firstOutput).Length);
        Assert.Equal(new FileInfo(secondDump.AgentPath.Value).Length, new FileInfo(secondOutput).Length);

        var oldOutput = Path("customer-old.dump");
        var oldResult = await DecryptAsync(firstFile, first.Code, artifactPath, oldOutput);
        Assert.Equal(0, oldResult.Code);
        Assert.Equal(new FileInfo(dump.AgentPath.Value).Length, new FileInfo(oldOutput).Length);

        var wrongOutput = Path("customer-wrong.dump");
        var wrongResult = await DecryptAsync(newestFile, RecoveryFile.GenerateCode(), artifactPath, wrongOutput);
        var missingResult = await DecryptAsync(newestFile, string.Empty, artifactPath, wrongOutput);
        Assert.Equal(1, wrongResult.Code);
        Assert.Contains("wrong", wrongResult.Err);
        Assert.Equal(1, missingResult.Code);
        Assert.Contains("recovery code is required", missingResult.Err);
        Assert.False(File.Exists(wrongOutput));

        var recoveredFile = new StagedBackupFile(new DatabaseServerPath(secondOutput), new AgentPath(secondOutput), "customer-2.dump", new FileInfo(secondOutput).Length);
        var target = provider.Name();
        var request = await provider.RequestAsync(target, recoveredFile);
        var restored = await provider.Restore.ExecuteRestoreAsync(provider.Settings, provider.Credential, request, null, CancellationToken.None);

        Assert.True(restored.Status == DatabaseRestoreStatus.Succeeded, restored.Failure?.ReasonCode + ": " + restored.Failure?.Message);
        Assert.Equal(await provider.SnapshotAsync(source), await provider.SnapshotAsync(target));
    }
}

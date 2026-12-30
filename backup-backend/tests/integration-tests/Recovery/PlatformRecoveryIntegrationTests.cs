using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Notifications;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Encryption;
using BackupPlatform.Identity;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace BackupPlatform.IntegrationTests.Recovery;

public sealed class PlatformRecoveryIntegrationTests
{
    private const string RecoveryFileRoute = "/api/platform/encryption/recovery-file";
    private const string StatusRoute = "/api/platform/encryption/status";

    private sealed class RecordingMailer : IAccountMailer
    {
        public List<(string To, string Type)> Notices { get; } = [];
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public void Enqueue(AccountMail mail) { }
        public Task<bool?> SendDemoRequestNoticeAsync(string to, DemoRequestNotice notice, CancellationToken cancellationToken) => Task.FromResult<bool?>(false);
        public Task<bool?> SendSecurityNoticeAsync(string to, string eventType, DateTimeOffset occurredAt, CancellationToken cancellationToken)
        {
            Notices.Add((to, eventType));
            return Task.FromResult<bool?>(true);
        }
    }

    private static async Task<(AgentWorld World, BrowserSession Admin, Account Account, RecordingMailer Mailer)> CreateAsync(PostgreSqlFixture database)
    {
        var mailer = new RecordingMailer();
        var world = await AgentWorld.CreateAsync(database, configureServices: services =>
        {
            services.RemoveAll<IAccountMailer>();
            services.AddSingleton<IAccountMailer>(mailer);
        });
        var account = await world.SeedUserAsync(platformAdmin: true, email: $"admin-{Guid.NewGuid():N}@example.com", emailVerified: true);
        return (world, await world.SignInAsync(account), account, mailer);
    }

    private static async Task<JsonElement> IssueAsync(BrowserSession admin, string password, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await admin.SendAsync(HttpMethod.Post, RecoveryFileRoute, new { currentPassword = password });
        Assert.Equal(expected, response.StatusCode);
        return AgentWorld.ReadJson(response);
    }

    private static async Task<string> StoredCiphertextAsync(PostgreSqlFixture database)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using (var settings = new NpgsqlCommand("SELECT set_config('app.platform_operation', 'on', false)", connection))
            await settings.ExecuteScalarAsync();
        await using var command = new NpgsqlCommand("SELECT \"Ciphertext\" FROM platform_secrets WHERE \"Name\" = 'platform-master-key'", connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<JsonElement> PollBackupTaskAsync(BackupApiScenario scenario)
    {
        using var response = await scenario.World.PollAsync(scenario.Agent);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tasks = AgentWorld.ReadJson(response).GetProperty("tasks").EnumerateArray().ToList();
        var task = Assert.Single(tasks);
        Assert.Equal("database-backup", task.GetProperty("type").GetString());
        return task.GetProperty("backup").Clone();
    }

    [Fact]
    public async Task FirstIssueCreatesTheMasterKeyAndRenewalKeepsItAuditedAndNotifies()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
        var database = harness.Database;
        var (world, admin, account, mailer) = await CreateAsync(database);
        await using var worldScope = world;

        var wrong = await IssueAsync(admin, "wrong-password-value", HttpStatusCode.BadRequest);
        Assert.Equal("current_password_incorrect", wrong.GetProperty("error").GetString());
        using var missingResponse = await admin.SendAsync(HttpMethod.Post, RecoveryFileRoute, new { currentPassword = "" });
        Assert.Equal(HttpStatusCode.BadRequest, missingResponse.StatusCode);
        Assert.Equal("current_password_required", AgentWorld.ReadJson(missingResponse).GetProperty("error").GetString());
        Assert.False(await world.Factory.Services.GetRequiredService<ISecretStore>().ExistsAsync(PlatformMasterKeyService.Secret, default));

        var first = await IssueAsync(admin, account.Password);
        var firstFile = first.GetProperty("file").GetString()!;
        var firstCode = first.GetProperty("code").GetString()!;
        var keyId = first.GetProperty("keyId").GetString()!;
        Assert.True(first.GetProperty("created").GetBoolean());
        Assert.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----", firstFile);
        var privatePem = (await world.Factory.Services.GetRequiredService<ISecretStore>().ResolveAsync(PlatformMasterKeyService.Secret, default)).Reveal();
        Assert.DoesNotContain(privatePem, first.GetRawText());
        Assert.DoesNotContain(privatePem.Split('\n')[1], first.GetRawText());
        var ciphertext = await StoredCiphertextAsync(database);
        Assert.DoesNotContain("PRIVATE KEY", ciphertext);
        Assert.DoesNotContain(firstCode, ciphertext);

        var renewed = await IssueAsync(admin, account.Password);
        var secondFile = renewed.GetProperty("file").GetString()!;
        var secondCode = renewed.GetProperty("code").GetString()!;
        Assert.False(renewed.GetProperty("created").GetBoolean());
        Assert.Equal(keyId, renewed.GetProperty("keyId").GetString());
        Assert.NotEqual(firstCode, secondCode);
        Assert.NotEqual(firstFile, secondFile);
        using (var fromNew = RecoveryFile.Import(secondFile, secondCode))
        using (var fromOld = RecoveryFile.Import(firstFile, firstCode))
        using (var expected = RSA.Create())
        {
            expected.ImportFromPem(privatePem);
            Assert.Equal(expected.ExportSubjectPublicKeyInfo(), fromNew.ExportSubjectPublicKeyInfo());
            Assert.Equal(expected.ExportSubjectPublicKeyInfo(), fromOld.ExportSubjectPublicKeyInfo());
        }

        using var status = await admin.GetAsync(StatusRoute);
        Assert.Equal(keyId, AgentWorld.ReadJson(status).GetProperty("platformRecovery").GetProperty("keyId").GetString());

        await using var context = database.CreatePlatformContext();
        var audits = await context.AuditEvents.AsNoTracking().Where(e => e.Action == AuditActions.PlatformMasterKeyCreated || e.Action == AuditActions.PlatformRecoveryFileRenewed)
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.Contains(audits, e => e.Action == AuditActions.PlatformMasterKeyCreated);
        Assert.Contains(audits, e => e.Action == AuditActions.PlatformRecoveryFileRenewed);
        Assert.All(audits, e => Assert.Equal(account.UserId, e.ActorUserId));
        var auditText = string.Concat(audits.Select(e => e.DetailsJson + e.TargetId));
        Assert.Contains(keyId, auditText);
        Assert.DoesNotContain(firstCode, auditText);
        Assert.DoesNotContain(secondCode, auditText);
        Assert.DoesNotContain(privatePem.Split('\n')[1], auditText);

        var noticeTypes = await (from item in context.UserNotifications.AsNoTracking()
                                 join notificationEvent in context.NotificationEvents.AsNoTracking() on item.EventId equals notificationEvent.Id
                                 where item.UserId == account.UserId
                                 select notificationEvent.Type).ToListAsync();
        var noticeEvent = await context.NotificationEvents.AsNoTracking().SingleAsync(e => e.Type == NotificationEventTypes.SecurityRecoveryFileRenewed);
        Assert.Equal([NotificationEventTypes.SecurityRecoveryFileRenewed], noticeTypes);
        Assert.Empty(noticeEvent.Facts);
        Assert.DoesNotContain(secondCode, noticeEvent.DedupKey);

        while (await world.Factory.Services.GetRequiredService<SecurityNotificationMailWorker>().ProcessAsync(default) > 0) { }
        var notice = Assert.Single(mailer.Notices, item => item.Type == NotificationEventTypes.SecurityRecoveryFileRenewed);
        Assert.EndsWith("@example.com", notice.To, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task RenewalWrongPasswordThrottlesLikeAFailedSignIn()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
        var database = harness.Database;
        var (world, admin, account, mailer) = await CreateAsync(database);
        await using var worldScope = world;
        await IssueAsync(admin, account.Password);

        for (var attempt = 0; attempt < LoginThrottle.MaxFailures; attempt++)
            await IssueAsync(admin, "wrong-password-value", HttpStatusCode.BadRequest);
        using var locked = await admin.SendAsync(HttpMethod.Post, RecoveryFileRoute, new { currentPassword = account.Password });

        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.True(locked.Headers.Contains("Retry-After"));
        await using var context = database.CreatePlatformContext();
        Assert.Equal(1, await context.AuditEvents.CountAsync(e => e.Action == AuditActions.PlatformMasterKeyCreated));
        Assert.Equal(0, await context.AuditEvents.CountAsync(e => e.Action == AuditActions.PlatformRecoveryFileRenewed));
        while (await world.Factory.Services.GetRequiredService<SecurityNotificationMailWorker>().ProcessAsync(default) > 0) { }
        Assert.Empty(mailer.Notices);
        });
    }

    [Fact]
    public async Task TwoFirstUsesAtOnceEndWithOneMasterKeyAndBothFilesOpenIt()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
        var database = harness.Database;
        var (world, firstAdmin, firstAccount, _) = await CreateAsync(database);
        await using var worldScope = world;
        var secondAccount = await world.SeedUserAsync(platformAdmin: true);
        var secondAdmin = await world.SignInAsync(secondAccount);

        var results = await Task.WhenAll(
            IssueAsync(firstAdmin, firstAccount.Password),
            IssueAsync(secondAdmin, secondAccount.Password));

        Assert.Equal(results[0].GetProperty("keyId").GetString(), results[1].GetProperty("keyId").GetString());
        Assert.NotEqual(results[0].GetProperty("file").GetString(), results[1].GetProperty("file").GetString());
        var key = (await world.Factory.Services.GetRequiredService<IPlatformRecoveryKeyProvider>().GetAsync(default))!;
        using var platformRecovery = RSA.Create();
        platformRecovery.ImportSubjectPublicKeyInfo(key.PublicKeySpki, out _);
        using var tenant = RSA.Create(4096);
        var plaintext = RandomNumberGenerator.GetBytes(4096);
        await using var artifact = new MemoryStream();
        await BpeEncryptor.EncryptAsync(new MemoryStream(plaintext), artifact, plaintext.Length,
            [new(BpeRecipientType.TenantWrap, 1, tenant), new(BpeRecipientType.PlatformRecovery, 1, platformRecovery)]);

        foreach (var result in results)
        {
            using var recovered = RecoveryFile.Import(result.GetProperty("file").GetString()!, result.GetProperty("code").GetString());
            artifact.Position = 0;
            await using var output = new MemoryStream();
            await BpeDecryptor.DecryptAsync(artifact, output, recovered);
            Assert.Equal(plaintext, output.ToArray());
        }

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using (var settings = new NpgsqlCommand("SELECT set_config('app.platform_operation', 'on', false)", connection))
            await settings.ExecuteScalarAsync();
        await using var count = new NpgsqlCommand("SELECT count(*) FROM platform_secrets WHERE \"Name\" = 'platform-master-key'", connection);
        Assert.Equal(1L, (long)(await count.ExecuteScalarAsync())!);
        });
    }

    [Fact]
    public async Task TheNewMasterKeyIsUsedForTheNextBackupWithoutAnApiRestart()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
        await using var scenario = await BackupApiScenario.CreateAsync(harness.Database);
        var platformAdmin = await scenario.World.SeedUserAsync(platformAdmin: true);
        var admin = await scenario.World.SignInAsync(platformAdmin);
        var jobBody = new
        {
            name = "Encrypted backup", agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Local(location: "Backend")],
                EncryptionPolicy = "Required"
            }
        };
        await BackupStoreHarness.EnsureConnectionAsync(scenario.World.Database, scenario.Setup.Tenant.Id, "local");
        using var created = await scenario.CreateJobRawAsync(jobBody);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();

        await scenario.StartRunAsync(jobId);
        var first = await PollBackupTaskAsync(scenario);
        Assert.DoesNotContain(first.GetProperty("encryption").GetProperty("recipients").EnumerateArray(),
            recipient => recipient.GetProperty("type").GetString() == "platform-recovery");
        var firstClaim = new TaskClaim(first.GetProperty("runId").GetGuid(), first.GetProperty("attemptId").GetGuid(),
            first.GetProperty("attemptNumber").GetInt32(), first.GetProperty("leaseToken").GetGuid());
        await scenario.StartAttemptAsync(firstClaim);
        using (var failed = await scenario.FailRawAsync(firstClaim, "DatabaseUnavailable")) Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);

        var handover = await IssueAsync(admin, platformAdmin.Password);
        var keyId = handover.GetProperty("keyId").GetString();
        using var secondJob = await scenario.CreateJobRawAsync(jobBody);
        Assert.Equal(HttpStatusCode.Created, secondJob.StatusCode);
        var secondJobId = AgentWorld.ReadJson(secondJob).GetProperty("id").GetGuid();
        await scenario.StartRunAsync(secondJobId);
        var second = await PollBackupTaskAsync(scenario);

        var platformRecipient = Assert.Single(second.GetProperty("encryption").GetProperty("recipients").EnumerateArray(),
            recipient => recipient.GetProperty("type").GetString() == "platform-recovery");
        Assert.Equal(keyId, platformRecipient.GetProperty("keyId").GetString());
        Assert.Equal(1, platformRecipient.GetProperty("keyVersion").GetInt32());
        });
    }
}

using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Notifications;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Encryption;
using BackupPlatform.Identity;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.SecretProviders.DataProtection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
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

    private static async Task SetStoredCiphertextAsync(PostgreSqlFixture database, string ciphertext) =>
        await database.ExecuteAsync($"UPDATE platform_secrets SET \"Ciphertext\" = '{ciphertext.Replace("'", "''")}', \"UpdatedAt\" = now() WHERE \"Name\" = 'platform-master-key';");

    private sealed class RecordingLoggerProvider(List<string> entries) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new RecordingLogger(entries);
        public void Dispose() { }

        private sealed class RecordingLogger(List<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Error) lock (entries) entries.Add(formatter(state, exception));
            }
        }
    }

    private sealed class BrokenMasterKeySecretStore(ISecretStore inner) : ISecretStore
    {
        private static bool IsMasterKey(SecretReference reference) => reference.Name == PlatformMasterKeyService.Secret.Name;
        public ValueTask<SecretValue> ResolveAsync(SecretReference reference, CancellationToken cancellationToken) =>
            IsMasterKey(reference) ? throw new SecretUnavailableException() : inner.ResolveAsync(reference, cancellationToken);
        public Task SetAsync(SecretReference reference, SecretValue value, CancellationToken cancellationToken) =>
            IsMasterKey(reference) ? throw new SecretUnavailableException() : inner.SetAsync(reference, value, cancellationToken);
        public Task<bool> DeleteAsync(SecretReference reference, CancellationToken cancellationToken) =>
            IsMasterKey(reference) ? throw new SecretUnavailableException() : inner.DeleteAsync(reference, cancellationToken);
        public Task<bool> DestroyAsync(SecretReference reference, CancellationToken cancellationToken) =>
            IsMasterKey(reference) ? throw new SecretUnavailableException() : inner.DestroyAsync(reference, cancellationToken);
        public Task<bool> ExistsAsync(SecretReference reference, CancellationToken cancellationToken) =>
            IsMasterKey(reference) ? Task.FromResult(true) : inner.ExistsAsync(reference, cancellationToken);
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

    [Fact]
    public async Task FailedAuditWriteLeavesNoMasterKeyAndStatusStillNotConfigured()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var database = harness.Database;
            var (world, admin, account, _) = await CreateAsync(database);
            await using var worldScope = world;
            await database.ExecuteAsync("""
                CREATE FUNCTION bp_fail_master_key_audit() RETURNS trigger AS $$
                BEGIN
                    IF NEW."Action" = 'platform_master_key.created' THEN RAISE EXCEPTION 'audit write failed'; END IF;
                    RETURN NEW;
                END $$ LANGUAGE plpgsql;
                CREATE TRIGGER bp_fail_master_key_audit BEFORE INSERT ON audit_events FOR EACH ROW EXECUTE FUNCTION bp_fail_master_key_audit();
                """);

            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                using var response = await admin.SendAsync(HttpMethod.Post, RecoveryFileRoute, new { currentPassword = account.Password });
                Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            });
            Assert.False(await world.Factory.Services.GetRequiredService<ISecretStore>().ExistsAsync(PlatformMasterKeyService.Secret, default));
            using var status = await admin.GetAsync(StatusRoute);
            var recovery = AgentWorld.ReadJson(status).GetProperty("platformRecovery");
            Assert.Equal("not_configured", recovery.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, recovery.GetProperty("keyId").ValueKind);
            await using var context = database.CreatePlatformContext();
            Assert.Equal(0, await context.AuditEvents.CountAsync(e => e.Action == AuditActions.PlatformMasterKeyCreated));
        });
    }

    [Fact]
    public async Task DecryptableTextThatIsNotAKeyGives503AndLeavesTheStoredValue()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var database = harness.Database;
            var (world, admin, account, _) = await CreateAsync(database);
            await using var worldScope = world;
            await world.Factory.Services.GetRequiredService<ISecretStore>().SetAsync(PlatformMasterKeyService.Secret,
                new SecretValue("decryptable text that is not a key"), default);
            var stored = await StoredCiphertextAsync(database);

            using var replace = await admin.SendAsync(HttpMethod.Post, RecoveryFileRoute, new { currentPassword = account.Password });

            Assert.Equal(HttpStatusCode.ServiceUnavailable, replace.StatusCode);
            Assert.Equal("platform_recovery_unavailable", AgentWorld.ReadJson(replace).GetProperty("error").GetString());
            Assert.Equal(stored, await StoredCiphertextAsync(database));
            using var status = await admin.GetAsync(StatusRoute);
            Assert.Equal("unavailable", AgentWorld.ReadJson(status).GetProperty("platformRecovery").GetProperty("state").GetString());
        });
    }

    [Fact]
    public async Task DamagedStoredKeyKeepsTheApiUpLogsAnErrorAndReportsUnavailable()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var database = harness.Database;
            await database.ExecuteAsync("""
                INSERT INTO platform_secrets ("Name", "Ciphertext", "CreatedAt", "UpdatedAt")
                VALUES ('platform-master-key', 'damaged-value', now(), now());
                """);
            var errors = new List<string>();
            await using var world = await AgentWorld.CreateAsync(database, configureServices: services =>
                services.AddLogging(builder => builder.AddProvider(new RecordingLoggerProvider(errors))));
            using (var health = await world.Anonymous.GetAsync("/health/live")) Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            lock (errors)
            {
                Assert.Contains(errors, message => message.Contains("platform_recovery_unavailable", StringComparison.Ordinal));
                Assert.Contains(errors, message => message.Contains("SecretUndecryptableException", StringComparison.Ordinal));
            }

            var account = await world.SeedUserAsync(platformAdmin: true);
            var admin = await world.SignInAsync(account);
            using var status = await admin.GetAsync(StatusRoute);
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var recovery = AgentWorld.ReadJson(status).GetProperty("platformRecovery");
            Assert.Equal("unavailable", recovery.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, recovery.GetProperty("keyId").ValueKind);

            using var replace = await admin.SendAsync(HttpMethod.Post, RecoveryFileRoute, new { currentPassword = account.Password });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, replace.StatusCode);
            Assert.Equal("platform_recovery_unavailable", AgentWorld.ReadJson(replace).GetProperty("error").GetString());
            Assert.Equal("damaged-value", await StoredCiphertextAsync(database));
        });
    }

    [Fact]
    public async Task PollRefusesEncryptedWorkWithoutLeasingUntilTheStoredKeyIsReadable()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var database = harness.Database;
            await using var scenario = await BackupApiScenario.CreateAsync(database);
            var platformAdmin = await scenario.World.SeedUserAsync(platformAdmin: true);
            var admin = await scenario.World.SignInAsync(platformAdmin);
            var handover = await IssueAsync(admin, platformAdmin.Password);
            var keyId = handover.GetProperty("keyId").GetString();
            var original = await StoredCiphertextAsync(database);
            await SetStoredCiphertextAsync(database, "damaged-value");
            var jobBody = new
            {
                name = "Encrypted backup", agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Local(location: "Backend")],
                    EncryptionPolicy = "Required"
                }
            };
            await BackupStoreHarness.EnsureConnectionAsync(database, scenario.Setup.Tenant.Id, "local");
            using var created = await scenario.CreateJobRawAsync(jobBody);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
            var runId = await scenario.StartRunAsync(jobId);

            using var skipped = await scenario.World.PollAsync(scenario.Agent);
            Assert.Equal(HttpStatusCode.OK, skipped.StatusCode);
            Assert.Empty(AgentWorld.ReadJson(skipped).GetProperty("tasks").EnumerateArray());
            await using (var context = database.CreatePlatformContext())
            {
                var attempt = await context.BackupRunAttempts.AsNoTracking().SingleAsync(a => a.RunId == runId);
                Assert.Equal(BackupStatus.Pending, attempt.Status);
                Assert.Null(attempt.LeaseToken);
            }

            await SetStoredCiphertextAsync(database, original);
            using var poll = await scenario.World.PollAsync(scenario.Agent);
            Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
            var task = Assert.Single(AgentWorld.ReadJson(poll).GetProperty("tasks").EnumerateArray());
            var platformRecipient = Assert.Single(task.GetProperty("backup").GetProperty("encryption").GetProperty("recipients").EnumerateArray(),
                recipient => recipient.GetProperty("type").GetString() == "platform-recovery");
            Assert.Equal(keyId, platformRecipient.GetProperty("keyId").GetString());
        });
    }

    [Fact]
    public async Task SecretStoreErrorKeepsTheApiUpAndRefusesEncryptedWorkWithoutLease()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var database = harness.Database;
            var errors = new List<string>();
            await using var scenario = await BackupApiScenario.CreateAsync(database, configureServices: services =>
            {
                services.AddLogging(builder => builder.AddProvider(new RecordingLoggerProvider(errors)));
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(provider => new BrokenMasterKeySecretStore(new DataProtectionSecretStore(
                    provider.GetRequiredService<IDataProtectionProvider>(), provider.GetRequiredService<ISecretCiphertextRepository>())));
            });
            lock (errors) Assert.Contains(errors, message => message.Contains("platform_recovery_unavailable", StringComparison.Ordinal));
            var platformAdmin = await scenario.World.SeedUserAsync(platformAdmin: true);
            var admin = await scenario.World.SignInAsync(platformAdmin);
            using var status = await admin.GetAsync(StatusRoute);
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            Assert.Equal("unavailable", AgentWorld.ReadJson(status).GetProperty("platformRecovery").GetProperty("state").GetString());
            var jobBody = new
            {
                name = "Encrypted backup", agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Local(location: "Backend")],
                    EncryptionPolicy = "Required"
                }
            };
            await BackupStoreHarness.EnsureConnectionAsync(database, scenario.Setup.Tenant.Id, "local");
            using var created = await scenario.CreateJobRawAsync(jobBody);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
            var runId = await scenario.StartRunAsync(jobId);

            lock (errors) errors.Clear();
            using var poll = await scenario.World.PollAsync(scenario.Agent);
            Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
            Assert.Empty(AgentWorld.ReadJson(poll).GetProperty("tasks").EnumerateArray());
            lock (errors)
            {
                Assert.Single(errors, message => message.Contains("encrypted backup claim skipped", StringComparison.Ordinal));
                Assert.Contains(errors, message => message.Contains("SecretUnavailableException", StringComparison.Ordinal));
            }
            await using var context = database.CreatePlatformContext();
            var attempt = await context.BackupRunAttempts.AsNoTracking().SingleAsync(a => a.RunId == runId);
            Assert.Equal(BackupStatus.Pending, attempt.Status);
            Assert.Null(attempt.LeaseToken);
        });
    }

    [Fact]
    public async Task PollLeasesAnOffBackupBehindMoreThanABatchOfEncryptedOnesWhileTheKeyIsUnreadable()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var database = harness.Database;
            await using var scenario = await BackupApiScenario.CreateAsync(database);
            await BackupStoreHarness.EnsureConnectionAsync(database, scenario.Setup.Tenant.Id, "local");
            var waitingRunIds = new List<Guid>();
            for (var index = 0; index < 16; index++)
            {
                using var encrypted = await scenario.CreateJobRawAsync(EncryptedJobBody(scenario.Agent.AgentId));
                Assert.Equal(HttpStatusCode.Created, encrypted.StatusCode);
                waitingRunIds.Add(await scenario.StartRunAsync(AgentWorld.ReadJson(encrypted).GetProperty("id").GetGuid()));
            }
            scenario.Clock.Advance(TimeSpan.FromSeconds(1));
            for (var index = 0; index < 16; index++)
            {
                using var files = await scenario.CreateJobRawAsync(new
                {
                    name = "Unsupported files", agentId = scenario.Agent.AgentId,
                    configuration = new BackupExecutionConfiguration
                    {
                        Engine = "file-system", Database = "customerfiles", Host = "localhost", Port = null, IntegratedSecurity = true,
                        DatabaseCredentialReference = null, CopyOnly = true, ChecksumPolicy = "Required",
                        Files = new BackupFileSelection { Paths = ["docs"], Includes = ["**"], Excludes = [], SymlinkPolicy = "Skip" },
                        Destinations = [BackupTestDestinations.Local(location: "Backend")], EncryptionPolicy = "Off"
                    }
                });
                Assert.Equal(HttpStatusCode.Created, files.StatusCode);
                waitingRunIds.Add(await scenario.StartRunAsync(AgentWorld.ReadJson(files).GetProperty("id").GetGuid()));
            }
            await using (var context = database.CreatePlatformContext())
                await context.AgentCapabilities.Where(row => row.AgentId == new BackupPlatform.Domain.Identity.AgentId(scenario.Agent.AgentId) && row.Identifier == "file-system.backup.full").ExecuteDeleteAsync();
            scenario.Clock.Advance(TimeSpan.FromSeconds(1));
            using var plain = await scenario.CreateJobRawAsync(new
            {
                name = "Plain backup", agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Local(location: "Backend")],
                    EncryptionPolicy = "Off"
                }
            });
            Assert.Equal(HttpStatusCode.Created, plain.StatusCode);
            var plainRunId = await scenario.StartRunAsync(AgentWorld.ReadJson(plain).GetProperty("id").GetGuid());
            await database.ExecuteAsync("""
                INSERT INTO platform_secrets ("Name", "Ciphertext", "CreatedAt", "UpdatedAt")
                VALUES ('platform-master-key', 'damaged-value', now(), now());
                """);

            using var poll = await scenario.World.PollAsync(scenario.Agent);

            Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
            var task = Assert.Single(AgentWorld.ReadJson(poll).GetProperty("tasks").EnumerateArray());
            Assert.Equal("database-backup", task.GetProperty("type").GetString());
            Assert.Equal(plainRunId, task.GetProperty("backup").GetProperty("runId").GetGuid());
            await using var check = database.CreatePlatformContext();
            var waitingAttempts = await check.BackupRunAttempts.AsNoTracking().Where(a => waitingRunIds.Contains(a.RunId)).ToListAsync();
            Assert.Equal(32, waitingAttempts.Count);
            Assert.All(waitingAttempts, attempt => Assert.Equal((BackupStatus.Pending, (Guid?)null), (attempt.Status, attempt.LeaseToken)));
        });
    }

    [Fact]
    public async Task PollDeliversADueDeletionWhileAnEncryptedBackupWaitsForTheUnreadableKey()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var database = harness.Database;
            var settings = RetentionApiSupport.WorkerConfiguration();
            settings["Backups:Retention:DeleteLeaseDuration"] = "00:00:05";
            settings["Backups:Retention:DeleteRetryInitialDelay"] = "00:00:01";
            await using var scenario = await BackupApiScenario.CreateAsync(database, settings, new MutableClock(new DateTimeOffset(2026, 10, 6, 9, 0, 0, TimeSpan.Zero)));
            await AgentReplicaDeletionApiTests.AcceptAgentBackupAsync(scenario);
            await AgentReplicaDeletionApiTests.MakeDueAsync(scenario);
            await BackupStoreHarness.EnsureConnectionAsync(database, scenario.Setup.Tenant.Id, "local");
            using var encrypted = await scenario.CreateJobRawAsync(EncryptedJobBody(scenario.Agent.AgentId));
            Assert.Equal(HttpStatusCode.Created, encrypted.StatusCode);
            var encryptedRunId = await scenario.StartRunAsync(AgentWorld.ReadJson(encrypted).GetProperty("id").GetGuid());
            await database.ExecuteAsync("""
                INSERT INTO platform_secrets ("Name", "Ciphertext", "CreatedAt", "UpdatedAt")
                VALUES ('platform-master-key', 'damaged-value', now(), now());
                """);

            using var poll = await scenario.World.PollAsync(scenario.Agent);

            Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
            var task = Assert.Single(AgentWorld.ReadJson(poll).GetProperty("tasks").EnumerateArray());
            Assert.Equal("delete-replica", task.GetProperty("type").GetString());
            await using var context = database.CreatePlatformContext();
            var attempt = await context.BackupRunAttempts.AsNoTracking().SingleAsync(a => a.RunId == encryptedRunId);
            Assert.Equal((BackupStatus.Pending, (Guid?)null), (attempt.Status, attempt.LeaseToken));
        });
    }

    private static object EncryptedJobBody(Guid agentId) => new
    {
        name = "Encrypted backup", agentId,
        configuration = new BackupExecutionConfiguration
        {
            Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Local(location: "Backend")],
            EncryptionPolicy = "Required"
        }
    };
}

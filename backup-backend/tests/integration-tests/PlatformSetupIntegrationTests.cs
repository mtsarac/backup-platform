using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Security;
using BackupPlatform.Api.Setup;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Encryption;
using BackupPlatform.Identity;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

public sealed class PlatformSetupIntegrationTests
{
    private const string Password = "Local-only-1a!";
    private const string StatusRoute = "/api/setup/status";
    private const string StartRoute = "/api/setup/start";
    private const string FinishRoute = "/api/setup/finish";

    private static BrowserSession Visitor(AgentWorld world) => new(world.Factory.CreateBrowser());

    private static async Task<JsonElement> StartAsync(BrowserSession visitor)
    {
        using var response = await visitor.SendAsync(HttpMethod.Post, StartRoute);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response);
    }

    private static object FinishBody(Guid attemptId, bool confirmed = true, string password = Password, string login = "setup.admin") => new
    {
        attemptId, displayName = "Setup Admin", loginIdentifier = login, email = $"{login}@example.test", password, confirmed
    };

    private static async Task AssertRateLimitedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.True(response.Headers.RetryAfter?.Delta is { } delta && delta >= TimeSpan.FromSeconds(1));
        Assert.Equal("rate_limited", AgentWorld.ReadJson(response).GetProperty("error").GetString());
    }

    [Fact]
    public async Task SetupOpensOnAnEmptyInstallAndTheLastStepCreatesTheAdministratorAndMasterKey()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            await using var world = await AgentWorld.CreateAsync(harness.Database);
            var visitor = Visitor(world);
            using (var status = await visitor.GetAsync(StatusRoute))
                Assert.True(AgentWorld.ReadJson(status).GetProperty("required").GetBoolean());
            var started = await StartAsync(visitor);
            var attemptId = started.GetProperty("attemptId").GetGuid();
            Assert.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----", started.GetProperty("file").GetString());
            Assert.NotEqual(JsonValueKind.Null, started.GetProperty("code").ValueKind);
            await using (var context = harness.Database.CreatePlatformContext())
                Assert.Empty(await context.Users.AsNoTracking().ToListAsync());
            Assert.False(await world.Factory.Services.GetRequiredService<ISecretStore>().ExistsAsync(PlatformMasterKeyService.Secret, default));

            using var finish = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(attemptId));
            Assert.Equal(HttpStatusCode.NoContent, finish.StatusCode);
            using (var status = await visitor.GetAsync(StatusRoute))
                Assert.False(AgentWorld.ReadJson(status).GetProperty("required").GetBoolean());
            using (var refusedStart = await visitor.SendAsync(HttpMethod.Post, StartRoute))
            {
                Assert.Equal(HttpStatusCode.Conflict, refusedStart.StatusCode);
                Assert.Equal("setup_already_completed", AgentWorld.ReadJson(refusedStart).GetProperty("error").GetString());
            }
            using (var refusedFinish = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(attemptId)))
            {
                Assert.Equal(HttpStatusCode.Conflict, refusedFinish.StatusCode);
                Assert.Equal("setup_already_completed", AgentWorld.ReadJson(refusedFinish).GetProperty("error").GetString());
            }

            string privatePem;
            await using (var context = harness.Database.CreatePlatformContext())
            {
                var user = await context.Users.AsNoTracking().SingleAsync();
                Assert.Equal(UserRole.PlatformAdmin, user.Role);
                Assert.Equal("Setup Admin", user.DisplayName);
                var credential = await context.PasswordCredentials.AsNoTracking().SingleAsync();
                Assert.Equal("setup.admin@example.test", credential.Email);
                Assert.Equal(PasswordVerificationResult.Success, new PasswordHashService().Verify(user.Id, credential.PasswordHash, Password));
                var audits = await context.AuditEvents.AsNoTracking().ToListAsync();
                Assert.Contains(audits, e => e.Action == AuditActions.UserSetupCompleted && e.ActorKind == AuditActorKind.System);
                Assert.Contains(audits, e => e.Action == AuditActions.PlatformMasterKeyCreated);
                privatePem = (await world.Factory.Services.GetRequiredService<ISecretStore>().ResolveAsync(PlatformMasterKeyService.Secret, default)).Reveal();
                var auditText = string.Concat(audits.Select(e => e.DetailsJson + e.TargetId));
                Assert.DoesNotContain(privatePem.Split('\n')[1], auditText);
                Assert.DoesNotContain(Password, auditText);
            }
            Assert.DoesNotContain(privatePem.Split('\n')[1], started.GetRawText());

            var admin = Visitor(world);
            using var login = await admin.SendAsync(HttpMethod.Post, "/api/auth/login", new { loginIdentifier = "setup.admin", password = Password });
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
            using var platform = await admin.GetAsync("/api/test/platform");
            Assert.Equal(HttpStatusCode.OK, platform.StatusCode);
        });
    }

    [Fact]
    public async Task AbandonedUnconfirmedOrInvalidFinishLeavesNoAccountAndANewAttemptStillWorks()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            await using var world = await AgentWorld.CreateAsync(harness.Database);
            var visitor = Visitor(world);
            var abandoned = await StartAsync(visitor);
            using (var unconfirmed = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(abandoned.GetProperty("attemptId").GetGuid(), confirmed: false)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
                Assert.Equal("confirmation_required", AgentWorld.ReadJson(unconfirmed).GetProperty("error").GetString());
            }
            foreach (var (password, error) in new[] { ("password1234", "password_common_or_breached"), ("short12", "password_too_short") })
            {
                using var rejected = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(abandoned.GetProperty("attemptId").GetGuid(), password: password));
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                Assert.Equal(error, AgentWorld.ReadJson(rejected).GetProperty("error").GetString());
            }
            using (var badLogin = await visitor.SendAsync(HttpMethod.Post, FinishRoute, new
            {
                attemptId = abandoned.GetProperty("attemptId").GetGuid(), displayName = "Setup Admin", loginIdentifier = "bad login!",
                email = "setup.admin@example.test", password = Password, confirmed = true
            }))
            {
                Assert.Equal(HttpStatusCode.BadRequest, badLogin.StatusCode);
                var error = AgentWorld.ReadJson(badLogin);
                Assert.Equal("invalid_value", error.GetProperty("error").GetString());
                Assert.Equal("loginIdentifier", error.GetProperty("field").GetString());
            }
            using (var badEmail = await visitor.SendAsync(HttpMethod.Post, FinishRoute, new
            {
                attemptId = abandoned.GetProperty("attemptId").GetGuid(), displayName = "Setup Admin", loginIdentifier = "setup.admin",
                email = "not-an-email", password = Password, confirmed = true
            }))
            {
                Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);
                Assert.Equal("email", AgentWorld.ReadJson(badEmail).GetProperty("field").GetString());
            }
            await using (var context = harness.Database.CreatePlatformContext())
                Assert.Empty(await context.Users.AsNoTracking().ToListAsync());
            Assert.False(await world.Factory.Services.GetRequiredService<ISecretStore>().ExistsAsync(PlatformMasterKeyService.Secret, default));

            var fresh = await StartAsync(visitor);
            Assert.NotEqual(abandoned.GetProperty("attemptId").GetGuid(), fresh.GetProperty("attemptId").GetGuid());
            using var finished = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(fresh.GetProperty("attemptId").GetGuid()));
            Assert.Equal(HttpStatusCode.NoContent, finished.StatusCode);
        });
    }

    [Fact]
    public async Task UnfinishedAttemptFileCannotOpenArtifactsOfTheFinishedInstall()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            await using var world = await AgentWorld.CreateAsync(harness.Database);
            var visitor = Visitor(world);
            var unfinished = await StartAsync(visitor);
            var finished = await StartAsync(visitor);
            Assert.NotEqual(unfinished.GetProperty("file").GetString(), finished.GetProperty("file").GetString());
            using var done = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(finished.GetProperty("attemptId").GetGuid()));
            Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);

            var key = (await world.Factory.Services.GetRequiredService<IPlatformRecoveryKeyProvider>().GetAsync(default))!;
            using var platformRecovery = RSA.Create();
            platformRecovery.ImportSubjectPublicKeyInfo(key.PublicKeySpki, out _);
            using var tenant = RSA.Create(4096);
            var plaintext = RandomNumberGenerator.GetBytes(1024);
            await using var artifact = new MemoryStream();
            await BpeEncryptor.EncryptAsync(new MemoryStream(plaintext), artifact, plaintext.Length,
                [new(BpeRecipientType.TenantWrap, 1, tenant), new(BpeRecipientType.PlatformRecovery, 1, platformRecovery)]);
            using var winner = RecoveryFile.Import(finished.GetProperty("file").GetString()!, finished.GetProperty("code").GetString());
            artifact.Position = 0;
            await using var output = new MemoryStream();
            await BpeDecryptor.DecryptAsync(artifact, output, winner);
            Assert.Equal(plaintext, output.ToArray());

            using var loser = RecoveryFile.Import(unfinished.GetProperty("file").GetString()!, unfinished.GetProperty("code").GetString());
            artifact.Position = 0;
            await Assert.ThrowsAnyAsync<Exception>(() => BpeDecryptor.DecryptAsync(artifact, new MemoryStream(), loser));
            using var lateFinish = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(unfinished.GetProperty("attemptId").GetGuid()));
            Assert.Equal(HttpStatusCode.Conflict, lateFinish.StatusCode);
        });
    }

    [Fact]
    public async Task TwoConcurrentFinishesGiveOneAdministratorAndAClearRefusal()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            await using var world = await AgentWorld.CreateAsync(harness.Database);
            var starter = Visitor(world);
            var first = await StartAsync(starter);
            var second = await StartAsync(starter);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<HttpResponseMessage> FinishAsync(JsonElement start, string login)
            {
                var visitor = Visitor(world);
                await gate.Task;
                return await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(start.GetProperty("attemptId").GetGuid(), login: login));
            }
            var tasks = new[] { FinishAsync(first, "setup.first"), FinishAsync(second, "setup.second") };
            gate.SetResult();
            var responses = await Task.WhenAll(tasks);
            try
            {
                Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], responses.Select(response => response.StatusCode).OrderBy(status => status).ToArray());
                var refused = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
                Assert.Equal("setup_already_completed", AgentWorld.ReadJson(refused).GetProperty("error").GetString());
            }
            finally
            {
                foreach (var response in responses) response.Dispose();
            }
            await using var context = harness.Database.CreatePlatformContext();
            Assert.Equal(1, await context.Users.CountAsync(user => user.Role == UserRole.PlatformAdmin));
            Assert.Equal(1, await context.AuditEvents.CountAsync(e => e.Action == AuditActions.UserSetupCompleted));
            Assert.Equal(1, await context.AuditEvents.CountAsync(e => e.Action == AuditActions.PlatformMasterKeyCreated));
        });
    }

    [Fact]
    public async Task OpenAttemptsAreBoundedAndTheNewestAttemptStillFinishes()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            await using var world = await AgentWorld.CreateAsync(harness.Database, limits: new AgentRateLimitOptions { SetupStartPerClient = PlatformSetupService.MaxOpenAttempts + 1 });
            var visitor = Visitor(world);
            var attempts = new List<JsonElement>();
            for (var index = 0; index < PlatformSetupService.MaxOpenAttempts + 1; index++) attempts.Add(await StartAsync(visitor));
            using (var evicted = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(attempts[0].GetProperty("attemptId").GetGuid())))
            {
                Assert.Equal(HttpStatusCode.Gone, evicted.StatusCode);
                Assert.Equal("setup_attempt_expired", AgentWorld.ReadJson(evicted).GetProperty("error").GetString());
            }
            using var finished = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(attempts[^1].GetProperty("attemptId").GetGuid()));
            Assert.Equal(HttpStatusCode.NoContent, finished.StatusCode);
        });
    }

    [Fact]
    public async Task AttemptExpiresAndARestartedApiLosesOpenAttempts()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var clock = new MutableClock();
            JsonElement first;
            await using (var firstWorld = await AgentWorld.CreateAsync(harness.Database, clock: clock))
            {
                var visitor = Visitor(firstWorld);
                first = await StartAsync(visitor);
                clock.Advance(TimeSpan.FromMinutes(16));
                using var expired = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(first.GetProperty("attemptId").GetGuid()));
                Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);
            }
            await using var restarted = await AgentWorld.CreateAsync(harness.Database, clock: clock);
            var visitor2 = Visitor(restarted);
            using var lost = await visitor2.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(first.GetProperty("attemptId").GetGuid()));
            Assert.Equal(HttpStatusCode.Gone, lost.StatusCode);
            using var status = await visitor2.GetAsync(StatusRoute);
            Assert.True(AgentWorld.ReadJson(status).GetProperty("required").GetBoolean());
            var next = await StartAsync(visitor2);
            using var finished = await visitor2.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(next.GetProperty("attemptId").GetGuid()));
            Assert.Equal(HttpStatusCode.NoContent, finished.StatusCode);
        });
    }

    [Fact]
    public async Task AnonymousSetupEndpointsAreRateLimitedAndRejectOversizedBodies()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var limits = new AgentRateLimitOptions { SetupStatusPerClient = 1, SetupStartPerClient = 1, SetupFinishPerClient = 1 };
            await using var world = await AgentWorld.CreateAsync(harness.Database, limits: limits);
            var visitor = Visitor(world);
            using (var accepted = await visitor.GetAsync(StatusRoute)) Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            using (var limited = await visitor.GetAsync(StatusRoute)) await AssertRateLimitedAsync(limited);
            var started = await StartAsync(visitor);
            using (var limitedStart = await visitor.SendAsync(HttpMethod.Post, StartRoute)) await AssertRateLimitedAsync(limitedStart);
            using (var firstFinish = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(started.GetProperty("attemptId").GetGuid(), confirmed: false)))
                Assert.Equal(HttpStatusCode.BadRequest, firstFinish.StatusCode);
            using (var limitedFinish = await visitor.SendAsync(HttpMethod.Post, FinishRoute, FinishBody(started.GetProperty("attemptId").GetGuid(), confirmed: false)))
                await AssertRateLimitedAsync(limitedFinish);
        });
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            await using var world = await AgentWorld.CreateAsync(harness.Database);
            var visitor = Visitor(world);
            var started = await StartAsync(visitor);
            using var oversized = await visitor.SendAsync(HttpMethod.Post, FinishRoute, new
            {
                attemptId = started.GetProperty("attemptId").GetGuid(), displayName = new string('a', 20_000), loginIdentifier = "setup.admin",
                email = "setup.admin@example.test", password = Password, confirmed = true
            });
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
            await using var context = harness.Database.CreatePlatformContext();
            Assert.Empty(await context.Users.AsNoTracking().ToListAsync());
        });
    }
}

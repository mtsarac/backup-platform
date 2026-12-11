using System.Net;
using System.Text.Json;
using BackupPlatform.Api.Security;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Identity;
using BackupPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BackupPlatform.IntegrationTests;

public sealed class TotpAndRecoveryIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static BrowserSession CreateBrowser(AgentWorld world, string? ip = null)
    {
        var browser = new BrowserSession(world.Factory.CreateBrowser());
        browser.Client.DefaultRequestHeaders.UserAgent.ParseAdd("TotpTest/1.0");
        var clientIp = ip ?? $"198.51.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}";
        browser.Client.DefaultRequestHeaders.Add("X-Forwarded-For", clientIp);
        return browser;
    }

    private static async Task<(BrowserSession Browser, bool SecondFactorRequired)> SignInAsync(AgentWorld world, Account account, string? ip = null)
    {
        var browser = CreateBrowser(world, ip);
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/auth/login", new { loginIdentifier = account.Identifier, password = account.Password });
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return (browser, false);
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = AgentWorld.ReadJson(response);
        Assert.True(json.GetProperty("secondFactorRequired").GetBoolean());
        return (browser, true);
    }

    private static async Task<(string ManualEntryKey, List<string> RecoveryCodes)> EnrolTotpAsync(AgentWorld world, BrowserSession browser, Account account)
    {
        using var setupResp = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/setup");
        Assert.Equal(HttpStatusCode.OK, setupResp.StatusCode);
        var setupJson = AgentWorld.ReadJson(setupResp);
        var setupToken = setupJson.GetProperty("setupToken").GetString()!;
        var manualEntryKey = setupJson.GetProperty("manualEntryKey").GetString()!;

        var secretBytes = Totp.DecodeBase32(manualEntryKey);
        var step = Totp.CurrentStep(world.Clock.GetUtcNow());
        var code = Totp.ComputeCode(secretBytes, step);

        using var enrollResp = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/enroll", new
        {
            setupToken,
            code,
            currentPassword = account.Password
        });
        Assert.Equal(HttpStatusCode.OK, enrollResp.StatusCode);
        var enrollJson = AgentWorld.ReadJson(enrollResp);
        var codes = enrollJson.GetProperty("recoveryCodes").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(10, codes.Count);
        return (manualEntryKey, codes);
    }

    [Fact]
    public async Task SignInWithAndWithoutFactor_RestrictedSessionCannotReachApis()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (browser1, secondFactorRequired1) = await SignInAsync(world, account);
        Assert.False(secondFactorRequired1);
        using (var me = await browser1.GetAsync("/api/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        var (manualKey, _) = await EnrolTotpAsync(world, browser1, account);
        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));

        var (browser2, secondFactorRequired2) = await SignInAsync(world, account);
        Assert.True(secondFactorRequired2);

        using (var me = await browser2.GetAsync("/api/me"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, me.StatusCode);
        }
        using (var sessions = await browser2.GetAsync("/api/auth/sessions"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, sessions.StatusCode);
        }

        var secretBytes = Totp.DecodeBase32(manualKey);
        var code = Totp.ComputeCode(secretBytes, Totp.CurrentStep(world.Clock.GetUtcNow()));
        using (var verify = await browser2.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code }))
        {
            Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
        }

        using (var me = await browser2.GetAsync("/api/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }
    }

    [Fact]
    public async Task CodeReuseAndClockSkewBoundaries()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (initialBrowser, _) = await SignInAsync(world, account);
        var (manualKey, _) = await EnrolTotpAsync(world, initialBrowser, account);
        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));
        var secretBytes = Totp.DecodeBase32(manualKey);

        var (session1, _) = await SignInAsync(world, account);
        var (session2, _) = await SignInAsync(world, account);

        var currentStep = Totp.CurrentStep(world.Clock.GetUtcNow());
        var code = Totp.ComputeCode(secretBytes, currentStep);

        using (var v1 = await session1.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code }))
        {
            Assert.Equal(HttpStatusCode.NoContent, v1.StatusCode);
        }

        using (var v2 = await session2.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, v2.StatusCode);
        }

        var (session3, _) = await SignInAsync(world, account);
        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds * 5));
        var skewStep = Totp.CurrentStep(world.Clock.GetUtcNow());
        var validSkewCode = Totp.ComputeCode(secretBytes, skewStep);
        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));
        using (var v3 = await session3.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code = validSkewCode }))
        {
            Assert.Equal(HttpStatusCode.NoContent, v3.StatusCode);
        }

        var (session4, _) = await SignInAsync(world, account);
        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds * 5));
        var oldStep = Totp.CurrentStep(world.Clock.GetUtcNow());
        var expiredCode = Totp.ComputeCode(secretBytes, oldStep);
        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds * 3));
        using (var v4 = await session4.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code = expiredCode }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, v4.StatusCode);
        }
    }

    [Fact]
    public async Task RecoveryCodeSingleUseAndConcurrentRacingUse()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (initialBrowser, _) = await SignInAsync(world, account);
        var (_, recoveryCodes) = await EnrolTotpAsync(world, initialBrowser, account);

        var (session1, _) = await SignInAsync(world, account);
        using (var r1 = await session1.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = recoveryCodes[0] }))
        {
            Assert.Equal(HttpStatusCode.NoContent, r1.StatusCode);
        }
        using (var me = await session1.GetAsync("/api/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        var (session2, _) = await SignInAsync(world, account);
        using (var r2 = await session2.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = recoveryCodes[0] }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, r2.StatusCode);
        }

        var (race1, _) = await SignInAsync(world, account);
        var (race2, _) = await SignInAsync(world, account);

        var task1 = race1.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = recoveryCodes[1] });
        var task2 = race2.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = recoveryCodes[1] });

        var responses = await Task.WhenAll(task1, task2);
        var statuses = responses.Select(r => r.StatusCode).ToList();

        Assert.Contains(HttpStatusCode.NoContent, statuses);
        Assert.Contains(HttpStatusCode.Unauthorized, statuses);
    }

    [Fact]
    public async Task RegeneratingRecoveryCodesInvalidatesOldCodes()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (browser, _) = await SignInAsync(world, account);
        var (_, initialCodes) = await EnrolTotpAsync(world, browser, account);

        using var regenResp = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/recovery-codes/regenerate", new { currentPassword = account.Password });
        Assert.Equal(HttpStatusCode.OK, regenResp.StatusCode);
        var regenJson = AgentWorld.ReadJson(regenResp);
        var newCodes = regenJson.GetProperty("recoveryCodes").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(10, newCodes.Count);

        var (session1, _) = await SignInAsync(world, account);
        using (var oldCheck = await session1.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = initialCodes[0] }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, oldCheck.StatusCode);
        }

        var (session2, _) = await SignInAsync(world, account);
        using (var newCheck = await session2.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = newCodes[0] }))
        {
            Assert.Equal(HttpStatusCode.NoContent, newCheck.StatusCode);
        }
    }

    [Fact]
    public async Task RateLimitingOnTotpAndRecoveryAttempts()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (browser, _) = await SignInAsync(world, account);
        var (manualKey, _) = await EnrolTotpAsync(world, browser, account);

        var (sessionTotp, _) = await SignInAsync(world, account);
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            using var fail = await sessionTotp.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code = "000000" });
            Assert.Equal(HttpStatusCode.Unauthorized, fail.StatusCode);
        }

        using (var locked = await sessionTotp.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code = "000000" }))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            Assert.NotNull(locked.Headers.RetryAfter);
        }

        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds * 2));

        var secretBytes = Totp.DecodeBase32(manualKey);
        var validCode = Totp.ComputeCode(secretBytes, Totp.CurrentStep(world.Clock.GetUtcNow()));
        using (var ok = await sessionTotp.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code = validCode }))
        {
            Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        }

        var (sessionRecovery, _) = await SignInAsync(world, account);
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            using var fail = await sessionRecovery.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = "WRONG-CODE-0000" });
            Assert.Equal(HttpStatusCode.Unauthorized, fail.StatusCode);
        }

        using (var locked = await sessionRecovery.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = "WRONG-CODE-0000" }))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        }
    }

    [Fact]
    public async Task EnrolmentAndRemovalWithoutSecurityVerificationRefused()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (browser, _) = await SignInAsync(world, account);

        using (var setup = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/setup"))
        {
            Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
            var setupJson = AgentWorld.ReadJson(setup);
            var setupToken = setupJson.GetProperty("setupToken").GetString()!;
            var manualKey = setupJson.GetProperty("manualEntryKey").GetString()!;
            var code = Totp.ComputeCode(Totp.DecodeBase32(manualKey), Totp.CurrentStep(world.Clock.GetUtcNow()));

            using var badPw = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/enroll", new
            {
                setupToken,
                code,
                currentPassword = "Wrong-password!"
            });
            Assert.Equal(HttpStatusCode.BadRequest, badPw.StatusCode);
            Assert.Equal("current_password_incorrect", AgentWorld.ReadJson(badPw).GetProperty("error").GetString());

            using var badCode = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/enroll", new
            {
                setupToken,
                code = "not-a-code",
                currentPassword = account.Password
            });
            Assert.Equal(HttpStatusCode.BadRequest, badCode.StatusCode);
            Assert.Equal("invalid_verification_code", AgentWorld.ReadJson(badCode).GetProperty("error").GetString());
        }

        await EnrolTotpAsync(world, browser, account);

        using (var badRemove = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new
        {
            currentPassword = "Wrong-password!",
            code = "000000"
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badRemove.StatusCode);
            Assert.Equal("security_verification_failed", AgentWorld.ReadJson(badRemove).GetProperty("error").GetString());
        }

        using (var goodRemove = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new
        {
            currentPassword = account.Password
        }))
        {
            Assert.Equal(HttpStatusCode.NoContent, goodRemove.StatusCode);
        }

        var (afterRemove, secondFactorRequired) = await SignInAsync(world, account);
        Assert.False(secondFactorRequired);
    }

    [Fact]
    public async Task AuditEventsRecordedWithoutPlaintextSecretsOrCodes()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (browser, _) = await SignInAsync(world, account);
        var (secret, codes) = await EnrolTotpAsync(world, browser, account);

        await browser.SendAsync(HttpMethod.Post, "/api/auth/security/recovery-codes/regenerate", new { currentPassword = account.Password });

        var (session, _) = await SignInAsync(world, account);
        await session.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = codes[0] });

        await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new { currentPassword = account.Password });
        await using var db = fixture.CreatePlatformContext();
        var audits = await db.AuditEvents
            .Where(a => a.ActorUserId == account.UserId)
            .OrderBy(a => a.At)
            .ToListAsync();

        var actions = audits.Select(a => a.Action).ToList();
        Assert.Contains(AuditActions.TotpEnrolled, actions);
        Assert.Contains(AuditActions.TotpRemoved, actions);
        Assert.Contains(AuditActions.RecoveryCodesRegenerated, actions);

        foreach (var audit in audits)
        {
            var rawJson = audit.DetailsJson ?? "";
            Assert.DoesNotContain(secret, rawJson, StringComparison.OrdinalIgnoreCase);
            foreach (var code in codes)
            {
                Assert.DoesNotContain(code, rawJson, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task RateLimitingOnTotpEnrollmentRemovalAndRegeneration()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (browser, _) = await SignInAsync(world, account);

        using (var setup = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/setup"))
        {
            Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
            var setupJson = AgentWorld.ReadJson(setup);
            var setupToken = setupJson.GetProperty("setupToken").GetString()!;
            var manualKey = setupJson.GetProperty("manualEntryKey").GetString()!;
            var code = Totp.ComputeCode(Totp.DecodeBase32(manualKey), Totp.CurrentStep(world.Clock.GetUtcNow()));

            for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            {
                using var fail = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/enroll", new
                {
                    setupToken,
                    code,
                    currentPassword = "WrongPassword!"
                });
                Assert.Equal(HttpStatusCode.BadRequest, fail.StatusCode);
            }

            using var locked = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/enroll", new
            {
                setupToken,
                code,
                currentPassword = "WrongPassword!"
            });
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            Assert.Equal("too_many_attempts", AgentWorld.ReadJson(locked).GetProperty("error").GetString());
            Assert.NotNull(locked.Headers.RetryAfter);
        }

        world.Clock.Advance(LoginThrottle.MaxWait);
        browser.Client.DefaultRequestHeaders.Remove("X-Forwarded-For");
        browser.Client.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.201");
        var (manualKeyEnrolled, _) = await EnrolTotpAsync(world, browser, account);

        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            using var fail = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new
            {
                currentPassword = "WrongPassword!"
            });
            Assert.Equal(HttpStatusCode.BadRequest, fail.StatusCode);
        }
        using (var locked = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new
        {
            currentPassword = "WrongPassword!"
        }))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            Assert.Equal("too_many_attempts", AgentWorld.ReadJson(locked).GetProperty("error").GetString());
        }

        world.Clock.Advance(LoginThrottle.MaxWait);
        browser.Client.DefaultRequestHeaders.Remove("X-Forwarded-For");
        browser.Client.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.202");

        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            using var fail = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new
            {
                code = "999999"
            });
            Assert.Equal(HttpStatusCode.BadRequest, fail.StatusCode);
        }
        using (var locked = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new
        {
            code = "999999"
        }))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            Assert.Equal("too_many_attempts", AgentWorld.ReadJson(locked).GetProperty("error").GetString());
        }

        world.Clock.Advance(LoginThrottle.MaxWait);
        browser.Client.DefaultRequestHeaders.Remove("X-Forwarded-For");
        browser.Client.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.203");
        var validCode = Totp.ComputeCode(Totp.DecodeBase32(manualKeyEnrolled), Totp.CurrentStep(world.Clock.GetUtcNow()));
        using (var clearTotpThrottle = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/recovery-codes/regenerate", new { code = validCode }))
        {
            Assert.Equal(HttpStatusCode.OK, clearTotpThrottle.StatusCode);
        }
        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));
        browser.Client.DefaultRequestHeaders.Remove("X-Forwarded-For");
        browser.Client.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.204");

        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            using var fail = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/recovery-codes/regenerate", new
            {
                code = "999999"
            });
            Assert.Equal(HttpStatusCode.BadRequest, fail.StatusCode);
        }
        using (var locked = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/recovery-codes/regenerate", new
            {
                code = "999999"
            }))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            Assert.Equal("too_many_attempts", AgentWorld.ReadJson(locked).GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task TotpCodeConsumedAtomicallyInRemovalAndRegeneration_ReplayRefused()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (browser, _) = await SignInAsync(world, account);
        var (manualKey, _) = await EnrolTotpAsync(world, browser, account);
        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));

        var secretBytes = Totp.DecodeBase32(manualKey);
        var currentCode = Totp.ComputeCode(secretBytes, Totp.CurrentStep(world.Clock.GetUtcNow()));

        using (var firstRegen = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/recovery-codes/regenerate", new { code = currentCode }))
        {
            Assert.Equal(HttpStatusCode.OK, firstRegen.StatusCode);
        }

        using (var replayedRegen = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/recovery-codes/regenerate", new { code = currentCode }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, replayedRegen.StatusCode);
        }

        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));
        var removeCode = Totp.ComputeCode(secretBytes, Totp.CurrentStep(world.Clock.GetUtcNow()));

        using (var removeResp = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new { code = removeCode }))
        {
            Assert.Equal(HttpStatusCode.NoContent, removeResp.StatusCode);
        }

        using (var removeReplay = await browser.SendAsync(HttpMethod.Post, "/api/auth/security/totp/remove", new { code = removeCode }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, removeReplay.StatusCode);
        }
    }

    [Fact]
    public async Task ConcurrentTotpEnrollmentDoesNotOverwriteCredential()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var (browser1, _) = await SignInAsync(world, account);
        var (browser2, _) = await SignInAsync(world, account);

        using var setupResp1 = await browser1.SendAsync(HttpMethod.Post, "/api/auth/security/totp/setup");
        Assert.Equal(HttpStatusCode.OK, setupResp1.StatusCode);
        var json1 = AgentWorld.ReadJson(setupResp1);
        var token1 = json1.GetProperty("setupToken").GetString()!;
        var key1 = json1.GetProperty("manualEntryKey").GetString()!;
        var code1 = Totp.ComputeCode(Totp.DecodeBase32(key1), Totp.CurrentStep(world.Clock.GetUtcNow()));

        using var setupResp2 = await browser2.SendAsync(HttpMethod.Post, "/api/auth/security/totp/setup");
        Assert.Equal(HttpStatusCode.OK, setupResp2.StatusCode);
        var json2 = AgentWorld.ReadJson(setupResp2);
        var token2 = json2.GetProperty("setupToken").GetString()!;
        var key2 = json2.GetProperty("manualEntryKey").GetString()!;
        var code2 = Totp.ComputeCode(Totp.DecodeBase32(key2), Totp.CurrentStep(world.Clock.GetUtcNow()));

        var task1 = browser1.SendAsync(HttpMethod.Post, "/api/auth/security/totp/enroll", new
        {
            setupToken = token1,
            code = code1,
            currentPassword = account.Password
        });
        var task2 = browser2.SendAsync(HttpMethod.Post, "/api/auth/security/totp/enroll", new
        {
            setupToken = token2,
            code = code2,
            currentPassword = account.Password
        });

        var responses = await Task.WhenAll(task1, task2);
        var statuses = responses.Select(r => r.StatusCode).ToList();

        Assert.Contains(HttpStatusCode.OK, statuses);
        Assert.Contains(HttpStatusCode.Conflict, statuses);

        var successResp = responses.Single(r => r.StatusCode == HttpStatusCode.OK);
        var successJson = AgentWorld.ReadJson(successResp);
        var issuedCodes = successJson.GetProperty("recoveryCodes").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(10, issuedCodes.Count);

        world.Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));

        var winningKey = responses[0].StatusCode == HttpStatusCode.OK ? key1 : key2;

        var (loginBrowser, secondFactorReq) = await SignInAsync(world, account);
        Assert.True(secondFactorReq);

        var winningCode = Totp.ComputeCode(Totp.DecodeBase32(winningKey), Totp.CurrentStep(world.Clock.GetUtcNow()));
        using (var verify = await loginBrowser.SendAsync(HttpMethod.Post, "/api/auth/second-factor/totp", new { code = winningCode }))
        {
            Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
        }

        var (recoveryBrowser, req2) = await SignInAsync(world, account);
        Assert.True(req2);
        using (var recVerify = await recoveryBrowser.SendAsync(HttpMethod.Post, "/api/auth/second-factor/recovery-code", new { recoveryCode = issuedCodes[0] }))
        {
            Assert.Equal(HttpStatusCode.NoContent, recVerify.StatusCode);
        }
    }

    [Fact]
    public async Task SaveChallengeAsyncCleansUpExpiredChallengesInDatabase()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();

        var store = new PostgreSqlIdentityStore(fixture.Options);
        var now = world.Clock.GetUtcNow();

        var expiredChallenge = new PasskeyChallenge(
            Guid.NewGuid(), account.UserId, null, "login", "{}", now.AddMinutes(-10), now.AddMinutes(-5));

        await using (var db = fixture.CreatePlatformContext())
        {
            db.PasskeyChallenges.Add(expiredChallenge);
            await db.SaveChangesAsync();
        }

        var activeChallenge = new PasskeyChallenge(
            Guid.NewGuid(), account.UserId, null, "login", "{}", now, now.AddMinutes(5));
        await store.SaveChallengeAsync(activeChallenge, default);

        await using (var db = fixture.CreatePlatformContext())
        {
            var inDb = await db.PasskeyChallenges.Where(c => c.UserId == account.UserId).ToListAsync();
            Assert.DoesNotContain(inDb, c => c.Id == expiredChallenge.Id);
            Assert.Contains(inDb, c => c.Id == activeChallenge.Id);
        }
    }
}

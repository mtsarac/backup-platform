using System.Net;
using BackupPlatform.Api.Notifications;
using BackupPlatform.Api.Security;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Identity;
using BackupPlatform.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupPlatform.IntegrationTests;

public sealed class DemoRequestIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private sealed class RecordingMailer : IAccountMailer
    {
        public List<(string To, DemoRequestNotice Notice)> Demo { get; } = [];
        public bool Available { get; set; } = true;
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(Available);
        public void Enqueue(AccountMail mail) { }
        public Task<bool?> SendSecurityNoticeAsync(string to, string eventType, DateTimeOffset occurredAt, CancellationToken cancellationToken) => Task.FromResult<bool?>(false);
        public Task<bool?> SendDemoRequestNoticeAsync(string to, DemoRequestNotice notice, CancellationToken cancellationToken)
        {
            lock (Demo) Demo.Add((to, notice));
            return Task.FromResult<bool?>(true);
        }
    }

    private async Task<(AgentWorld World, RecordingMailer Mailer)> CreateWorldAsync(AgentRateLimitOptions? limits = null)
    {
        var mailer = new RecordingMailer();
        var world = await AgentWorld.CreateAsync(fixture, limits: limits, configureServices: services =>
        {
            services.RemoveAll<IAccountMailer>();
            services.AddSingleton<IAccountMailer>(mailer);
        });
        return (world, mailer);
    }

    private static BrowserSession Visitor(AgentWorld world) => new(world.Factory.CreateBrowser());

    private static object Valid(string? tag = null) => new
    {
        name = "Ada Lovelace",
        company = $"Analytical Engines {tag}",
        email = $"ada-{tag ?? Guid.NewGuid().ToString("N")}@example.com",
        message = "We would like a demo of the backup platform."
    };

    private static async Task<HttpResponseMessage> PostAsync(BrowserSession visitor, object body) =>
        await visitor.SendAsync(HttpMethod.Post, "/api/demo-requests", body);

    [Fact]
    public async Task Visitor_StoresADemoRequestAndAPlatformAdminListsIt()
    {
        var (world, _) = await CreateWorldAsync();
        await using var _1 = world;
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        var tag = Guid.NewGuid().ToString("N")[..10];

        using var created = await PostAsync(Visitor(world), Valid(tag));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();

        using var list = await admin.GetAsync("/api/demo-requests");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var item = AgentWorld.ReadJson(list).GetProperty("items").EnumerateArray().Single(entry => entry.GetProperty("company").GetString()!.EndsWith(tag));
        Assert.Equal(id, item.GetProperty("id").GetGuid());
        Assert.Equal("Ada Lovelace", item.GetProperty("name").GetString());
        Assert.Equal($"Analytical Engines {tag}", item.GetProperty("company").GetString());
        Assert.Equal($"ada-{tag}@example.com", item.GetProperty("email").GetString());
        Assert.Equal("We would like a demo of the backup platform.", item.GetProperty("message").GetString());
        Assert.True(item.GetProperty("createdAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task List_IsPagedNewestFirstWithTheTotalCount()
    {
        var (world, _) = await CreateWorldAsync();
        await using var _1 = world;
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        var tag = Guid.NewGuid().ToString("N")[..10];
        var visitor = Visitor(world);
        foreach (var index in new[] { 1, 2, 3 })
        {
            using var response = await PostAsync(visitor, new { name = "N", company = $"Row{index} {tag}", email = "n@example.com", message = "m" });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            world.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20);
        }

        using var first = await admin.GetAsync($"/api/demo-requests?search={tag}&pageSize=2");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstPage = AgentWorld.ReadJson(first);
        Assert.Equal(3, firstPage.GetProperty("totalCount").GetInt32());
        Assert.Equal([$"Row3 {tag}", $"Row2 {tag}"], firstPage.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("company").GetString()!).ToArray());

        using var second = await admin.GetAsync($"/api/demo-requests?search={tag}&pageSize=2&page=2");
        Assert.Equal([$"Row1 {tag}"], AgentWorld.ReadJson(second).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("company").GetString()!).ToArray());

        using var invalid = await admin.GetAsync("/api/demo-requests?pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task List_IsNewestFirstAndRefusesNonPlatformAdmins()
    {
        var (world, _) = await CreateWorldAsync();
        await using var _1 = world;
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        var tag = Guid.NewGuid().ToString("N")[..10];
        var visitor = Visitor(world);
        foreach (var company in new[] { "First", "Second" })
        {
            using var response = await PostAsync(visitor, new { name = "N", company = $"{company} {tag}", email = "n@example.com", message = "m" });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            world.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20);
        }

        using var list = await admin.GetAsync("/api/demo-requests");
        var companies = AgentWorld.ReadJson(list).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("company").GetString()!).Where(company => company.EndsWith(tag)).ToArray();
        Assert.Equal([$"Second {tag}", $"First {tag}"], companies);

        var tenantUser = await world.SignInAsync(await world.SeedUserAsync());
        using var forbidden = await tenantUser.GetAsync("/api/demo-requests");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var anonymous = await Visitor(world).GetAsync("/api/demo-requests");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    public static TheoryData<string, string?, string, string> Invalid => new()
    {
        { "name", null, "name", "required" },
        { "name", "   ", "name", "required" },
        { "name", new string('a', 101), "name", "too_long" },
        { "company", "", "company", "required" },
        { "company", new string('a', 151), "company", "too_long" },
        { "email", "", "email", "required" },
        { "email", "not-an-email", "email", "invalid_value" },
        { "email", "a b@example.com", "email", "invalid_value" },
        { "email", "Ada <ada@example.com>", "email", "invalid_value" },
        { "email", $"{new string('a', 250)}@example.com", "email", "too_long" },
        { "message", " ", "message", "required" },
        { "message", new string('a', 2001), "message", "too_long" }
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task InvalidField_IsRefusedWithFieldAndCodeAndNothingIsStored(string field, string? value, string expectedField, string expectedCode)
    {
        var (world, _) = await CreateWorldAsync();
        await using var _1 = world;
        var tag = Guid.NewGuid().ToString("N")[..10];
        var fields = new Dictionary<string, string?>
        {
            ["name"] = "Ada", ["company"] = $"Co {tag}", ["email"] = "ada@example.com", ["message"] = $"m {tag}"
        };
        fields[field] = value;

        using var response = await PostAsync(Visitor(world), fields);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = AgentWorld.ReadJson(response);
        Assert.Equal("invalid_request", error.GetProperty("error").GetString());
        Assert.Equal(expectedField, error.GetProperty("field").GetString());
        Assert.Equal(expectedCode, error.GetProperty("code").GetString());
        await using var context = fixture.CreatePlatformContext();
        Assert.Equal(0, await context.DemoRequests.CountAsync(row => row.Company == $"Co {tag}" || row.Message == $"m {tag}"));
    }

    [Fact]
    public async Task MissingBody_IsRefusedAsInvalid()
    {
        var (world, _) = await CreateWorldAsync();
        await using var _1 = world;

        using var response = await Visitor(world).SendAsync(HttpMethod.Post, "/api/demo-requests");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Visitor_IsRateLimitedAfterTheBudgetAndRejectedRequestsStoreNothing()
    {
        var (world, _) = await CreateWorldAsync(new AgentRateLimitOptions { DemoRequestsPerClient = 2 });
        await using var _1 = world;
        var visitor = Visitor(world);
        var tag = Guid.NewGuid().ToString("N")[..10];
        for (var index = 0; index < 2; index++)
        {
            using var accepted = await PostAsync(visitor, Valid($"{tag}{index}"));
            Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        }

        using var limited = await PostAsync(visitor, Valid($"{tag}x"));

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta is { } delta && delta >= TimeSpan.FromSeconds(1));
        await using var context = fixture.CreatePlatformContext();
        Assert.Equal(2, await context.DemoRequests.CountAsync(row => row.Company.EndsWith(tag + "0") || row.Company.EndsWith(tag + "1") || row.Company.EndsWith(tag + "x")));
    }

    [Fact]
    public async Task NotificationPreference_DefaultsOffRoundTripsAndIsPlatformAdminOnly()
    {
        var (world, _) = await CreateWorldAsync();
        await using var _1 = world;
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));

        using var initial = await admin.GetAsync("/api/demo-requests/notification-preference");
        Assert.False(AgentWorld.ReadJson(initial).GetProperty("enabled").GetBoolean());

        using var enabled = await admin.SendAsync(HttpMethod.Put, "/api/demo-requests/notification-preference", new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.True(AgentWorld.ReadJson(enabled).GetProperty("enabled").GetBoolean());
        using var again = await admin.SendAsync(HttpMethod.Put, "/api/demo-requests/notification-preference", new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        using var afterEnable = await admin.GetAsync("/api/demo-requests/notification-preference");
        Assert.True(AgentWorld.ReadJson(afterEnable).GetProperty("enabled").GetBoolean());

        using var disabled = await admin.SendAsync(HttpMethod.Put, "/api/demo-requests/notification-preference", new { enabled = false });
        Assert.False(AgentWorld.ReadJson(disabled).GetProperty("enabled").GetBoolean());

        var tenantUser = await world.SignInAsync(await world.SeedUserAsync());
        using var forbiddenGet = await tenantUser.GetAsync("/api/demo-requests/notification-preference");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenGet.StatusCode);
        using var forbiddenPut = await tenantUser.SendAsync(HttpMethod.Put, "/api/demo-requests/notification-preference", new { enabled = true });
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenPut.StatusCode);
        using var missing = await admin.SendAsync(HttpMethod.Put, "/api/demo-requests/notification-preference");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
    }

    [Fact]
    public async Task NewRequest_NotifiesEveryPlatformAdminInAppAndEmailsOnlyVerifiedOptedInAdmins()
    {
        var (world, mailer) = await CreateWorldAsync();
        await using var _1 = world;
        var optedInEmail = $"in-{Guid.NewGuid():N}@example.com";
        var optedIn = await world.SeedUserAsync(platformAdmin: true, email: optedInEmail, emailVerified: true);
        var notOptedIn = await world.SeedUserAsync(platformAdmin: true, email: $"out-{Guid.NewGuid():N}@example.com", emailVerified: true);
        var unverified = await world.SeedUserAsync(platformAdmin: true, email: $"unverified-{Guid.NewGuid():N}@example.com");
        var tenantUser = await world.SeedUserAsync(email: $"tenant-{Guid.NewGuid():N}@example.com", emailVerified: true);
        foreach (var account in new[] { optedIn, unverified, tenantUser })
        {
            var session = await world.SignInAsync(account);
            using var response = await session.SendAsync(HttpMethod.Put, "/api/demo-requests/notification-preference", new { enabled = true });
            Assert.Equal(account == tenantUser ? HttpStatusCode.Forbidden : HttpStatusCode.OK, response.StatusCode);
        }
        var tag = Guid.NewGuid().ToString("N")[..10];

        using var created = await PostAsync(Visitor(world), Valid(tag));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var requestId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var worker = scope.ServiceProvider.GetRequiredService<SecurityNotificationMailWorker>();
        while (await worker.ProcessDemoRequestsAsync(default) > 0) { }

        async Task<int> InAppAsync(UserId user)
        {
            await using var context = fixture.CreatePlatformContext();
            return await (from item in context.UserNotifications
                          join notificationEvent in context.NotificationEvents on item.EventId equals notificationEvent.Id
                          where item.UserId == user && notificationEvent.Type == NotificationEventTypes.DemoRequestCreated && notificationEvent.SubjectId == requestId
                          select item).CountAsync();
        }

        Assert.Equal(1, await InAppAsync(optedIn.UserId));
        Assert.Equal(1, await InAppAsync(notOptedIn.UserId));
        Assert.Equal(1, await InAppAsync(unverified.UserId));
        Assert.Equal(0, await InAppAsync(tenantUser.UserId));
        var sent = mailer.Demo.Where(mail => mail.Notice.Company.EndsWith(tag) && mail.To == optedInEmail).ToList();
        var mail = Assert.Single(sent);
        Assert.DoesNotContain(mailer.Demo, item => item.To.StartsWith("out-") || item.To.StartsWith("unverified-") || item.To.StartsWith("tenant-"));
        Assert.Equal($"ada-{tag}@example.com", mail.Notice.Email);
        Assert.Equal("Ada Lovelace", mail.Notice.Name);
        Assert.Equal("We would like a demo of the backup platform.", mail.Notice.Message);

        while (await worker.ProcessDemoRequestsAsync(default) > 0) { }
        Assert.Single(mailer.Demo, item => item.Notice.Company.EndsWith(tag) && item.To == optedInEmail);
    }

    [Fact]
    public async Task OversizedBody_IsRefusedBeforeItIsRead()
    {
        var (world, _) = await CreateWorldAsync();
        await using var _1 = world;

        using var response = await PostAsync(Visitor(world), new { name = "Ada", company = "Co", email = "ada@example.com", message = new string('a', 100_000) });

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task UnavailableRelay_KeepsOptedInNotificationsPendingAndSendsThemOnceItReturns()
    {
        var (world, mailer) = await CreateWorldAsync();
        await using var _1 = world;
        var optedInEmail = $"in-{Guid.NewGuid():N}@example.com";
        var optedIn = await world.SeedUserAsync(platformAdmin: true, email: optedInEmail, emailVerified: true);
        var session = await world.SignInAsync(optedIn);
        using var preference = await session.SendAsync(HttpMethod.Put, "/api/demo-requests/notification-preference", new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, preference.StatusCode);
        var tag = Guid.NewGuid().ToString("N")[..10];
        using var created = await PostAsync(Visitor(world), Valid(tag));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var worker = scope.ServiceProvider.GetRequiredService<SecurityNotificationMailWorker>();

        mailer.Available = false;
        await worker.ProcessDemoRequestsAsync(default);
        Assert.DoesNotContain(mailer.Demo, item => item.Notice.Company.EndsWith(tag) && item.To == optedInEmail);

        mailer.Available = true;
        while (await worker.ProcessDemoRequestsAsync(default) > 0) { }
        Assert.Single(mailer.Demo, item => item.Notice.Company.EndsWith(tag) && item.To == optedInEmail);
    }

    [Fact]
    public async Task OptedInAdminWhoIsDisabledOrNoLongerPlatformAdmin_GetsNoVisitorMail()
    {
        var (world, mailer) = await CreateWorldAsync();
        await using var _1 = world;
        var active = await world.SeedUserAsync(platformAdmin: true, email: $"active-{Guid.NewGuid():N}@example.com", emailVerified: true);
        var disabled = await world.SeedUserAsync(platformAdmin: true, email: $"disabled-{Guid.NewGuid():N}@example.com", emailVerified: true);
        var demoted = await world.SeedUserAsync(platformAdmin: true, email: $"demoted-{Guid.NewGuid():N}@example.com", emailVerified: true);
        foreach (var account in new[] { active, disabled, demoted })
        {
            var session = await world.SignInAsync(account);
            using var response = await session.SendAsync(HttpMethod.Put, "/api/demo-requests/notification-preference", new { enabled = true });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        var tag = Guid.NewGuid().ToString("N")[..10];
        using var created = await PostAsync(Visitor(world), Valid(tag));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await using (var context = fixture.CreatePlatformContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE users SET \"IsManuallyDisabled\" = TRUE WHERE \"Id\" = {disabled.UserId.Value}");
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE users SET \"Role\" = 2 WHERE \"Id\" = {demoted.UserId.Value}");
        }
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var worker = scope.ServiceProvider.GetRequiredService<SecurityNotificationMailWorker>();

        while (await worker.ProcessDemoRequestsAsync(default) > 0) { }

        var recipients = mailer.Demo.Where(mail => mail.Notice.Company.EndsWith(tag)).Select(mail => mail.To).ToList();
        Assert.StartsWith("active-", Assert.Single(recipients));
    }

    [Fact]
    public void Notice_CannotBeForgedByControlCharactersInVisitorNameOrCompany()
    {
        var notice = new DemoRequestNotice("Ada\nEmail: ceo@victim.example", "Co\r\nTime (UTC): never", "ada@example.com", "Hello", new DateTimeOffset(2026, 12, 5, 10, 30, 0, TimeSpan.Zero));

        var body = AccountMailer.RenderDemoRequestNotice(notice, NotificationLanguage.English).Body;

        Assert.Equal(1, body.Split('\n').Count(line => line.StartsWith("Email: ")));
        Assert.Equal(1, body.Split('\n').Count(line => line.StartsWith("Time (UTC): ")));
        Assert.Contains("Name: Ada Email: ceo@victim.example", body);
    }

    [Fact]
    public void Notice_IsRenderedInTheRecipientLanguageWithTheTurkishDefault()
    {
        var notice = new DemoRequestNotice("Ada", "Co", "ada@example.com", "Hello", new DateTimeOffset(2026, 12, 5, 10, 30, 0, TimeSpan.Zero));

        var turkish = AccountMailer.RenderDemoRequestNotice(notice, NotificationLanguages.Default);
        var english = AccountMailer.RenderDemoRequestNotice(notice, NotificationLanguage.English);

        Assert.Equal("Yeni demo talebi", turkish.Subject);
        Assert.Contains("Şirket: Co", turkish.Body);
        Assert.Equal("New demo request", english.Subject);
        Assert.Contains("Company: Co", english.Body);
    }
}

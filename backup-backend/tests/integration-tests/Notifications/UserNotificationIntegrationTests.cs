using System.Net;
using System.Text.Json;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Infrastructure.Notifications;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests.Notifications;

public sealed class UserNotificationIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlFixture fixture = new();
    public Task InitializeAsync() => fixture.InitializeAsync();
    public Task DisposeAsync() => fixture.DisposeAsync();

    private static NotificationEvent Event(TenantId? tenant, string key) => new(Guid.NewGuid(), tenant, "security_event", NotificationPhase.Raised,
        NotificationSeverity.Critical, new NotificationSubject("account", null, "Security event"), null, key, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Fact]
    public async Task Rollback_removes_business_change_event_and_recipients()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync(false);
        var original = setup.Tenant.Name;
        await using (var context = fixture.CreatePlatformContext())
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            var tenant = await context.Tenants.SingleAsync(row => row.Id == setup.Tenant.Id);
            tenant.Rename("Rolled back");
            await UserNotificationWriter.RecordAsync(context, Event(tenant.Id, "rollback"), [], false, true, null, default);
            await context.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        await using var check = fixture.CreatePlatformContext();
        Assert.Equal(original, (await check.Tenants.SingleAsync(row => row.Id == setup.Tenant.Id)).Name);
        Assert.False(await check.NotificationEvents.AnyAsync(row => row.DedupKey == "rollback"));
        Assert.Empty(await check.UserNotifications.ToListAsync());
    }

    [Fact]
    public async Task Duplicate_events_are_unique_and_inbox_is_isolated_by_user_and_tenant()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var a = await world.CreateTenantAsync(false);
        var b = await world.CreateTenantAsync(false);
        var platformAccount = await world.SeedUserAsync(platformAdmin: true);
        var platform = await world.SignInAsync(platformAccount);
        for (var i = 0; i < 2; i++)
        {
            await using var context = fixture.CreatePlatformContext();
            await using var transaction = await context.Database.BeginTransactionAsync();
            await UserNotificationWriter.RecordAsync(context, Event(a.Tenant.Id, "once"), [a.Account.UserId], true, true, null, default);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await using (var check = fixture.CreatePlatformContext())
        {
            Assert.Single(await check.NotificationEvents.Where(row => row.DedupKey == "once").ToListAsync());
            Assert.Equal(2, await check.UserNotifications.CountAsync());
        }
        using var aResponse = await a.Admin.GetAsync("/api/notifications/in-app");
        using var bResponse = await b.Admin.GetAsync("/api/notifications/in-app");
        using var platformResponse = await platform.GetAsync("/api/notifications/in-app");
        Assert.Equal(HttpStatusCode.Unauthorized, (await world.Anonymous.GetAsync("/api/notifications/in-app")).StatusCode);
        var aItems = JsonDocument.Parse(await aResponse.Content.ReadAsStringAsync()).RootElement;
        var bItems = JsonDocument.Parse(await bResponse.Content.ReadAsStringAsync()).RootElement;
        var platformItems = JsonDocument.Parse(await platformResponse.Content.ReadAsStringAsync()).RootElement;
        var id = Assert.Single(aItems.EnumerateArray()).GetProperty("id").GetGuid();
        Assert.Empty(bItems.EnumerateArray());
        Assert.Single(platformItems.EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{id}/read")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{id}/read")).StatusCode);
        using var readResponse = await a.Admin.GetAsync("/api/notifications/in-app");
        var read = JsonDocument.Parse(await readResponse.Content.ReadAsStringAsync()).RootElement;
        Assert.NotEqual(JsonValueKind.Null, Assert.Single(read.EnumerateArray()).GetProperty("readAt").ValueKind);
        await using (var context = fixture.CreatePlatformContext())
            await context.TenantMemberships.Where(row => row.UserId == a.Account.UserId && row.TenantId == a.Tenant.Id).ExecuteDeleteAsync();
        using var afterRemoval = await a.Admin.GetAsync("/api/notifications/in-app");
        Assert.Empty(JsonDocument.Parse(await afterRemoval.Content.ReadAsStringAsync()).RootElement.EnumerateArray());
    }
    [Fact]
    public async Task Inbox_exposes_severity_phase_and_facts_and_recognize_trusts_the_sign_in()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var a = await world.CreateTenantAsync(false);
        var b = await world.CreateTenantAsync(false);
        var now = DateTimeOffset.UtcNow;
        var notificationEvent = new NotificationEvent(Guid.NewGuid(), null, NotificationEventTypes.SecuritySuspiciousLogin, NotificationPhase.Raised,
            NotificationSeverity.Warning, new NotificationSubject("user_security", a.Account.UserId.Value, "Account security"),
            new Dictionary<string, string> { ["sessionId"] = Guid.NewGuid().ToString("D"), ["ipAddress"] = "85.105.22.14", ["device"] = "Mozilla/5.0 Chrome" },
            "suspicious-detail-test", now, now);
        await using (var context = fixture.CreatePlatformContext())
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await UserNotificationWriter.RecordAsync(context, notificationEvent, [a.Account.UserId], false, false, null, default);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        using var inboxResponse = await a.Admin.GetAsync("/api/notifications/in-app");
        var item = Assert.Single(JsonDocument.Parse(await inboxResponse.Content.ReadAsStringAsync()).RootElement.EnumerateArray());
        Assert.Equal("warning", item.GetProperty("severity").GetString());
        Assert.Equal("raised", item.GetProperty("phase").GetString());
        var facts = item.GetProperty("facts");
        Assert.Equal("85.105.22.14", facts.GetProperty("ipAddress").GetString());
        Assert.Equal("Mozilla/5.0 Chrome", facts.GetProperty("device").GetString());
        var id = item.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{id}/recognize")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{id}/recognize")).StatusCode);
        var deviceHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("Mozilla/5.0 Chrome")));
        await using var check = fixture.CreatePlatformContext();
        Assert.Contains(await check.KnownSignIns.ToListAsync(), row => row.UserId == a.Account.UserId && row.DeviceHash == deviceHash && row.IpAddress == "85.105.22.14");
        Assert.NotNull(await check.UserNotifications.Where(row => row.Id == id).Select(row => row.ReadAt).SingleAsync());
    }

    [Fact]
    public async Task Decision_is_per_notification_persists_and_a_repeat_keeps_the_first_time()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var a = await world.CreateTenantAsync(false);
        var b = await world.CreateTenantAsync(false);
        await RecordSuspiciousSignInAsync(a.Account.UserId, "device-one", "85.105.22.14");
        await RecordSuspiciousSignInAsync(a.Account.UserId, "device-two", "85.105.22.15");
        var first = await InboxItemAsync(a.Admin, "85.105.22.14");
        var second = await InboxItemAsync(a.Admin, "85.105.22.15");
        Assert.Equal(JsonValueKind.Null, first.GetProperty("recognizedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("recognizedAt").ValueKind);

        var firstId = first.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await a.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{firstId}/read")).StatusCode);
        var afterRead = await InboxItemAsync(a.Admin, "85.105.22.14");
        Assert.NotEqual(JsonValueKind.Null, afterRead.GetProperty("readAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, afterRead.GetProperty("recognizedAt").ValueKind);

        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{firstId}/read")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{firstId}/recognize")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await a.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{firstId}/recognize")).StatusCode);
        var decided = await InboxItemAsync(a.Admin, "85.105.22.14");
        var decidedAt = decided.GetProperty("recognizedAt").GetString();
        Assert.NotNull(decidedAt);
        Assert.Equal(JsonValueKind.Null, (await InboxItemAsync(a.Admin, "85.105.22.15")).GetProperty("recognizedAt").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await a.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{firstId}/recognize")).StatusCode);
        Assert.Equal(decidedAt, (await InboxItemAsync(a.Admin, "85.105.22.14")).GetProperty("recognizedAt").GetString());
    }

    [Fact]
    public async Task Recognize_leaves_nothing_half_done_when_the_audit_entry_fails()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var a = await world.CreateTenantAsync(false);
        await RecordSuspiciousSignInAsync(a.Account.UserId, "device-audit", "85.105.22.16");
        var id = (await InboxItemAsync(a.Admin, "85.105.22.16")).GetProperty("id").GetGuid();
        await fixture.ExecuteAsync($$"""
            CREATE FUNCTION public.test_refuse_audit() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'audit refused'; END $$;
            CREATE TRIGGER test_refuse_audit BEFORE INSERT ON public."audit_events" FOR EACH ROW
                WHEN (NEW."ActorUserId" = '{{a.Account.UserId.Value}}') EXECUTE FUNCTION public.test_refuse_audit();
            """);
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => a.Admin.SendAsync(HttpMethod.Post, $"/api/notifications/in-app/{id}/recognize"));
        }
        finally
        {
            await fixture.ExecuteAsync("""
                DROP TRIGGER test_refuse_audit ON public."audit_events";
                DROP FUNCTION public.test_refuse_audit();
                """);
        }

        await using var check = fixture.CreatePlatformContext();
        var row = await check.UserNotifications.AsNoTracking().SingleAsync(item => item.Id == id);
        Assert.Null(row.RecognizedAt);
        Assert.Null(row.ReadAt);
        Assert.DoesNotContain(await check.KnownSignIns.ToListAsync(), item => item.UserId == a.Account.UserId && item.IpAddress == "85.105.22.16");
    }

    private async Task RecordSuspiciousSignInAsync(UserId userId, string device, string ip)
    {
        var now = DateTimeOffset.UtcNow;
        var notificationEvent = new NotificationEvent(Guid.NewGuid(), null, NotificationEventTypes.SecuritySuspiciousLogin, NotificationPhase.Raised,
            NotificationSeverity.Warning, new NotificationSubject("user_security", userId.Value, "Account security"),
            new Dictionary<string, string> { ["sessionId"] = Guid.NewGuid().ToString("D"), ["ipAddress"] = ip, ["device"] = device },
            $"suspicious-{Guid.NewGuid():N}", now, now);
        await using var context = fixture.CreatePlatformContext();
        await using var transaction = await context.Database.BeginTransactionAsync();
        await UserNotificationWriter.RecordAsync(context, notificationEvent, [userId], false, false, null, default);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static async Task<JsonElement> InboxItemAsync(BrowserSession session, string ipAddress)
    {
        using var response = await session.GetAsync("/api/notifications/in-app");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("facts").GetProperty("ipAddress").GetString() == ipAddress)
            .Clone();
    }


    [Fact]
    public async Task Tenant_engine_and_user_writer_share_the_outbox_lock()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync(false);
        var existing = Event(setup.Tenant.Id, "concurrent-outbox");
        var store = new PostgreSqlNotificationStore(fixture.Options, TimeProvider.System);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = store.InTenantSessionAsync(setup.Tenant.Id, async session =>
        {
            session.AddEvent(existing);
            entered.SetResult();
            await release.Task;
        }, default);
        await entered.Task;
        var writer = WriteAsync();
        try
        {
            await Task.Delay(200);
            Assert.False(writer.IsCompleted);
        }
        finally { release.SetResult(); }
        Assert.True(await engine);
        Assert.Equal(existing.Id, await writer);
        await using var check = fixture.CreatePlatformContext();
        Assert.Single(await check.NotificationEvents.Where(row => row.DedupKey == existing.DedupKey).ToListAsync());
        Assert.Single(await check.UserNotifications.Where(row => row.EventId == existing.Id).ToListAsync());

        async Task<Guid> WriteAsync()
        {
            await using var context = fixture.CreatePlatformContext();
            await using var transaction = await context.Database.BeginTransactionAsync();
            var id = await UserNotificationWriter.RecordAsync(context, Event(setup.Tenant.Id, existing.DedupKey),
                [setup.Account.UserId], false, false, null, default);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
            return id;
        }
    }

    [Fact]
    public async Task Concurrent_global_writers_create_one_event_and_recipient()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync(platformAdmin: true);
        var ids = await Task.WhenAll(WriteAsync(), WriteAsync());
        Assert.Equal(ids[0], ids[1]);
        await using var check = fixture.CreatePlatformContext();
        Assert.Single(await check.NotificationEvents.Where(row => row.DedupKey == "concurrent-global").ToListAsync());
        Assert.Single(await check.UserNotifications.Where(row => row.EventId == ids[0]).ToListAsync());

        async Task<Guid> WriteAsync()
        {
            await using var context = fixture.CreatePlatformContext();
            await using var transaction = await context.Database.BeginTransactionAsync();
            var id = await UserNotificationWriter.RecordAsync(context, Event(null, "concurrent-global"),
                [account.UserId], false, false, null, default);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
            return id;
        }
    }

    [Fact]
    public async Task Failed_email_does_not_remove_in_app_notification()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync(false);
        var notificationEvent = Event(setup.Tenant.Id, "email-failure");
        var deliveryId = Guid.NewGuid();
        await using var context = fixture.CreatePlatformContext();
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await UserNotificationWriter.RecordAsync(context, notificationEvent, [setup.Account.UserId], false, false, null, default);
            context.NotificationDeliveries.Add(new NotificationDelivery(deliveryId, setup.Tenant.Id, notificationEvent.Id, Guid.NewGuid(),
                NotificationChannelKind.Email, "email", "masked", DateTimeOffset.UtcNow));
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await context.NotificationDeliveries.Where(row => row.Id == deliveryId).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Status, NotificationDeliveryStatus.Failed)
            .SetProperty(row => row.NextAttemptAt, (DateTimeOffset?)null)
            .SetProperty(row => row.CompletedAt, DateTimeOffset.UtcNow));
        Assert.Single(await context.UserNotifications.Where(row => row.EventId == notificationEvent.Id).ToListAsync());
    }

    [Fact]
    public async Task Tenantless_event_can_target_a_single_user()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync(platformAdmin: true);
        await using var context = fixture.CreatePlatformContext();
        await using var transaction = await context.Database.BeginTransactionAsync();
        await UserNotificationWriter.RecordAsync(context, Event(null, "global"), [account.UserId], false, false, null, default);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();
        Assert.Single(await context.UserNotifications.ToListAsync());
    }
}

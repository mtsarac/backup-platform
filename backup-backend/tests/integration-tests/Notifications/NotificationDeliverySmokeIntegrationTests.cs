using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Backups;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Notifications;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.UnitTests.Notifications.Support;
using static BackupPlatform.IntegrationTests.BackupStoreHarness;

namespace BackupPlatform.IntegrationTests.Notifications;

public sealed class NotificationDeliverySmokeIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlFixture _database = new();
    private NotificationWorld _world = null!;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
        _world = new NotificationWorld(_database);
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    private BackupStoreHarness Kit => _world.Quota.Harness;
    private DateTimeOffset Now => _world.Clock.GetUtcNow();

    private static string Subject(string raw) => MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw))).Subject ?? "";

    private async Task<StoreAgent> OfflineAgentTenantAsync(TestSmtpServer smtp, TestHttpsServer hook)
    {
        var agent = await Kit.AddAgentAsync();
        await _world.AddEmailAsync(agent.TenantId, "ops@example.com");
        await _world.ConfigureSmtpAsync(smtp.Port);
        await _world.AddWebhookAsync(agent.TenantId, hook.Url(), authentication: "bearer", secret: "hook-token");
        await _world.EnableAsync(agent.TenantId);
        await _world.HeartbeatAsync(agent, Now);
        return agent;
    }

    private async Task SweepAfterAsync(TimeSpan wait)
    {
        _world.Clock.Advance(wait);
        await _world.Engine().SweepAsync(default);
    }
    [Fact]
    public async Task Measured_quota_refusal_reaches_the_customer_once()
    {
        await using var smtp = new TestSmtpServer();
        var quota = _world.Quota;
        var policy = await quota.CreatePolicyAsync(QuotaAccountingMode.LogicalArtifactBytes);
        var agent = await quota.AgentAsync(100, policy.Key);
        var job = await quota.JobAsync(agent, createdAt: Now);
        await _world.AddEmailAsync(agent.TenantId);
        await _world.ConfigureSmtpAsync(smtp.Port);
        await _world.EnableAsync(agent.TenantId);
        var at = Now.AddMinutes(1);
        var store = quota.RunStore();
        await AdmissionTestKit.StartAsync(store, job, "quota-notification", at);
        var claim = await AdmissionTestKit.ClaimStartedAsync(store, agent, at);
        Assert.True(claim.QuotaDecisionRequired);
        var decision = await store.DecideMeasuredSizeAsync(new BackupLeaseCommand(agent.TenantId, agent.AgentId, claim.Attempt.Id,
            claim.Attempt.LeaseToken!.Value, at), 101, default);
        Assert.False(decision.Allowed);
        _world.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, await _world.Engine().SweepAsync(default));
        Assert.Equal(0, await _world.Engine().SweepAsync(default));
        var notification = Assert.Single(await _world.EventsAsync(agent.TenantId));
        Assert.Equal(NotificationEventTypes.BackupFailed, notification.Type);
        Assert.Equal(BackupFailureCodes.QuotaExceeded, notification.Facts["code"]);
        Assert.Equal(1, await _world.DeliverAsync());
        Assert.Single(smtp.Messages);
        Assert.Contains("depolama kotası aşıldı", MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(smtp.Messages[0]))).TextBody);
    }


    [Fact]
    public async Task Each_tenant_gets_its_alerts_in_its_chosen_language_without_affecting_another()
    {
        await using var smtp = new TestSmtpServer();
        var english = await Kit.AddAgentAsync();
        var turkish = await Kit.AddAgentAsync();
        await _world.AddEmailAsync(english.TenantId, "english@example.com", "English");
        await _world.AddEmailAsync(turkish.TenantId, "turkish@example.com", "Turkish");
        await _world.ConfigureSmtpAsync(smtp.Port);
        await _world.EnableAsync(english.TenantId);
        await _world.EnableAsync(turkish.TenantId);
        Assert.True((await _world.Admin().UpdatePolicyAsync(english.TenantId, new PolicyCommand(true, true, "english"), _world.Actor, default)).Succeeded);

        foreach (var (tenant, name) in new[] { (english.TenantId, "english-job"), (turkish.TenantId, "turkish-job") })
        {
            await _world.Store().InTenantSessionAsync(tenant, async session =>
            {
                var at = Now.AddSeconds(1);
                await NotificationEngine.ApplyOccurrenceAsync(session, new NotificationObservation($"failed:{name}", NotificationEventTypes.BackupFailed, NotificationSeverity.Critical,
                    new NotificationSubject("backup_job", Guid.NewGuid(), name), at, new Dictionary<string, string> { ["code"] = "disk_full" }), _world.Options, at);
                await NotificationEngine.ApplyOccurrenceAsync(session, new NotificationObservation($"stale:{name}", NotificationEventTypes.BackupStale, NotificationSeverity.Warning,
                    new NotificationSubject("backup_job", Guid.NewGuid(), name), at, new Dictionary<string, string> { ["hours"] = "30" }), _world.Options, at);
                await NotificationEngine.ApplyOccurrenceAsync(session, new NotificationObservation($"quota:{name}", NotificationEventTypes.QuotaCritical, NotificationSeverity.Warning,
                    new NotificationSubject("tenant", tenant.Value, name), at, new Dictionary<string, string> { ["percent"] = "80", ["state"] = "warning" }), _world.Options, at);
            }, default);
            var channel = (await _world.Admin().ListChannelsAsync(tenant, default))!.Single();
            Assert.True((await _world.Admin().RequestTestAsync(tenant, channel.Id, _world.Actor, default)).Succeeded);
        }

        _world.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(8, await _world.DeliverAsync());
        var messages = smtp.Messages.Select(raw => MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw)))).ToList();
        var englishMessages = messages.Where(message => message.To.Mailboxes.Single().Address == "english@example.com").ToList();
        var turkishMessages = messages.Where(message => message.To.Mailboxes.Single().Address == "turkish@example.com").ToList();
        Assert.Equal(4, englishMessages.Count);
        Assert.Equal(4, turkishMessages.Count);
        Assert.All(englishMessages, message =>
        {
            Assert.DoesNotMatch("[ğüşıöçĞÜŞİÖÇ]", message.Subject + message.TextBody);
            Assert.Contains("Time (UTC):", message.TextBody);
            Assert.Contains("To stop receiving these emails, open:", message.TextBody);
        });
        Assert.All(turkishMessages, message =>
        {
            Assert.Contains("Önem derecesi:", message.TextBody);
            Assert.Contains("Bu e-postaları almayı bırakmak için şu bağlantıyı açın:", message.TextBody);
        });
        Assert.Contains(englishMessages, message => message.Subject!.Contains("Backup failed: english-job"));
        Assert.Contains(englishMessages, message => message.Subject!.Contains("No recent successful backup: english-job"));
        Assert.Contains(englishMessages, message => message.Subject!.Contains("Storage quota warning: 80% used"));
        Assert.Contains(englishMessages, message => message.Subject!.Contains("Test notification"));
        Assert.Contains(turkishMessages, message => message.Subject!.Contains("Yedekleme başarısız: turkish-job"));
        Assert.Contains(turkishMessages, message => message.Subject!.Contains("Yakın zamanda başarılı yedekleme yok: turkish-job"));
        Assert.Contains(turkishMessages, message => message.Subject!.Contains("Depolama kotası uyarı: %80 kullanıldı"));
        Assert.Contains(turkishMessages, message => message.Subject!.Contains("Test bildirimi"));
    }

    [Fact]
    public async Task An_offline_agent_reaches_the_inbox_and_the_endpoint_through_an_outage_a_restart_and_repeated_sweeps_and_its_return_is_announced()
    {
        await using var smtp = new TestSmtpServer();
        var calls = 0;
        await using var hook = new TestHttpsServer(_ => new TestResponse(Interlocked.Increment(ref calls) <= 2 ? 503 : 200));
        var agent = await OfflineAgentTenantAsync(smtp, hook);

        await SweepAfterAsync(TimeSpan.FromMinutes(20));
        await _world.Engine().SweepAsync(default);
        await _world.Engine().SweepAsync(default);
        Assert.Equal(2, await _world.DeliverAsync());

        Assert.Single(smtp.Messages);
        Assert.Contains("Yedekleme bilgisayarı çevrimdışı", Subject(smtp.Messages[0]));
        Assert.Single(hook.Requests);
        var pending = (await _world.DeliveriesAsync(agent.TenantId)).Single(delivery => delivery.ChannelKind == NotificationChannelKind.Webhook);
        Assert.Equal((NotificationDeliveryStatus.Pending, 1, "http_503"), (pending.Status, pending.AttemptCount, pending.ErrorCode));
        Assert.Equal(0, await _world.DeliverAsync());
        Assert.Single(hook.Requests);

        _world.Clock.Advance(TimeSpan.FromMinutes(2));
        await _world.DeliverAsync(_world.Processor(), "worker-after-restart");
        _world.Clock.Advance(TimeSpan.FromMinutes(5));
        await _world.DeliverAsync(_world.Processor(), "worker-after-restart");

        var done = (await _world.DeliveriesAsync(agent.TenantId)).Single(delivery => delivery.ChannelKind == NotificationChannelKind.Webhook);
        Assert.Equal((NotificationDeliveryStatus.Sent, 3, (string?)null), (done.Status, done.AttemptCount, done.ErrorCode));
        Assert.Equal(3, hook.Requests.Count);
        Assert.Single(hook.Requests.Select(request => request.Headers["idempotency-key"]).Distinct());
        Assert.All(hook.Requests, request => Assert.Equal("Bearer hook-token", request.Headers["authorization"]));
        Assert.DoesNotContain("hook-token", hook.Requests[2].BodyText);
        Assert.Single(smtp.Messages);

        await _world.HeartbeatAsync(agent, Now);
        await SweepAfterAsync(TimeSpan.FromMinutes(1));
        await _world.Engine().SweepAsync(default);
        await _world.DeliverAsync();

        Assert.Equal(2, smtp.Messages.Count);
        Assert.Contains("Yedekleme bilgisayarı yeniden çevrimiçi", Subject(smtp.Messages[1]));
        Assert.Equal("recovered", System.Text.Json.JsonDocument.Parse(hook.Requests[^1].Body).RootElement.GetProperty("phase").GetString());
        var history = await _world.Admin().ListDeliveriesAsync(agent.TenantId, null, null, null, new ListQuery(), default);
        Assert.Equal(4, history.TotalCount);
        Assert.All(history.Items, item => Assert.Equal("sent", item.Status));
    }

    [Fact]
    public async Task Crossing_80_90_and_100_percent_of_the_quota_reaches_the_inbox_and_the_endpoint_once_each_in_the_product_language()
    {
        await using var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer(_ => new TestResponse(200));
        var quota = _world.Quota;
        var agent = await quota.AgentAsync(limitBytes: 10 * QuotaWorld.Gb);
        await _world.AddEmailAsync(agent.TenantId, "ops@example.com");
        await _world.ConfigureSmtpAsync(smtp.Port);
        await _world.AddWebhookAsync(agent.TenantId, hook.Url());
        await _world.EnableAsync(agent.TenantId);
        var store = quota.RunStore();
        var central = new[] { new ReplicaSpec("central", "default") };

        foreach (var bytes in new long[] { 7_900_000_000, 100_000_000, 1_000_000_000, 1_000_000_000 })
        {
            await quota.PublishAsync(store, agent, await quota.JobAsync(agent, createdAt: Now), bytes, central, Now);
            await _world.Engine().SweepAsync(default);
            await _world.Engine().SweepAsync(default);
            await _world.DeliverAsync();
        }

        Assert.Equal(3, smtp.Messages.Count);
        Assert.Equal(["Depolama kotası uyarı: %80 kullanıldı", "Depolama kotası kritik: %90 kullanıldı", "Depolama kotası aşıldı: %100 kullanıldı"],
            smtp.Messages.Select(raw => Subject(raw).Replace("[Backup Platform] ", "")).ToArray());
        Assert.Equal(3, hook.Requests.Count);
        Assert.Equal(["warning", "critical", "exceeded"], hook.Requests.Select(request => System.Text.Json.JsonDocument.Parse(request.Body).RootElement.GetProperty("facts").GetProperty("state").GetString()!).ToArray());
        Assert.All(await _world.DeliveriesAsync(agent.TenantId), delivery => Assert.Equal(NotificationDeliveryStatus.Sent, delivery.Status));
    }

    [Fact]
    public async Task Changed_quota_thresholds_decide_the_mail_and_reserved_space_counts()
    {
        await using var smtp = new TestSmtpServer();
        var quota = _world.Quota;
        var policyKey = await AdmissionTestKit.CreatePolicyAsync(quota, QuotaAccountingMode.LogicalArtifactBytes, warning: 50, critical: 70);
        var agent = await quota.AgentAsync(limitBytes: 10 * QuotaWorld.Gb, policyKey: policyKey);
        await _world.AddEmailAsync(agent.TenantId, "ops@example.com");
        await _world.ConfigureSmtpAsync(smtp.Port);
        await _world.EnableAsync(agent.TenantId);
        await quota.Usage().GetQuotaStatusAsync(agent.TenantId, Now, default);

        foreach (var (used, reserved) in new[] { (4 * QuotaWorld.Gb, QuotaWorld.Gb / 2), (4 * QuotaWorld.Gb, 1 * QuotaWorld.Gb), (6 * QuotaWorld.Gb, 1 * QuotaWorld.Gb) })
        {
            await quota.CorruptUsageAsync(agent.TenantId, used, reserved);
            await _world.Engine().SweepAsync(default);
            await _world.DeliverAsync();
        }

        Assert.Equal(["Depolama kotası uyarı: %50 kullanıldı", "Depolama kotası kritik: %70 kullanıldı"],
            smtp.Messages.Select(raw => Subject(raw).Replace("[Backup Platform] ", "")).ToArray());
    }

    [Fact]
    public async Task Providers_that_are_down_end_as_failed_history_after_a_bounded_number_of_attempts_and_never_disturb_a_backup()
    {
        var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer(_ => new TestResponse(500));
        var agent = await OfflineAgentTenantAsync(smtp, hook);
        await smtp.DisposeAsync();
        await SweepAfterAsync(TimeSpan.FromMinutes(20));

        var job = await Kit.AddJobAsync(agent);
        var store = Kit.Store();
        await Kit.StartRunAsync(store, job, "while-notifications-fail", Now);
        var claim = await ClaimAsync(store, agent, Now);
        await StartAttemptAsync(store, claim!, Now);
        await CompleteAsync(store, claim!, Success(Now), Now);

        for (var pass = 0; pass < 12; pass++)
        {
            await _world.DeliverAsync();
            await _world.DeliverAsync();
            _world.Clock.Advance(TimeSpan.FromMinutes(10));
        }

        Assert.Equal(_world.Options.MaxAttempts, hook.Requests.Count);
        var deliveries = await _world.DeliveriesAsync(agent.TenantId);
        Assert.All(deliveries, delivery => Assert.Equal((NotificationDeliveryStatus.Failed, _world.Options.MaxAttempts), (delivery.Status, delivery.AttemptCount)));
        Assert.Equal(["connect_failed", "http_500"], deliveries.Select(delivery => delivery.ErrorCode!).Order(StringComparer.Ordinal));
        await using var context = _database.CreatePlatformContext();
        Assert.Equal(BackupStatus.Succeeded, (await context.BackupRuns.SingleAsync(run => run.JobId == job.Id)).Status);
    }

    [Fact]
    public async Task A_crashed_workers_claim_is_taken_over_and_the_message_is_sent_once()
    {
        await using var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer();
        var agent = await OfflineAgentTenantAsync(smtp, hook);
        await SweepAfterAsync(TimeSpan.FromMinutes(20));
        var crashed = await _world.Store().ClaimDueAsync("crashed-worker", Now, 10, _world.Options.LeaseDuration, _world.Options.MaxAttempts, default);
        Assert.Equal(2, crashed.Count);

        Assert.Equal(0, await _world.DeliverAsync(owner: "healthy-worker"));
        _world.Clock.Advance(_world.Options.LeaseDuration + TimeSpan.FromSeconds(1));
        Assert.Equal(2, await _world.DeliverAsync(owner: "healthy-worker"));

        Assert.Single(smtp.Messages);
        Assert.Single(hook.Requests);
        Assert.All(await _world.DeliveriesAsync(agent.TenantId), delivery => Assert.Equal((NotificationDeliveryStatus.Sent, 2), (delivery.Status, delivery.AttemptCount)));
    }

    [Fact]
    public async Task A_burst_is_capped_per_tenant_and_the_held_back_notifications_are_visible_in_the_history()
    {
        await using var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer();
        const int overflow = 3;
        var agents = NotificationPolicy.DefaultMaxNotificationsPerHour + overflow;
        var first = await OfflineAgentTenantAsync(smtp, hook);
        for (var i = 1; i < agents; i++)
        {
            var extra = new StoreAgent(first.TenantId, await Kit.AddAgentToAsync(first.TenantId));
            await _world.HeartbeatAsync(extra, Now);
        }
        await SweepAfterAsync(TimeSpan.FromMinutes(20));

        await _world.DeliverAsync();

        Assert.Equal(NotificationPolicy.DefaultMaxNotificationsPerHour, smtp.Messages.Count);
        Assert.Equal(NotificationPolicy.DefaultMaxNotificationsPerHour, hook.Requests.Count);
        var deliveries = await _world.DeliveriesAsync(first.TenantId);
        Assert.Equal(agents * 2, deliveries.Count);
        Assert.Equal(overflow * 2, deliveries.Count(delivery => delivery is { Status: NotificationDeliveryStatus.Suppressed, ErrorCode: NotificationDeliveryCodes.BurstLimited }));
    }

    [Fact]
    public async Task Switching_the_policy_off_before_sending_cancels_what_is_still_waiting()
    {
        await using var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer();
        var agent = await OfflineAgentTenantAsync(smtp, hook);
        await SweepAfterAsync(TimeSpan.FromMinutes(20));

        await _world.Admin().UpdatePolicyAsync(agent.TenantId, new PolicyCommand(false, true), _world.Actor, default);
        await _world.DeliverAsync();

        Assert.Empty(smtp.Messages);
        Assert.Empty(hook.Requests);
        Assert.All(await _world.DeliveriesAsync(agent.TenantId), delivery => Assert.Equal((NotificationDeliveryStatus.Cancelled, NotificationDeliveryCodes.PolicyDisabled), (delivery.Status, delivery.ErrorCode)));
    }

    [Fact]
    public async Task One_tenants_events_never_reach_another_tenants_endpoint()
    {
        await using var smtp = new TestSmtpServer();
        await using var hookA = new TestHttpsServer();
        await using var hookB = new TestHttpsServer();
        var a = await OfflineAgentTenantAsync(smtp, hookA);
        var b = await Kit.AddAgentAsync();
        await _world.AddWebhookAsync(b.TenantId, hookB.Url());
        await _world.EnableAsync(b.TenantId);
        await _world.HeartbeatAsync(b, Now);
        _world.Clock.Advance(TimeSpan.FromMinutes(10));
        await _world.HeartbeatAsync(b, Now);
        await SweepAfterAsync(TimeSpan.FromMinutes(10));
        await _world.DeliverAsync();

        Assert.Single(hookA.Requests);
        Assert.Empty(hookB.Requests);
        Assert.Empty(await _world.DeliveriesAsync(b.TenantId));
        Assert.Equal(a.TenantId.Value, System.Text.Json.JsonDocument.Parse(hookA.Requests[0].Body).RootElement.GetProperty("tenantId").GetGuid());
    }
}

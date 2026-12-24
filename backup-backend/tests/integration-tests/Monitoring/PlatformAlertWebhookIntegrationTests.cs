using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Api.Monitoring;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.Notifications;
using BackupPlatform.UnitTests.Notifications.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.IntegrationTests.Monitoring;

public sealed class PlatformAlertWebhookIntegrationTests
{
    private static async Task WithWorldAsync(Func<PlatformAlertWorld, Task> test)
    {
        var database = new PostgreSqlFixture();
        await database.InitializeAsync();
        try { await test(new PlatformAlertWorld(database)); }
        finally { await database.DisposeAsync(); }
    }

    [Fact]
    public async Task A_critical_area_sends_one_email_and_one_webhook_and_repeated_sweeps_send_nothing()
    {
        await using var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.ConfigureWebhookAsync(hook.Url());
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            var service = world.Service(source);

            Assert.Equal(2, await service.SweepAsync(default));
            Assert.Equal(2, await world.Processor(hook.Port).ProcessAsync("owner-1", default));
            Assert.Single(smtp.Messages);
            Assert.Single(hook.Requests);
            Assert.All(await world.DeliveriesAsync(), delivery => Assert.Equal(NotificationDeliveryStatus.Sent, delivery.Status));

            Assert.Equal(0, await service.SweepAsync(default));
            Assert.Equal(0, await world.Processor(hook.Port).ProcessAsync("owner-2", default));
            Assert.Single(smtp.Messages);
            Assert.Single(hook.Requests);
        });
    }

    [Fact]
    public async Task A_failing_webhook_is_retried_without_resending_the_successful_email()
    {
        await using var smtp = new TestSmtpServer();
        var calls = 0;
        await using var hook = new TestHttpsServer(_ => new TestResponse(Interlocked.Increment(ref calls) == 1 ? 503 : 200));
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.ConfigureWebhookAsync(hook.Url());
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            await world.Service(source).SweepAsync(default);
            Assert.Equal(2, (await world.DeliveriesAsync()).Count);

            Assert.Equal(2, await world.Processor(hook.Port).ProcessAsync("owner-1", default));
            Assert.Single(smtp.Messages);
            var first = await world.DeliveriesAsync();
            Assert.Equal(NotificationDeliveryStatus.Sent, Assert.Single(first, delivery => delivery.Transport == PlatformAlertDelivery.EmailTransport).Status);
            Assert.Equal(NotificationDeliveryStatus.Pending, Assert.Single(first, delivery => delivery.Transport == PlatformAlertDelivery.WebhookTransport).Status);

            await world.MakePendingDeliveriesDueAsync();
            Assert.Equal(1, await world.Processor(hook.Port).ProcessAsync("owner-2", default));

            Assert.Single(smtp.Messages);
            Assert.Equal(2, hook.Requests.Count);
            Assert.All(await world.DeliveriesAsync(), delivery => Assert.Equal(NotificationDeliveryStatus.Sent, delivery.Status));
        });
    }

    [Fact]
    public async Task The_hourly_cap_applies_to_each_transport_separately()
    {
        await using var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer();
        await WithWorldAsync(async world =>
        {
            world.Monitoring.AlertHourlyCap = 1;
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.ConfigureWebhookAsync(hook.Url());
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(areas:
                [
                    PlatformAlertWorld.Area(StorageCapacityStatus.Critical),
                    PlatformAlertWorld.Area(StorageCapacityStatus.Critical)
                ])
            };

            await world.Service(source).SweepAsync(default);

            var deliveries = await world.DeliveriesAsync();
            foreach (var transport in new[] { PlatformAlertDelivery.EmailTransport, PlatformAlertDelivery.WebhookTransport })
            {
                Assert.Single(deliveries, delivery => delivery.Transport == transport && delivery.Status == NotificationDeliveryStatus.Pending);
                Assert.Equal("hourly_cap", Assert.Single(deliveries, delivery => delivery.Transport == transport && delivery.Status == NotificationDeliveryStatus.Suppressed).ErrorCode);
            }
            Assert.Equal(2, (await world.ConditionsAsync()).Sum(condition => condition.SuppressedCount));
        });
    }

    [Fact]
    public async Task A_webhook_receiver_verifies_the_signature_by_its_own_calculation_and_the_envelope_has_no_tenant()
    {
        const string secret = "signing-key";
        var verified = new List<bool>();
        await using var hook = new TestHttpsServer(request =>
        {
            var expected = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
                Encoding.UTF8.GetBytes(request.Headers["x-backup-timestamp"] + ".").Concat(request.Body).ToArray()));
            var valid = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(request.Headers["x-backup-signature"]));
            verified.Add(valid);
            return new TestResponse(valid ? 200 : 401);
        });
        await WithWorldAsync(async world =>
        {
            await world.ConfigureWebhookAsync(hook.Url("/hook/secret-path"), WebhookAuthentication.Hmac, secret);
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            await world.Service(source).SweepAsync(default);

            Assert.Equal(1, await world.Processor(hook.Port).ProcessAsync("owner-1", default));

            Assert.Equal([true], verified);
            var request = Assert.Single(hook.Requests);
            using var json = JsonDocument.Parse(request.Body);
            var root = json.RootElement;
            Assert.Equal(JsonValueKind.Null, root.GetProperty("tenantId").ValueKind);
            Assert.Equal("storage_area_capacity", root.GetProperty("type").GetString());
            Assert.Equal("raised", root.GetProperty("phase").GetString());
            Assert.Equal("critical", root.GetProperty("severity").GetString());
            Assert.Equal("storage_area", root.GetProperty("subject").GetProperty("kind").GetString());
            Assert.StartsWith("Depolama alanı neredeyse dolu: area-", root.GetProperty("title").GetString());
            Assert.False(string.IsNullOrEmpty(root.GetProperty("body").GetString()));
            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal(NotificationDeliveryStatus.Sent, delivery.Status);
            Assert.StartsWith(NotificationTargets.Display(NotificationChannelKind.Webhook, hook.Url("/hook/secret-path")), delivery.Recipient);
            Assert.Matches("#[0-9a-f]{8}$", delivery.Recipient);
            Assert.DoesNotContain("/hook/secret-path", delivery.Recipient + delivery.Title + delivery.Body);
            Assert.DoesNotContain(secret, delivery.Recipient + delivery.Title + delivery.Body + delivery.ErrorCode);
        });
    }

    [Fact]
    public async Task A_receiver_error_body_is_never_stored_on_the_delivery()
    {
        await using var hook = new TestHttpsServer(_ => new TestResponse(500, Body: "receiver detail SECRET-BODY"));
        await WithWorldAsync(async world =>
        {
            await world.ConfigureWebhookAsync(hook.Url());
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            await world.Service(source).SweepAsync(default);

            await world.Processor(hook.Port).ProcessAsync("owner-1", default);

            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal((NotificationDeliveryStatus.Pending, "http_500"), (delivery.Status, delivery.ErrorCode));
            var stored = string.Join("|", delivery.Recipient, delivery.Title, delivery.Body, delivery.ErrorCode);
            Assert.DoesNotContain("SECRET-BODY", stored);
        });
    }

    [Fact]
    public async Task A_redirect_to_an_internal_address_is_never_followed()
    {
        await using var target = new TestHttpsServer();
        await using var hook = new TestHttpsServer(_ => new TestResponse(302, new Dictionary<string, string> { ["Location"] = target.Url() }));
        await WithWorldAsync(async world =>
        {
            await world.ConfigureWebhookAsync(hook.Url());
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            await world.Service(source).SweepAsync(default);

            await world.Processor(hook.Port).ProcessAsync("owner-1", default);

            Assert.Empty(target.Requests);
            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal((NotificationDeliveryStatus.Failed, "redirect_not_followed"), (delivery.Status, delivery.ErrorCode));
        });
    }

    [Fact]
    public async Task A_transport_switched_off_cancels_its_waiting_rows()
    {
        await using var hook = new TestHttpsServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureWebhookAsync(hook.Url());
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            var service = world.Service(source);
            await service.SweepAsync(default);

            await world.SetWebhookEnabledAsync(false);
            await service.SweepAsync(default);

            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal((NotificationDeliveryStatus.Cancelled, "transport_disabled"), (delivery.Status, delivery.ErrorCode));
        });
    }

    [Fact]
    public async Task A_transport_switched_on_later_receives_the_next_reminder()
    {
        await using var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            var service = world.Service(source);
            await service.SweepAsync(default);
            Assert.DoesNotContain(await world.DeliveriesAsync(), delivery => delivery.Transport == PlatformAlertDelivery.WebhookTransport);

            await world.ConfigureWebhookAsync(hook.Url());
            world.Clock.Advance(TimeSpan.FromHours(24));
            await service.SweepAsync(default);

            Assert.Contains(await world.DeliveriesAsync(), delivery => delivery.Transport == PlatformAlertDelivery.WebhookTransport
                && delivery.Status == NotificationDeliveryStatus.Pending);
        });
    }

    [Fact]
    public async Task The_recovery_goes_only_to_the_transports_that_received_the_opening()
    {
        await using var smtp = new TestSmtpServer();
        await using var hook = new TestHttpsServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var areaId = Guid.NewGuid();
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical, areaId)) };
            var service = world.Service(source);
            await service.SweepAsync(default);
            await world.Processor().ProcessAsync("owner-1", default);

            await world.ConfigureWebhookAsync(hook.Url());
            source.Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Available, areaId));
            await service.SweepAsync(default);

            var deliveries = await world.DeliveriesAsync();
            Assert.Equal(2, deliveries.Count);
            Assert.All(deliveries, delivery => Assert.Equal(PlatformAlertDelivery.EmailTransport, delivery.Transport));
            Assert.Contains(deliveries, delivery => delivery.Title.Contains("sona erdi", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task An_undelivered_opening_is_cancelled_and_sends_no_recovery()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var areaId = Guid.NewGuid();
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical, areaId)) };
            var service = world.Service(source);
            await service.SweepAsync(default);

            source.Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Available, areaId));
            await service.SweepAsync(default);

            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal((NotificationDeliveryStatus.Cancelled, "condition_recovered"), (delivery.Status, delivery.ErrorCode));
            Assert.NotEqual(NotificationSeverity.Info, delivery.Severity);
        });
    }

    [Fact]
    public async Task A_higher_silent_count_sends_at_most_hourly_and_a_lower_count_sends_none()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(silentAgents: 1) };
            var service = world.Service(source);

            await service.SweepAsync(default);
            await world.Processor().ProcessAsync("owner-1", default);
            Assert.Single(await world.DeliveriesAsync());

            source.Document = PlatformAlertWorld.Snapshot(silentAgents: 2);
            world.Clock.Advance(TimeSpan.FromMinutes(30));
            await service.SweepAsync(default);
            Assert.Single(await world.DeliveriesAsync());

            source.Document = PlatformAlertWorld.Snapshot(silentAgents: 3);
            world.Clock.Advance(TimeSpan.FromMinutes(31));
            await service.SweepAsync(default);
            Assert.Equal(2, (await world.DeliveriesAsync()).Count);

            source.Document = PlatformAlertWorld.Snapshot(silentAgents: 1);
            world.Clock.Advance(TimeSpan.FromHours(3));
            await service.SweepAsync(default);
            Assert.Equal(2, (await world.DeliveriesAsync()).Count);

            source.Document = PlatformAlertWorld.Snapshot();
            await service.SweepAsync(default);
            Assert.Equal(3, (await world.DeliveriesAsync()).Count);
        });
    }

    [Fact]
    public async Task A_certificate_warning_is_sent_once_without_a_reminder_then_escalates_and_recovers()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(certificates:
                    [PlatformAlertWorld.Certificate(CertificateStates.Expiring, world.Clock.GetUtcNow().AddDays(3), 3, CertificateSources.AgentMtls, 7, 1)])
            };
            var service = world.Service(source);

            await service.SweepAsync(default);
            await world.Processor().ProcessAsync("owner-1", default);
            Assert.Single(await world.DeliveriesAsync());

            world.Clock.Advance(TimeSpan.FromHours(48));
            await service.SweepAsync(default);
            Assert.Single(await world.DeliveriesAsync());

            source.Document = PlatformAlertWorld.Snapshot(certificates:
                [PlatformAlertWorld.Certificate(CertificateStates.Expired, world.Clock.GetUtcNow().AddDays(-1), -1, CertificateSources.AgentMtls, 7, 1)]);
            await service.SweepAsync(default);
            await world.Processor().ProcessAsync("owner-2", default);
            Assert.Equal(2, (await world.DeliveriesAsync()).Count);

            world.Clock.Advance(TimeSpan.FromHours(24));
            await service.SweepAsync(default);
            await world.Processor().ProcessAsync("owner-3", default);
            Assert.Equal(3, (await world.DeliveriesAsync()).Count);

            source.Document = PlatformAlertWorld.Snapshot(certificates:
                [PlatformAlertWorld.Certificate(CertificateStates.Valid, world.Clock.GetUtcNow().AddDays(30), 30, CertificateSources.AgentMtls, 7)]);
            await service.SweepAsync(default);
            Assert.Equal(4, (await world.DeliveriesAsync()).Count);
        });
    }

    [Fact]
    public async Task A_changed_webhook_address_needs_the_secret_again()
    {
        await WithWorldAsync(async world =>
        {
            var service = new NotificationTransportService(new PostgreSqlNotificationStore(world.Database.Options, world.Clock),
                world.Secrets, world.Notifications, world.Clock, NullLogger<NotificationTransportService>.Instance);
            var actor = new NotificationActor(UserId.System, AuditActorKind.PlatformAdmin);
            await service.UpdateAsync(NotificationTransports.Webhook,
                new TransportCommand(false, new Dictionary<string, string?> { ["endpoint"] = "https://hooks.example.com/one", ["authentication"] = "hmac" }), actor, default);
            await service.SetSecretAsync(NotificationTransports.Webhook, "old-secret", actor, default);
            await service.UpdateAsync(NotificationTransports.Webhook,
                new TransportCommand(true, new Dictionary<string, string?> { ["endpoint"] = "https://hooks.example.com/one", ["authentication"] = "hmac" }), actor, default);
            Assert.True((await world.WebhookSettingsAsync())!.HasSecret);

            await service.UpdateAsync(NotificationTransports.Webhook,
                new TransportCommand(true, new Dictionary<string, string?> { ["endpoint"] = "https://other.example.com/two", ["authentication"] = "hmac" }), actor, default);

            var after = await world.WebhookSettingsAsync();
            Assert.False(after!.HasSecret);
            Assert.False(after.Enabled);
            Assert.DoesNotContain("old-secret", world.Secrets.Values);
        });
    }

    [Fact]
    public async Task A_hanging_webhook_receiver_does_not_delay_the_next_round_of_email()
    {
        await using var smtp = new TestSmtpServer();
        var emails = 0;
        using var twoEmails = new ManualResetEventSlim();
        smtp.MessageReceived += () => { if (Interlocked.Increment(ref emails) >= 2) twoEmails.Set(); };
        using var webhookEntered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        await using var hook = new TestHttpsServer(_ =>
        {
            webhookEntered.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return new TestResponse(200);
        });
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            world.Monitoring.AlertsEnabled = true;
            await world.ConfigureWebhookAsync(hook.Url());
            await world.AddPlatformAdminAsync("ops@example.com");
            var first = PlatformAlertWorld.Area(StorageCapacityStatus.Critical);
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: first) };
            var service = world.Service(source);
            await service.SweepAsync(default);

            var (emailWorker, webhookWorker, provider) = world.DeliveryWorkers(hook.Port);
            await using var _ = provider;
            try
            {
                await webhookWorker.StartAsync(default);
                if (!webhookEntered.Wait(TimeSpan.FromSeconds(10)))
                    Assert.Fail(string.Join(",", (await world.DeliveriesAsync()).Select(delivery => $"{delivery.Transport}:{delivery.Status}:{delivery.ErrorCode}:{delivery.AttemptCount}")));

                source.Document = PlatformAlertWorld.Snapshot(areas: [first, PlatformAlertWorld.Area(StorageCapacityStatus.Critical)]);
                await service.SweepAsync(default);
                await emailWorker.StartAsync(default);

                Assert.True(twoEmails.Wait(TimeSpan.FromSeconds(20)));
            }
            finally
            {
                release.Set();
                await webhookWorker.StopAsync(default);
                await emailWorker.StopAsync(default);
            }
        });
    }

    [Fact]
    public async Task A_sweep_skips_while_another_one_holds_the_lock_and_reads_nothing()
    {
        await WithWorldAsync(async world =>
        {
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot() };
            var refused = await world.Store().InSessionAsync(async _ => await world.Service(source).SweepAsync(default), default);

            Assert.Null(refused);
            Assert.Equal(0, source.Collects);

            await world.Service(source).SweepAsync(default);
            Assert.Equal(1, source.Collects);
        });
    }

    [Fact]
    public async Task A_path_change_or_a_cleared_endpoint_detaches_the_secret()
    {
        await WithWorldAsync(async world =>
        {
            var transport = world.TransportService();
            var actor = new NotificationActor(UserId.System, AuditActorKind.PlatformAdmin);
            await transport.UpdateAsync(NotificationTransports.Webhook,
                new TransportCommand(false, new Dictionary<string, string?> { ["endpoint"] = "https://hooks.example.com/one", ["authentication"] = "hmac" }), actor, default);
            await transport.SetSecretAsync(NotificationTransports.Webhook, "path-secret", actor, default);

            await transport.UpdateAsync(NotificationTransports.Webhook,
                new TransportCommand(false, new Dictionary<string, string?> { ["endpoint"] = "https://hooks.example.com/two", ["authentication"] = "hmac" }), actor, default);
            Assert.False((await world.WebhookSettingsAsync())!.HasSecret);

            await transport.SetSecretAsync(NotificationTransports.Webhook, "cleared-secret", actor, default);
            await transport.UpdateAsync(NotificationTransports.Webhook,
                new TransportCommand(false, new Dictionary<string, string?> { ["authentication"] = "hmac" }), actor, default);
            var cleared = await world.WebhookSettingsAsync();
            Assert.False(cleared!.HasSecret);
            Assert.False(cleared.Configuration.ContainsKey("endpoint"));
            await Assert.ThrowsAsync<InvalidNotificationException>(() => transport.SetSecretAsync(NotificationTransports.Webhook, "orphan", actor, default));
        });
    }

    [Fact]
    public async Task Disabling_a_transport_cancels_its_waiting_rows_before_it_is_enabled_again()
    {
        await WithWorldAsync(async world =>
        {
            await world.ConfigureWebhookAsync("https://hooks.example.com/hook");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            await world.Service(source).SweepAsync(default);

            var transport = world.TransportService();
            var actor = new NotificationActor(UserId.System, AuditActorKind.PlatformAdmin);
            var values = new Dictionary<string, string?> { ["endpoint"] = "https://hooks.example.com/hook", ["authentication"] = "none" };
            await transport.UpdateAsync(NotificationTransports.Webhook, new TransportCommand(false, values), actor, default);
            await transport.UpdateAsync(NotificationTransports.Webhook, new TransportCommand(true, values), actor, default);

            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal((NotificationDeliveryStatus.Cancelled, "transport_disabled"), (delivery.Status, delivery.ErrorCode));
        });
    }

    [Fact]
    public async Task An_unreadable_issuer_neither_opens_nor_closes()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(certificates:
                    [PlatformAlertWorld.Certificate(CertificateStates.Expired, world.Clock.GetUtcNow().AddDays(-1), -1, CertificateSources.Issuer, 30)])
            };
            var service = world.Service(source);
            await service.SweepAsync(default);
            Assert.Equal(PlatformAlertState.Active, Assert.Single(await world.ConditionsAsync()).State);

            source.Document = PlatformAlertWorld.Snapshot(certificates: [PlatformAlertWorld.Certificate(CertificateStates.Unknown, source: CertificateSources.Issuer)]);
            await service.SweepAsync(default);
            Assert.Equal(PlatformAlertState.Active, Assert.Single(await world.ConditionsAsync()).State);

            source.Document = PlatformAlertWorld.Snapshot(certificates:
                [PlatformAlertWorld.Certificate(CertificateStates.Valid, world.Clock.GetUtcNow().AddDays(60), 60, CertificateSources.Issuer, 30)]);
            await service.SweepAsync(default);
            Assert.Equal(PlatformAlertState.Resolved, Assert.Single(await world.ConditionsAsync()).State);
        });
    }

    [Fact]
    public async Task Pruning_keeps_waiting_rows_and_the_opening_of_an_active_condition()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var areaId = Guid.NewGuid();
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical, areaId)) };
            var service = world.Service(source);
            await service.SweepAsync(default);
            await world.Processor().ProcessAsync("owner-1", default);
            var now = await world.DatabaseNowAsync();

            Assert.Equal(0, await service.PruneAsync(now.AddDays(40), default));
            Assert.Single(await world.DeliveriesAsync());


            source.Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Available, areaId));
            await service.SweepAsync(default);
            await world.Processor().ProcessAsync("owner-2", default);

            await using (var context = world.Database.CreatePlatformContext())
            {
                context.PlatformAlertDeliveries.Add(new PlatformAlertDelivery(Guid.NewGuid(), "orphan:key", "orphan:key#1.1", "ops@example.com",
                    PlatformAlertDelivery.EmailTransport, "Orphan", "Body", NotificationSeverity.Info, now));
                await context.SaveChangesAsync();
            }
            Assert.True(await service.PruneAsync(now.AddDays(40), default) >= 3);
            var remaining = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal("orphan:key", remaining.ConditionKey);
        });
    }

    [Fact]
    public async Task A_test_delivery_does_not_count_towards_the_alert_cap()
    {
        await WithWorldAsync(async world =>
        {
            var now = await world.DatabaseNowAsync();
            await using (var context = world.Database.CreatePlatformContext())
            {
                context.PlatformAlertDeliveries.Add(new PlatformAlertDelivery(Guid.NewGuid(), "transport:webhook:test", $"test#{Guid.NewGuid():N}",
                    "https://hooks.example.com/…", PlatformAlertDelivery.WebhookTransport, "Test", "Test", NotificationSeverity.Info, now));
                await context.SaveChangesAsync();
            }

            var counted = await world.Store().InSessionAsync(
                session => session.CountDeliveriesSinceAsync(PlatformAlertDelivery.WebhookTransport, now.AddHours(-1)), default);

            Assert.Equal(0, counted);
        });
    }

    [Fact]
    public async Task A_recovery_is_not_sent_to_a_webhook_address_that_never_got_the_opening()
    {
        await using var hook = new TestHttpsServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureWebhookAsync(hook.Url("/hook/a"));
            var areaId = Guid.NewGuid();
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical, areaId)) };
            var service = world.Service(source);
            await service.SweepAsync(default);
            await world.Processor(hook.Port).ProcessAsync("owner-1", default);

            await world.SetWebhookEndpointAsync(hook.Url("/hook/b"));
            source.Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Available, areaId));
            await service.SweepAsync(default);
            await world.Processor(hook.Port).ProcessAsync("owner-2", default);

            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.NotEqual(NotificationSeverity.Info, delivery.Severity);
        });
    }

    [Fact]
    public async Task An_opening_that_is_sending_when_the_condition_clears_is_cancelled_at_the_end_of_the_attempt()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        await using var hook = new TestHttpsServer(_ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(20));
            return new TestResponse(503);
        });
        await WithWorldAsync(async world =>
        {
            await world.ConfigureWebhookAsync(hook.Url());
            var areaId = Guid.NewGuid();
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical, areaId)) };
            var service = world.Service(source);
            await service.SweepAsync(default);

            var processing = world.Processor(hook.Port).ProcessAsync("owner-1", default);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(20)));
            source.Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Available, areaId));
            await service.SweepAsync(default);
            release.Set();
            await processing;

            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal((NotificationDeliveryStatus.Cancelled, "condition_recovered"), (delivery.Status, delivery.ErrorCode));
        });
    }

    [Fact]
    public async Task A_long_certificate_subject_does_not_stop_the_sweep()
    {
        await WithWorldAsync(async world =>
        {
            var subject = new string('a', 240) + ".example";
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(certificates:
                    [PlatformAlertWorld.Certificate(CertificateStates.Expired, world.Clock.GetUtcNow().AddDays(-1), -1, CertificateSources.Issuer, 30,
                        subject: subject)])
            };

            await world.Service(source).SweepAsync(default);

            var condition = Assert.Single(await world.ConditionsAsync());
            Assert.True(condition.SubjectName.Length <= PlatformAlertCondition.MaximumSubjectLength);
        });
    }
}

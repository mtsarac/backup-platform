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

            Assert.Equal(2, await world.Processor(hook.Port).ProcessAsync("owner-1", default));
            Assert.Single(smtp.Messages);
            var first = await world.DeliveriesAsync();
            Assert.Equal(NotificationDeliveryStatus.Sent, Assert.Single(first, delivery => delivery.Transport == PlatformAlertDelivery.EmailTransport).Status);
            Assert.Equal(NotificationDeliveryStatus.Pending, Assert.Single(first, delivery => delivery.Transport == PlatformAlertDelivery.WebhookTransport).Status);

            world.Clock.Advance(TimeSpan.FromMinutes(10));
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
            Assert.Equal("Storage area is nearly full", root.GetProperty("title").GetString());
            Assert.False(string.IsNullOrEmpty(root.GetProperty("body").GetString()));
            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal(NotificationDeliveryStatus.Sent, delivery.Status);
            Assert.Equal(NotificationTargets.Display(NotificationChannelKind.Webhook, hook.Url("/hook/secret-path")), delivery.Recipient);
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

            await world.ConfigureWebhookAsync(hook.Url());
            source.Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Available, areaId));
            await service.SweepAsync(default);

            var deliveries = await world.DeliveriesAsync();
            Assert.Equal(2, deliveries.Count);
            Assert.All(deliveries, delivery => Assert.Equal(PlatformAlertDelivery.EmailTransport, delivery.Transport));
            Assert.Contains(deliveries, delivery => delivery.Title == "Alert recovered");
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
            Assert.Single(await world.DeliveriesAsync());

            world.Clock.Advance(TimeSpan.FromHours(48));
            await service.SweepAsync(default);
            Assert.Single(await world.DeliveriesAsync());

            source.Document = PlatformAlertWorld.Snapshot(certificates:
                [PlatformAlertWorld.Certificate(CertificateStates.Expired, world.Clock.GetUtcNow().AddDays(-1), -1, CertificateSources.AgentMtls, 7, 1)]);
            await service.SweepAsync(default);
            Assert.Equal(2, (await world.DeliveriesAsync()).Count);

            world.Clock.Advance(TimeSpan.FromHours(24));
            await service.SweepAsync(default);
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
}

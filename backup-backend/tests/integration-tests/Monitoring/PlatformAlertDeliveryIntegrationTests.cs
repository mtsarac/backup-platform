using BackupPlatform.Api.Monitoring;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;
using BackupPlatform.UnitTests.Notifications.Support;

namespace BackupPlatform.IntegrationTests.Monitoring;

public sealed class PlatformAlertDeliveryIntegrationTests
{
    private static async Task WithWorldAsync(Func<PlatformAlertWorld, Task> test)
    {
        var database = new PostgreSqlFixture();
        await database.InitializeAsync();
        try { await test(new PlatformAlertWorld(database)); }
        finally { await database.DisposeAsync(); }
    }

    [Fact]
    public async Task A_critical_area_sends_one_email_and_repeated_sweeps_and_a_restart_send_nothing()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };

            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-1", default));
            Assert.Single(smtp.Messages);
            Assert.Contains("Depolama alanı neredeyse dolu", MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(smtp.Messages[0]))).Subject);

            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Equal(0, await world.Processor().ProcessAsync("owner-2", default));
            Assert.Single(smtp.Messages);
        });
    }

    [Fact]
    public async Task Clearing_the_condition_sends_one_recovery_when_enabled()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var areaId = Guid.NewGuid();
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical, areaId)) };
            await world.Service(source).SweepAsync(default);
            await world.Processor().ProcessAsync("owner-1", default);

            source.Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Available, areaId));
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-2", default));

            Assert.Equal(2, smtp.Messages.Count);
            Assert.Contains("sona erdi", MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(smtp.Messages[1]))).Subject);
            Assert.Equal(0, await world.Service(source).SweepAsync(default));
        });
    }

    [Fact]
    public async Task An_area_warning_is_recorded_without_a_message()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Warning)) };

            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            var condition = Assert.Single(await world.ConditionsAsync());
            Assert.Equal((PlatformAlertState.Active, NotificationSeverity.Warning), (condition.State, condition.Severity));
            Assert.Empty(await world.DeliveriesAsync());
            Assert.Equal(0, await world.Processor().ProcessAsync("owner-1", default));
            Assert.Empty(smtp.Messages);
        });
    }

    [Fact]
    public async Task The_hourly_cap_bounds_a_burst_and_records_the_overflow()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            world.Monitoring.AlertHourlyCap = 2;
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(areas:
                [
                    PlatformAlertWorld.Area(StorageCapacityStatus.Critical),
                    PlatformAlertWorld.Area(StorageCapacityStatus.Critical),
                    PlatformAlertWorld.Area(StorageCapacityStatus.Critical)
                ])
            };

            await world.Service(source).SweepAsync(default);

            var deliveries = await world.DeliveriesAsync();
            Assert.Equal(3, deliveries.Count);
            Assert.Equal(2, deliveries.Count(delivery => delivery.Status == NotificationDeliveryStatus.Pending));
            Assert.Equal("hourly_cap", Assert.Single(deliveries, delivery => delivery.Status == NotificationDeliveryStatus.Suppressed).ErrorCode);
            Assert.Contains(await world.ConditionsAsync(), condition => condition.SuppressedCount == 1);
            Assert.Equal(2, await world.Processor().ProcessAsync("owner-1", default));
            Assert.Equal(2, smtp.Messages.Count);
        });
    }

    [Fact]
    public async Task Only_platform_administrators_receive_alerts()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("admin@example.com");
            await world.AddPlatformAdminAsync("disabled@example.com", disabled: true);
            await world.AddTenantUserAsync("tenant@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };

            await world.Service(source).SweepAsync(default);
            var delivery = Assert.Single(await world.DeliveriesAsync());
            Assert.Equal("admin@example.com", delivery.Recipient);
        });
    }

    [Fact]
    public async Task A_failing_recipient_is_retried_independently_and_does_not_resend_the_successful_one()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            world.Monitoring.DeliveryMaxAttempts = 3;
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("good@example.com");
            await world.AddPlatformAdminAsync("slow@example.com");
            smtp.RejectedRecipients["slow@example.com"] = 450;
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            await world.Service(source).SweepAsync(default);

            Assert.Equal(2, await world.Processor().ProcessAsync("owner-1", default));
            Assert.Single(smtp.Messages);
            var first = await world.DeliveriesAsync();
            var good = Assert.Single(first, delivery => delivery.Recipient == "good@example.com");
            Assert.Equal((NotificationDeliveryStatus.Sent, 1), (good.Status, good.AttemptCount));
            var slow = Assert.Single(first, delivery => delivery.Recipient == "slow@example.com");
            Assert.Equal((NotificationDeliveryStatus.Pending, 1), (slow.Status, slow.AttemptCount));

            smtp.RejectedRecipients.Clear();
            await world.MakePendingDeliveriesDueAsync();
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-2", default));

            Assert.Equal(2, smtp.Messages.Count);
            var after = await world.DeliveriesAsync();
            Assert.Equal((NotificationDeliveryStatus.Sent, 1), (
                Assert.Single(after, delivery => delivery.Recipient == "good@example.com").Status,
                Assert.Single(after, delivery => delivery.Recipient == "good@example.com").AttemptCount));
            Assert.Equal((NotificationDeliveryStatus.Sent, 2), (
                Assert.Single(after, delivery => delivery.Recipient == "slow@example.com").Status,
                Assert.Single(after, delivery => delivery.Recipient == "slow@example.com").AttemptCount));
        });
    }

    [Fact]
    public async Task Pruning_old_rows_never_replays_an_active_condition()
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
            Assert.Single(smtp.Messages);

            Assert.Equal(0, await service.PruneAsync(world.Clock.GetUtcNow().AddDays(40), default));
            Assert.Single(await world.ConditionsAsync());
            Assert.Single(await world.DeliveriesAsync());

            Assert.Equal(0, await service.SweepAsync(default));
            Assert.Single(smtp.Messages);

            source.Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Available, areaId));
            await service.SweepAsync(default);
            await world.Processor().ProcessAsync("owner-2", default);
            Assert.Equal(3, await service.PruneAsync(world.Clock.GetUtcNow().AddDays(40), default));
            Assert.Empty(await world.ConditionsAsync());
            Assert.Empty(await world.DeliveriesAsync());

            Assert.Equal(0, await service.SweepAsync(default));
            Assert.Equal(2, smtp.Messages.Count);
        });
    }

    [Fact]
    public async Task No_public_https_certificate_raises_no_condition()
    {
        await WithWorldAsync(async world =>
        {
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot() };
            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Empty(await world.ConditionsAsync());
        });
    }

    [Fact]
    public async Task An_expiring_public_https_certificate_is_delivered_once_without_a_reminder()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(certificates: [PlatformAlertWorld.Certificate(CertificateStates.Expiring, daysRemaining: 3)])
            };
            var service = world.Service(source);

            Assert.Equal(1, await service.SweepAsync(default));
            var condition = Assert.Single(await world.ConditionsAsync());
            Assert.Equal(("certificate:public_https:expiry", PlatformAlertKind.CertificateExpiry), (condition.Key, condition.Kind));
            Assert.Equal((PlatformAlertState.Active, NotificationSeverity.Warning), (condition.State, condition.Severity));
            Assert.Single(await world.DeliveriesAsync());

            world.Clock.Advance(TimeSpan.FromDays(2));
            Assert.Equal(0, await service.SweepAsync(default));
            Assert.Single(await world.DeliveriesAsync());
            Assert.Empty(smtp.Messages);
        });
    }

    [Fact]
    public async Task An_expired_public_https_certificate_is_delivered_and_recovery_is_sent_when_it_becomes_valid()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(certificates: [PlatformAlertWorld.Certificate(CertificateStates.Expired, world.Clock.GetUtcNow().AddDays(-1), -1)])
            };
            var service = world.Service(source);

            Assert.Equal(1, await service.SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-1", default));
            Assert.Contains("HTTPS sertifikasının süresi doldu", MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(smtp.Messages[0]))).Subject);

            source.Document = PlatformAlertWorld.Snapshot(certificates: [PlatformAlertWorld.Certificate(CertificateStates.Valid, world.Clock.GetUtcNow().AddDays(30), 30)]);
            Assert.Equal(1, await service.SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-2", default));
            Assert.Equal(2, smtp.Messages.Count);
            Assert.Contains("sona erdi", MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(smtp.Messages[1]))).Subject);
        });
    }

    [Fact]
    public async Task Certificate_sources_raise_and_recover_independently()
    {
        await WithWorldAsync(async world =>
        {
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(certificates:
                [
                    PlatformAlertWorld.Certificate(CertificateStates.Expiring, world.Clock.GetUtcNow().AddDays(3), 3, CertificateSources.AgentMtls, 7),
                    PlatformAlertWorld.Certificate(CertificateStates.Expired, world.Clock.GetUtcNow().AddDays(-1), -1, CertificateSources.Issuer, 30),
                    PlatformAlertWorld.Certificate(CertificateStates.Unknown, source: CertificateSources.Credential)
                ])
            };
            var service = world.Service(source);

            await service.SweepAsync(default);

            var conditions = await world.ConditionsAsync();
            Assert.Equal(2, conditions.Count);
            Assert.Contains(conditions, condition => condition.Key == "certificate:agent_mtls:expiry"
                && condition.State == PlatformAlertState.Active && condition.Severity == NotificationSeverity.Warning);
            Assert.Contains(conditions, condition => condition.Key == "certificate:issuer:expiry"
                && condition.State == PlatformAlertState.Active && condition.Severity == NotificationSeverity.Critical);

            source.Document = PlatformAlertWorld.Snapshot(certificates:
            [
                PlatformAlertWorld.Certificate(CertificateStates.Valid, world.Clock.GetUtcNow().AddDays(30), 30, CertificateSources.AgentMtls, 7),
                PlatformAlertWorld.Certificate(CertificateStates.Expired, world.Clock.GetUtcNow().AddDays(-1), -1, CertificateSources.Issuer, 30)
            ]);
            await service.SweepAsync(default);

            conditions = await world.ConditionsAsync();
            Assert.Equal(PlatformAlertState.Resolved, conditions.Single(condition => condition.Key == "certificate:agent_mtls:expiry").State);
            Assert.Equal(PlatformAlertState.Active, conditions.Single(condition => condition.Key == "certificate:issuer:expiry").State);
        });
    }

    [Fact]
    public async Task An_unknown_issuer_or_credential_expiry_raises_no_condition()
    {
        await WithWorldAsync(async world =>
        {
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(certificates:
                [
                    PlatformAlertWorld.Certificate(CertificateStates.Unknown, source: CertificateSources.Issuer),
                    PlatformAlertWorld.Certificate(CertificateStates.Unknown, source: CertificateSources.Credential)
                ])
            };

            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Empty(await world.ConditionsAsync());
        });
    }

    [Fact]
    public async Task An_expired_agent_certificate_is_delivered_and_its_renewal_sends_the_recovery()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource
            {
                Document = PlatformAlertWorld.Snapshot(certificates:
                [
                    PlatformAlertWorld.Certificate(CertificateStates.Expired, world.Clock.GetUtcNow().AddDays(-1), -1, CertificateSources.AgentMtls, 7, 1)
                ])
            };
            var service = world.Service(source);

            Assert.Equal(1, await service.SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-1", default));
            var expired = MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(smtp.Messages[0])));
            Assert.Contains("Yedekleme bilgisayarı sertifikasının süresi doldu", expired.Subject);
            Assert.Contains("1 yedekleme bilgisayarı sertifikasının", expired.TextBody);

            source.Document = PlatformAlertWorld.Snapshot(certificates:
            [
                PlatformAlertWorld.Certificate(CertificateStates.Valid, world.Clock.GetUtcNow().AddDays(30), 30, CertificateSources.AgentMtls, 7)
            ]);
            Assert.Equal(1, await service.SweepAsync(default));
            Assert.Equal(1, await world.Processor().ProcessAsync("owner-2", default));
            Assert.Equal(2, smtp.Messages.Count);
            Assert.Contains("sona erdi", MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(smtp.Messages[1]))).Subject);
        });
    }

    [Fact]
    public async Task A_completion_from_an_older_claim_attempt_is_ignored()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource { Document = PlatformAlertWorld.Snapshot(areas: PlatformAlertWorld.Area(StorageCapacityStatus.Critical)) };
            await world.Service(source).SweepAsync(default);
            await world.MakePendingDeliveriesDueAsync();
            var store = world.Store();
            var now = await store.GetNowAsync(default);
            var work = Assert.Single(await store.ClaimDueAsync("owner-1", PlatformAlertDelivery.EmailTransport, now, 10, TimeSpan.FromMinutes(1), 3, default));
            var later = now.AddMinutes(2);

            Assert.False(await store.CompleteAsync(work.DeliveryId, "owner-1", work.Attempt + 1, NotificationDeliveryStatus.Sent, null, null, later, default));
            Assert.True(await store.CompleteAsync(work.DeliveryId, "owner-1", work.Attempt, NotificationDeliveryStatus.Sent, null, null, later, default));
            Assert.Equal(NotificationDeliveryStatus.Sent, Assert.Single(await world.DeliveriesAsync()).Status);
        });
    }
}

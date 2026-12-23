using BackupPlatform.Api.Monitoring;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.IntegrationTests.Notifications;
using BackupPlatform.UnitTests.Notifications.Support;

namespace BackupPlatform.IntegrationTests.Monitoring;

public sealed class FailedRunDigestIntegrationTests
{
    private static async Task WithWorldAsync(Func<PlatformAlertWorld, Task> test)
    {
        var database = new PostgreSqlFixture();
        await database.InitializeAsync();
        try { await test(new PlatformAlertWorld(database)); }
        finally { await database.DisposeAsync(); }
    }

    private static async Task<IReadOnlyList<PlatformAlertDelivery>> DigestDeliveriesAsync(PlatformAlertWorld world) =>
        (await world.DeliveriesAsync()).Where(delivery => delivery.ConditionKey == FailedRunDigest.ConditionKey).ToList();

    [Fact]
    public async Task A_new_failed_run_sends_one_digest_and_a_repeated_sweep_or_a_restart_sends_nothing()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource();
            var start = world.Clock.GetUtcNow();

            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            var before = await world.DigestWatermarkAsync();
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.True(await world.DigestWatermarkAsync() >= before);
            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Equal(0, await world.Service(source).SweepAsync(default));

            var delivery = Assert.Single(await DigestDeliveriesAsync(world));
            Assert.Contains("Acme", delivery.Body);
            Assert.Contains("/platform/tenants/", delivery.Body);
            Assert.Contains("/backup-runs/", delivery.Body);
            Assert.DoesNotContain("StorageUnavailable", delivery.Body);
            Assert.False(delivery.EventKey.EndsWith(".recovered", StringComparison.Ordinal));

            await world.Processor(webhookPort: 1).ProcessAsync("owner-1", default);
            Assert.Single(smtp.Messages);
        });
    }

    [Fact]
    public async Task A_run_completed_before_the_first_start_is_not_sent()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource();
            var start = world.Clock.GetUtcNow();
            await world.SeedFailedRunAsync(start.AddHours(-1), "Acme");

            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Equal(0, await world.Service(source).SweepAsync(default));

            Assert.Empty(await DigestDeliveriesAsync(world));
        });
    }

    [Fact]
    public async Task No_failed_run_sends_no_message()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource();

            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Equal(0, await world.Service(source).SweepAsync(default));

            Assert.Empty(await DigestDeliveriesAsync(world));
            Assert.Empty(smtp.Messages);
        });
    }

    [Fact]
    public async Task A_partial_delivery_failure_retries_only_the_failed_delivery()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.ConfigureWebhookAsync("https://127.0.0.1:1/hook");
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource();
            var start = world.Clock.GetUtcNow();
            await world.Service(source).SweepAsync(default);
            await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            await world.Service(source).SweepAsync(default);

            await world.Processor(webhookPort: 1).ProcessAsync("owner-1", default);
            var first = await DigestDeliveriesAsync(world);
            Assert.Equal(NotificationDeliveryStatus.Sent, first.Single(delivery => delivery.Transport == PlatformAlertDelivery.EmailTransport).Status);
            Assert.Equal(NotificationDeliveryStatus.Pending, first.Single(delivery => delivery.Transport == PlatformAlertDelivery.WebhookTransport).Status);

            await world.MakePendingDeliveriesDueAsync();
            await world.Processor(webhookPort: 1).ProcessAsync("owner-2", default);

            var second = await DigestDeliveriesAsync(world);
            var email = second.Single(delivery => delivery.Transport == PlatformAlertDelivery.EmailTransport);
            Assert.Equal((NotificationDeliveryStatus.Sent, 1), (email.Status, email.AttemptCount));
            Assert.Equal(2, second.Single(delivery => delivery.Transport == PlatformAlertDelivery.WebhookTransport).AttemptCount);
            Assert.Single(smtp.Messages);
        });
    }

    [Fact]
    public async Task Several_instances_produce_one_digest()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource();
            var start = world.Clock.GetUtcNow();
            await world.Service(source).SweepAsync(default);
            await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");

            var results = await Task.WhenAll(world.Service(source).SweepAsync(default), world.Service(source).SweepAsync(default));

            Assert.Equal(1, results.Count(result => result == 1));
            Assert.Single(await DigestDeliveriesAsync(world));
        });
    }

    [Fact]
    public async Task The_interval_bounds_a_second_digest_and_the_ledger_keeps_the_first_run_out()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource();
            var start = world.Clock.GetUtcNow();
            await world.Service(source).SweepAsync(default);
            var first = await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            Assert.Equal(1, await world.Service(source).SweepAsync(default));

            await world.SeedFailedRunAsync(start.AddMinutes(2), "Beta");
            Assert.Equal(0, await world.Service(source).SweepAsync(default));

            await world.AgeLastDigestAsync(TimeSpan.FromHours(1));
            Assert.Equal(1, await world.Service(source).SweepAsync(default));

            var deliveries = await DigestDeliveriesAsync(world);
            Assert.Equal(2, deliveries.Count);
            Assert.Contains($"run https://backup.example.com/tenants/{first.TenantId:D}/backup-runs/{first.RunId:D}", deliveries[0].Body);
            Assert.DoesNotContain("Beta", deliveries[0].Body);
            Assert.Contains("Beta", deliveries[1].Body);
            Assert.DoesNotContain("Acme", deliveries[1].Body);
        });
    }

    [Fact]
    public async Task A_gap_is_one_bounded_digest_with_the_true_total_and_an_overflow_line()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            world.Monitoring.FailedRunDigest.MaxRuns = 50;
            var source = new FakeStatusSource();
            var start = world.Clock.GetUtcNow();
            await world.Service(source).SweepAsync(default);
            var acme = await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            var beta = await world.SeedFailedRunAsync(start.AddMinutes(2), "Beta");
            for (var index = 3; index <= 60; index++)
                await world.SeedFailedRunAsync(start.AddMinutes(index), tenantId: index % 2 == 0 ? acme.TenantId : beta.TenantId);

            Assert.Equal(1, await world.Service(source).SweepAsync(default));

            var delivery = Assert.Single(await DigestDeliveriesAsync(world));
            Assert.Equal("Backup failures: 60 runs", delivery.Title);
            Assert.StartsWith("60 backup runs failed in 2 workspaces.", delivery.Body);
            Assert.Contains("and 30 more: https://backup.example.com/platform/audit", delivery.Body);
            Assert.True(delivery.Body.Length <= PlatformAlertDelivery.MaximumBodyLength);
        });
    }

    [Fact]
    public async Task Pruning_the_ledger_below_the_watermark_does_not_resend_a_run()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource();
            var start = world.Clock.GetUtcNow();
            await world.Service(source).SweepAsync(default);
            await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            Assert.Equal(1, await world.Service(source).SweepAsync(default));

            await world.AgeLastDigestAsync(TimeSpan.FromHours(1));
            world.Clock.Advance(TimeSpan.FromHours(1));
            await world.SeedFailedRunAsync(start.AddMinutes(20), "Beta");
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.Equal(2, await world.DigestEntryCountAsync());

            await world.Service(source).PruneAsync(world.Clock.GetUtcNow(), default);

            Assert.Equal(1, await world.DigestEntryCountAsync());
            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Equal(2, (await DigestDeliveriesAsync(world)).Count);
        });
    }

    [Fact]
    public async Task A_run_that_fails_again_after_a_manual_retry_is_reported_again()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var source = new FakeStatusSource();
            var start = world.Clock.GetUtcNow();
            await world.Service(source).SweepAsync(default);
            var run = await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            Assert.Equal(1, await world.Service(source).SweepAsync(default));

            await world.FailAgainAsync(run.RunId, start.AddMinutes(10));
            await world.AgeLastDigestAsync(TimeSpan.FromHours(1));
            Assert.Equal(1, await world.Service(source).SweepAsync(default));

            var deliveries = await DigestDeliveriesAsync(world);
            Assert.Equal(2, deliveries.Count);
            Assert.Contains($"run https://backup.example.com/tenants/{run.TenantId:D}/backup-runs/{run.RunId:D}", deliveries[1].Body);
        });
    }
}

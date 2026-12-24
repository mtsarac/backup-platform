using BackupPlatform.Api.Monitoring;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;
using BackupPlatform.IntegrationTests.Notifications;
using BackupPlatform.UnitTests.Notifications.Support;
using Npgsql;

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
            await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme", BackupFailureCodes.SqlBackupFailed);
            var before = await world.DigestWatermarkAsync();
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            Assert.True(await world.DigestWatermarkAsync() >= before);
            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Equal(0, await world.Service(source).SweepAsync(default));

            var delivery = Assert.Single(await DigestDeliveriesAsync(world));
            Assert.Contains("Acme", delivery.Body);
            Assert.Contains("/platform/tenants/", delivery.Body);
            Assert.Contains("yedekleme tamamlanamadı (1)", delivery.Body);
            Assert.DoesNotContain(BackupFailureCodes.SqlBackupFailed, delivery.Body);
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
            await world.SeedFailedRunAsync(start.AddMinutes(-1), "Before startup");

            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            await world.AgeLastDigestAsync(TimeSpan.FromHours(1));
            Assert.Equal(0, await world.Service(source).SweepAsync(default));

            Assert.DoesNotContain("Before startup", Assert.Single(await DigestDeliveriesAsync(world)).Body);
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
            Assert.Contains($"Son başarısız yedekleme: https://backup.example.com/tenants/{first.TenantId:D}/backup-runs/{first.RunId:D}", deliveries[0].Body);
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
            Assert.Equal("Başarısız yedeklemeler: 60", delivery.Title);
            Assert.StartsWith("2 çalışma alanında 60 yedekleme başarısız oldu.", delivery.Body);
            Assert.Contains("Beta çalışma alanında 30 yedekleme başarısız oldu", delivery.Body);
            Assert.Contains("Listede olmayan 10 başarısız yedekleme daha var. Denetim kaydı: https://backup.example.com/platform/audit", delivery.Body);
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
            await world.AgeLastDigestAsync(TimeSpan.FromHours(1));
            await world.SeedFailedRunAsync(start.AddMinutes(6), "Late commit");
            Assert.Equal(1, await world.Service(source).SweepAsync(default));
            await world.AgeLastDigestAsync(TimeSpan.FromHours(1));
            Assert.Equal(0, await world.Service(source).SweepAsync(default));
            Assert.Equal(3, (await DigestDeliveriesAsync(world)).Count);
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
            Assert.Contains($"Son başarısız yedekleme: https://backup.example.com/tenants/{run.TenantId:D}/backup-runs/{run.RunId:D}", deliveries[1].Body);
            Assert.Contains("veritabanı kimlik bilgileri reddedildi (1)", deliveries[1].Body);
        });
    }

    [Fact]
    public async Task An_automatic_retry_is_only_reported_if_the_run_ends_in_failure()
    {
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(2525);
            await world.AddPlatformAdminAsync("ops@example.com");
            var service = world.Service(new FakeStatusSource());
            var start = await world.Store().GetNowAsync(default);
            await service.SweepAsync(default);
            var run = await world.SeedFailedRunAsync(start.AddMinutes(1), reason: BackupFailureCodes.StorageUnavailable);
            Assert.Equal(0, await service.SweepAsync(default));

            await world.FailAgainAsync(run.RunId, start.AddMinutes(10), automatic: true);
            Assert.Equal(1, await service.SweepAsync(default));

            var delivery = Assert.Single(await DigestDeliveriesAsync(world));
            Assert.StartsWith("1 çalışma alanında 1 yedekleme başarısız oldu.", delivery.Body);
            Assert.Contains("veritabanı kimlik bilgileri reddedildi (1)", delivery.Body);
        });
    }

    [Fact]
    public async Task Two_failed_facts_for_one_attempt_do_not_stop_the_sweep()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var service = world.Service(new FakeStatusSource());
            var start = await world.Store().GetNowAsync(default);
            await service.SweepAsync(default);
            var run = await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            await world.DuplicateFailureFactAsync(run.RunId);

            Assert.Equal(1, await service.SweepAsync(default));
            Assert.StartsWith("1 çalışma alanında 1 yedekleme başarısız oldu.", Assert.Single(await DigestDeliveriesAsync(world)).Body);
        });
    }

    [Fact]
    public async Task A_run_repaired_by_manual_retry_before_the_digest_is_not_reported()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var service = world.Service(new FakeStatusSource());
            var start = await world.Store().GetNowAsync(default);
            await service.SweepAsync(default);
            var repaired = await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme", BackupFailureCodes.AuthenticationFailed);
            await world.SucceedAfterManualRetryAsync(repaired.RunId, start.AddMinutes(7));
            await world.AgeLastDigestAsync(TimeSpan.FromHours(1));
            Assert.Equal(0, await service.SweepAsync(default));
            Assert.Empty(await DigestDeliveriesAsync(world));

            await world.SeedFailedRunAsync(start.AddMinutes(10), "Beta", BackupFailureCodes.SqlBackupFailed);
            Assert.Equal(1, await service.SweepAsync(default));
            var delivery = Assert.Single(await DigestDeliveriesAsync(world));
            Assert.StartsWith("1 çalışma alanında 1 yedekleme başarısız oldu.", delivery.Body);
            Assert.Contains("Beta", delivery.Body);
            Assert.DoesNotContain("Acme", delivery.Body);
        });
    }

    [Fact]
    public async Task A_tenant_scope_sees_no_digest_ledger_rows()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            var service = world.Service(new FakeStatusSource());
            var start = await world.Store().GetNowAsync(default);
            await service.SweepAsync(default);
            await world.SeedFailedRunAsync(start.AddMinutes(1), "Acme");
            Assert.Equal(1, await service.SweepAsync(default));
            Assert.Equal(1, await world.DigestEntryCountAsync());

            var builder = new NpgsqlConnectionStringBuilder(world.Database.ConnectionString) { Pooling = false };
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using (var scope = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true), set_config('app.platform_operation', '', true)", connection, transaction))
            {
                scope.Parameters.AddWithValue("tenant", Guid.NewGuid().ToString("D"));
                await scope.ExecuteNonQueryAsync();
            }
            await using var count = new NpgsqlCommand("SELECT count(*) FROM public.platform_failed_run_digest_entries", connection, transaction);
            Assert.Equal(0L, await count.ExecuteScalarAsync());
        });
    }

    [Fact]
    public async Task Digests_do_not_use_up_the_hourly_cap_of_other_alerts()
    {
        await using var smtp = new TestSmtpServer();
        await WithWorldAsync(async world =>
        {
            world.Monitoring.AlertHourlyCap = 1;
            await world.ConfigureSmtpAsync(smtp.Port);
            await world.AddPlatformAdminAsync("ops@example.com");
            await world.AddPlatformAdminAsync("ops2@example.com");
            var source = new FakeStatusSource();
            var service = world.Service(source);
            await service.SweepAsync(default);
            await world.AgeLastDigestAsync(TimeSpan.FromHours(1));
            await world.SeedFailedRunAsync((await world.Store().GetNowAsync(default)).AddMinutes(1), "Acme");
            Assert.Equal(2, await service.SweepAsync(default));

            source.Document = PlatformAlertWorld.Snapshot(areas: [PlatformAlertWorld.Area(StorageCapacityStatus.Critical)]);
            Assert.Equal(2, await service.SweepAsync(default));

            var deliveries = await world.DeliveriesAsync();
            Assert.Equal(2, deliveries.Count(delivery => delivery.ConditionKey == FailedRunDigest.ConditionKey && delivery.Status == NotificationDeliveryStatus.Pending));
            Assert.Single(deliveries, delivery => delivery.ConditionKey != FailedRunDigest.ConditionKey && delivery.Status == NotificationDeliveryStatus.Pending);
            Assert.Single(deliveries, delivery => delivery.ErrorCode == "hourly_cap");
        });
    }

    [Fact]
    public async Task A_pass_full_of_repaired_runs_ledgers_them_and_the_next_pass_reports_the_real_failure()
    {
        await using var smtp = new TestSmtpServer();
        var limit = FailedRunDigestPolicy.PassLimit;
        FailedRunDigestPolicy.PassLimit = 2;
        try
        {
            await WithWorldAsync(async world =>
            {
                await world.ConfigureSmtpAsync(smtp.Port);
                await world.AddPlatformAdminAsync("ops@example.com");
                var service = world.Service(new FakeStatusSource());
                var start = await world.Store().GetNowAsync(default);
                await service.SweepAsync(default);
                Guid? tenantId = null;
                for (var index = 1; index <= 3; index++)
                {
                    var repaired = await world.SeedFailedRunAsync(start.AddMinutes(index), "Acme", tenantId: tenantId);
                    tenantId = repaired.TenantId;
                    await world.SucceedAfterManualRetryAsync(repaired.RunId, start.AddMinutes(index + 10));
                }
                await world.SeedFailedRunAsync(start.AddMinutes(20), "Beta", BackupFailureCodes.SqlBackupFailed);
                await world.AgeLastDigestAsync(TimeSpan.FromHours(1));

                Assert.Equal(0, await service.SweepAsync(default));
                Assert.Equal(2, await world.DigestEntryCountAsync());
                Assert.Empty(await DigestDeliveriesAsync(world));

                Assert.Equal(1, await service.SweepAsync(default));
                var delivery = Assert.Single(await DigestDeliveriesAsync(world));
                Assert.StartsWith("1 çalışma alanında 1 yedekleme başarısız oldu.", delivery.Body);
                Assert.Contains("Beta", delivery.Body);
                Assert.DoesNotContain("Acme", delivery.Body);
                Assert.Equal(4, await world.DigestEntryCountAsync());
            });
        }
        finally { FailedRunDigestPolicy.PassLimit = limit; }
    }
}

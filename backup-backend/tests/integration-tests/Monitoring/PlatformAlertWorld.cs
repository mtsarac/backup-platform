using BackupPlatform.Api.Monitoring;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.IntegrationTests.Notifications;
using BackupPlatform.Notifications;
using BackupPlatform.Notifications.Senders;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.IntegrationTests.Monitoring;

internal sealed class FakeStatusSource : IPlatformStatusSnapshotSource
{
    public SystemStatusResponse Document { get; set; } = new(DateTimeOffset.UnixEpoch, [], new SystemStatusAgentSection(0, 15), [], 0, [], new StoppedDeletionCounts(0, 0, 0, []));

    public int Collects { get; private set; }

    public Task<SystemStatusResponse> CollectAsync(CancellationToken cancellationToken)
    {
        Collects++;
        return Task.FromResult(Document);
    }
}

internal sealed class PlatformAlertWorld(PostgreSqlFixture database)
{
    public PostgreSqlFixture Database { get; } = database;
    public MutableClock Clock { get; } = new();
    public InMemorySecretStore Secrets { get; } = new();
    public MonitoringOptions Monitoring { get; } = new()
    {
        AlertsEnabled = false, ReminderHours = 24, AlertHourlyCap = 20, RecoveryNotificationsEnabled = true,
        ConditionRetentionDays = 30, DeliveryMaxAttempts = 3, DeliveryRetryBaseSeconds = 30, DeliveryRetryMaxSeconds = 600
    };
    public NotificationOptions Notifications { get; } = new() { AllowedPrivateNetworks = ["127.0.0.0/8"], PublicBaseUrl = "https://backup.example.com" };

    public PostgreSqlPlatformAlertStore Store() => new(Database.Options, Clock);

    public PlatformAlertService Service(IPlatformStatusSnapshotSource source) =>
        new(Store(), source, Monitoring, Notifications, Clock, NullLogger<PlatformAlertService>.Instance);

    public PlatformAlertMailer Mailer() => new(
        new PostgreSqlNotificationStore(Database.Options, Clock), Secrets, new NotificationNetworkGuard(Notifications),
        client => client.ServerCertificateValidationCallback = (_, _, _, _) => true);

    public PlatformAlertDeliveryProcessor Processor(int webhookPort = 443) =>
        new(Store(), [new PlatformAlertEmailSender(Mailer()), WebhookSender(webhookPort)], Monitoring, NullLogger<PlatformAlertDeliveryProcessor>.Instance);

    public PlatformAlertWebhookSender WebhookSender(int port)
    {
        var options = new NotificationOptions { AllowedPrivateNetworks = ["127.0.0.0/8"], AdditionalHttpsPorts = [port] };
        var http = new NotificationHttpClient(new NotificationNetworkGuard(options),
            handler => handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true);
        return new PlatformAlertWebhookSender(http, Secrets, Clock, new PostgreSqlNotificationStore(Database.Options, Clock));
    }

    public (PlatformAlertDeliveryWorker Email, PlatformAlertDeliveryWorker Webhook, ServiceProvider Provider) DeliveryWorkers(int webhookPort)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPlatformAlertStore>(Store());
        services.AddSingleton(Monitoring);
        services.AddSingleton<IPlatformAlertSender>(new PlatformAlertEmailSender(Mailer()));
        services.AddSingleton<IPlatformAlertSender>(WebhookSender(webhookPort));
        services.AddSingleton<ILogger<PlatformAlertDeliveryProcessor>>(NullLogger<PlatformAlertDeliveryProcessor>.Instance);
        services.AddScoped<PlatformAlertDeliveryProcessor>();
        var provider = services.BuildServiceProvider();
        return (
            new PlatformAlertDeliveryWorker(provider.GetRequiredService<IServiceScopeFactory>(), Monitoring,
                PlatformAlertDelivery.EmailTransport, NullLogger<PlatformAlertDeliveryWorker>.Instance),
            new PlatformAlertDeliveryWorker(provider.GetRequiredService<IServiceScopeFactory>(), Monitoring,
                PlatformAlertDelivery.WebhookTransport, NullLogger<PlatformAlertDeliveryWorker>.Instance),
            provider);
    }

    public static SystemStatusArea Area(string state, Guid? id = null) => new(
        id ?? Guid.NewGuid(), $"area-{Guid.NewGuid():N}"[..12], true, false, state,
        new SystemStatusAreaCapacity(1000, 900, 100, 100, 0, state != StorageCapacityStatus.CapacityUnavailable, null));

    public static SystemStatusResponse Snapshot(int silentAgents = 0, IReadOnlyList<SystemStatusCertificate>? certificates = null, params SystemStatusArea[] areas) =>
        new(DateTimeOffset.UnixEpoch, areas, new SystemStatusAgentSection(silentAgents, 15), certificates ?? [], 0, [], new StoppedDeletionCounts(0, 0, 0, []));

    public static SystemStatusCertificate Certificate(string state, DateTimeOffset? expiresAt = null, int? daysRemaining = null, string source = PublicHttpsCertificateObserver.Source, int warningDays = 14, int count = 0, string? subject = null) => new(
        source, state, subject ?? $"{source}.example.com", expiresAt, daysRemaining, warningDays, null, count);

    public async Task ConfigureSmtpAsync(int port)
    {
        await using var context = Database.CreatePlatformContext();
        var transport = new NotificationTransportSettings(NotificationTransports.Email, Clock.GetUtcNow());
        transport.Apply(true, new Dictionary<string, string>
        {
            ["host"] = "127.0.0.1", ["port"] = port.ToString(), ["security"] = "none",
            ["fromAddress"] = "alerts@example.com", ["fromName"] = "Alerts"
        }, Clock.GetUtcNow());
        context.NotificationTransports.Add(transport);
        await context.SaveChangesAsync();
    }


    public async Task ConfigureWebhookAsync(string endpoint, WebhookAuthentication authentication = WebhookAuthentication.None, string? secret = null, bool enabled = true)
    {
        await using var context = Database.CreatePlatformContext();
        var transport = new NotificationTransportSettings(NotificationTransports.Webhook, Clock.GetUtcNow());
        transport.Apply(enabled, new Dictionary<string, string>
        {
            ["endpoint"] = endpoint, ["authentication"] = authentication.ToString().ToLowerInvariant()
        }, Clock.GetUtcNow());
        if (secret is not null)
        {
            var reference = $"nt-webhook-{Guid.NewGuid():N}";
            await Secrets.SetAsync(new SecretReference(reference), new SecretValue(secret), default);
            transport.AttachSecret(reference, Clock.GetUtcNow());
        }
        context.NotificationTransports.Add(transport);
        await context.SaveChangesAsync();
    }

    public async Task SetWebhookEnabledAsync(bool enabled)
    {
        await using var context = Database.CreatePlatformContext();
        var settings = await context.NotificationTransports.SingleAsync(row => row.Key == NotificationTransports.Webhook);
        settings.Apply(enabled, settings.Configuration, Clock.GetUtcNow());
        await context.SaveChangesAsync();
    }

    public async Task SetWebhookEndpointAsync(string endpoint)
    {
        await using var context = Database.CreatePlatformContext();
        var settings = await context.NotificationTransports.SingleAsync(row => row.Key == NotificationTransports.Webhook);
        settings.Apply(settings.Enabled, new Dictionary<string, string> { ["endpoint"] = endpoint, ["authentication"] = "none" }, Clock.GetUtcNow());
        await context.SaveChangesAsync();
    }

    public async Task<NotificationTransportSettings?> WebhookSettingsAsync()
    {
        await using var context = Database.CreatePlatformContext();
        return await context.NotificationTransports.AsNoTracking().SingleOrDefaultAsync(row => row.Key == NotificationTransports.Webhook);
    }

    public async Task<Account> AddPlatformAdminAsync(string email, bool disabled = false)
    {
        var user = new User(UserId.New(), $"Platform admin {Guid.NewGuid():N}"[..20], UserRole.PlatformAdmin);
        if (disabled) user.Disable();
        await using var context = Database.CreatePlatformContext();
        context.Users.Add(user);
        context.PasswordCredentials.Add(new PasswordCredential(user.Id, $"user-{Guid.NewGuid():N}", "hash", email));
        await context.SaveChangesAsync();
        return new Account(user.Id, "", "");
    }

    public async Task<Account> AddTenantUserAsync(string email)
    {
        var user = new User(UserId.New(), $"Tenant user {Guid.NewGuid():N}"[..20]);
        await using var context = Database.CreatePlatformContext();
        context.Users.Add(user);
        context.PasswordCredentials.Add(new PasswordCredential(user.Id, $"user-{Guid.NewGuid():N}", "hash", email));
        await context.SaveChangesAsync();
        return new Account(user.Id, "", "");
    }

    public async Task<IReadOnlyList<PlatformAlertCondition>> ConditionsAsync()
    {
        await using var context = Database.CreatePlatformContext();
        return await context.PlatformAlertConditions.AsNoTracking().OrderBy(condition => condition.Key).ToListAsync();
    }

    public async Task<IReadOnlyList<PlatformAlertDelivery>> DeliveriesAsync()
    {
        await using var context = Database.CreatePlatformContext();
        return await context.PlatformAlertDeliveries.AsNoTracking().OrderBy(delivery => delivery.CreatedAt).ThenBy(delivery => delivery.Id).ToListAsync();
    }

    public async Task<DateTimeOffset> DatabaseNowAsync()
    {
        await using var context = Database.CreatePlatformContext();
        var value = await context.Database.SqlQuery<DateTime>($"SELECT now() AS \"Value\"").SingleAsync();
        return new DateTimeOffset(value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime());
    }

    public async Task MakePendingDeliveriesDueAsync()
    {
        await using var context = Database.CreatePlatformContext();
        var due = await DatabaseNowAsync() - TimeSpan.FromMinutes(1);
        await context.PlatformAlertDeliveries.Where(delivery => delivery.Status == NotificationDeliveryStatus.Pending)
            .ExecuteUpdateAsync(set => set.SetProperty(delivery => delivery.NextAttemptAt, due));
    }

    public NotificationTransportService TransportService() => new(
        new PostgreSqlNotificationStore(Database.Options, Clock), Secrets, Notifications, Clock, NullLogger<NotificationTransportService>.Instance);

    public async Task<IReadOnlyList<AuditEvent>> AlertAuditAsync()
    {
        await using var context = Database.CreatePlatformContext();
        return await context.AuditEvents.AsNoTracking().Where(audit => audit.Action.StartsWith("platform_alert_settings")).OrderBy(audit => audit.At).ToListAsync();
    }

    public async Task<(Guid TenantId, string TenantName, Guid JobId, Guid RunId)> SeedFailedRunAsync(
        DateTimeOffset completedAt, string tenantName = "Acme", string? reason = BackupFailureCodes.InternalError,
        BackupStatus status = BackupStatus.Failed, Guid? tenantId = null)
    {
        await using var context = Database.CreatePlatformContext();
        var tenant = tenantId is { } existing
            ? await context.Tenants.SingleAsync(row => row.Id == new TenantId(existing))
            : new Tenant(TenantId.New(), tenantName);
        if (tenantId is null) context.Tenants.Add(tenant);
        var agent = new Agent(AgentId.New(), tenant.Id, new AgentSoftware(AgentPlatform.Linux, new Version(1, 0), new AgentProtocolVersion(1, 0)));
        var job = new BackupJob(Guid.NewGuid(), tenant.Id, "Database", agent.Id, BackupStoreHarness.Configuration(), completedAt.AddMinutes(-10));
        var token = Guid.NewGuid();
        var run = new BackupRun(Guid.NewGuid(), tenant.Id, job.Id, agent.Id, job.Configuration, Guid.NewGuid().ToString("N"), completedAt.AddMinutes(-5));
        run.QueueFirstAttempt(Guid.NewGuid(), completedAt.AddMinutes(-5));
        run.Claim(token, completedAt.AddMinutes(-4), TimeSpan.FromMinutes(10));
        run.Start(token, completedAt.AddMinutes(-3), "1.0", "1.0", "linux");
        run.Complete(token, completedAt, new BackupCompletion(status, reason, null, []));
        context.Agents.Add(agent);
        context.BackupJobs.Add(job);
        context.BackupRuns.Add(run);
        await context.SaveChangesAsync();
        return (tenant.Id.Value, tenant.Name, job.Id, run.Id);
    }

    public async Task FailAgainAsync(Guid runId, DateTimeOffset completedAt, bool automatic = false)
    {
        await using var context = Database.CreatePlatformContext();
        var run = await context.BackupRuns.Include(candidate => candidate.Attempts).Include(candidate => candidate.Facts)
            .AsSplitQuery().SingleAsync(candidate => candidate.Id == runId);
        var startedAt = completedAt.AddMinutes(-2);
        if (automatic)
            Assert.True(run.StartScheduledRetry(Guid.NewGuid(), startedAt));
        else
            Assert.Equal(BackupManualRetryResult.Started, run.RequestManualRetry(Guid.NewGuid(), startedAt));
        await context.SaveChangesAsync();

        var token = Guid.NewGuid();
        run.Claim(token, startedAt, TimeSpan.FromMinutes(10));
        run.Start(token, completedAt.AddMinutes(-1), "1.0", "1.0", "linux");
        run.Complete(token, completedAt, new BackupCompletion(BackupStatus.Failed, BackupFailureCodes.AuthenticationFailed, null, []));
        await context.SaveChangesAsync();
    }

    public async Task SucceedAfterManualRetryAsync(Guid runId, DateTimeOffset completedAt)
    {
        await using var context = Database.CreatePlatformContext();
        var run = await context.BackupRuns.Include(candidate => candidate.Attempts).Include(candidate => candidate.Facts)
            .AsSplitQuery().SingleAsync(candidate => candidate.Id == runId);
        var startedAt = completedAt.AddMinutes(-2);
        Assert.Equal(BackupManualRetryResult.Started, run.RequestManualRetry(Guid.NewGuid(), startedAt));
        await context.SaveChangesAsync();

        var token = Guid.NewGuid();
        run.Claim(token, startedAt, TimeSpan.FromMinutes(10));
        run.Start(token, completedAt.AddMinutes(-1), "1.0", "1.0", "linux");
        var checksum = new string('b', 64);
        var artifact = new BackupArtifact(Guid.NewGuid(), run.TenantId, run.CurrentAttempt.Id, 1024,
            checksum, checksum, "sha256", completedAt, "{}", "{}");
        var connectionId = Guid.NewGuid();
        context.StorageConnections.Add(new StorageConnection(connectionId, run.TenantId, $"Central {Guid.NewGuid():N}"[..20], "central",
            StorageOwnership.PlatformManaged, StorageQuotaScopes.Managed, new Dictionary<string, string>(), false, completedAt));
        artifact.AddReplica(new BackupReplica(Guid.NewGuid(), run.TenantId, artifact.Id, "central", "default",
            "backup.bak", 1024, checksum, "sha256", "Verified", "ReadBack", completedAt, completedAt,
            BackupStorageExecutionLocation.Backend, storageConnectionId: connectionId));
        run.Complete(token, completedAt, new BackupCompletion(BackupStatus.Succeeded, null, artifact, []));
        await context.SaveChangesAsync();
    }

    public async Task DuplicateFailureFactAsync(Guid runId)
    {
        await using var context = Database.CreatePlatformContext();
        var failed = await context.BackupLifecycleFacts.SingleAsync(fact => fact.RunId == runId && fact.Kind == "BackupRunFailed");
        context.BackupLifecycleFacts.Add(new BackupLifecycleFact(Guid.NewGuid(), failed.TenantId, failed.RunId,
            failed.AttemptId, failed.Kind, failed.At));
        await context.SaveChangesAsync();
    }

    public async Task<DateTimeOffset?> DigestWatermarkAsync()
    {
        await using var context = Database.CreatePlatformContext();
        return await context.PlatformFailedRunDigestState.AsNoTracking()
            .Where(row => row.Id == PlatformFailedRunDigestState.SingletonId)
            .Select(row => (DateTimeOffset?)row.WatermarkAt).SingleOrDefaultAsync();
    }

    public async Task AgeLastDigestAsync(TimeSpan age)
    {
        await using var context = Database.CreatePlatformContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE platform_failed_run_digest_state SET "LastDigestAt" = "LastDigestAt" - {age} WHERE "Id" = {PlatformFailedRunDigestState.SingletonId}
            """);
    }

    public async Task<int> DigestEntryCountAsync()
    {
        await using var context = Database.CreatePlatformContext();
        return await context.PlatformFailedRunDigestEntries.CountAsync();
    }
}

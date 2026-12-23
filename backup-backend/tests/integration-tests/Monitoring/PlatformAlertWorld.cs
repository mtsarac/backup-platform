using BackupPlatform.Api.Monitoring;
using BackupPlatform.Application.Monitoring;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.IntegrationTests.Monitoring;

internal sealed class FakeStatusSource : IPlatformStatusSnapshotSource
{
    public SystemStatusResponse Document { get; set; } = new(DateTimeOffset.UnixEpoch, [], new SystemStatusAgentSection(0, 15), [], 0, []);

    public Task<SystemStatusResponse> CollectAsync(CancellationToken cancellationToken) => Task.FromResult(Document);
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
        new(Store(), source, Monitoring, Clock, NullLogger<PlatformAlertService>.Instance);

    public PlatformAlertMailer Mailer() => new(
        new PostgreSqlNotificationStore(Database.Options, Clock), Secrets, new NotificationNetworkGuard(Notifications),
        client => client.ServerCertificateValidationCallback = (_, _, _, _) => true);

    public PlatformAlertDeliveryProcessor Processor() =>
        new(Store(), Mailer(), Monitoring, Clock, NullLogger<PlatformAlertDeliveryProcessor>.Instance);

    public static SystemStatusArea Area(string state, Guid? id = null) => new(
        id ?? Guid.NewGuid(), $"area-{Guid.NewGuid():N}"[..12], true, false, state,
        new SystemStatusAreaCapacity(1000, 900, 100, 100, 0, state != StorageCapacityStatus.CapacityUnavailable, null));

    public static SystemStatusResponse Snapshot(int silentAgents = 0, IReadOnlyList<SystemStatusCertificate>? certificates = null, params SystemStatusArea[] areas) =>
        new(DateTimeOffset.UnixEpoch, areas, new SystemStatusAgentSection(silentAgents, 15), certificates ?? [], 0, []);

    public static SystemStatusCertificate Certificate(string state, DateTimeOffset? expiresAt = null, int? daysRemaining = null, string source = PublicHttpsCertificateObserver.Source, int warningDays = 14, int count = 0) => new(
        source, state, $"{source}.example.com", expiresAt, daysRemaining, warningDays, null, count);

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

    public async Task<IReadOnlyList<AuditEvent>> AlertAuditAsync()
    {
        await using var context = Database.CreatePlatformContext();
        return await context.AuditEvents.AsNoTracking().Where(audit => audit.Action.StartsWith("platform_alert_settings")).OrderBy(audit => audit.At).ToListAsync();
    }
}

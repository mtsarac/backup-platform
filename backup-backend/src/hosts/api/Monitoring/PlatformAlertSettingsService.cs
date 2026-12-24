using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Api.Monitoring;

public sealed record PlatformAlertSettingsView(int ReminderHours, int HourlyCap, bool RecoveryNotificationsEnabled, DateTimeOffset UpdatedAt);

public sealed record PlatformAlertSettingsCommand(int? ReminderHours, int? HourlyCap, bool? RecoveryNotificationsEnabled);

public sealed class PlatformAlertSettingsService(IPlatformAlertStore store, MonitoringOptions options, TimeProvider time)
{
    public async Task<PlatformAlertSettingsView> GetAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetSettingsAsync(Defaults, cancellationToken);
        return new PlatformAlertSettingsView(settings.ReminderHours, settings.HourlyCap, settings.RecoveryNotificationsEnabled, settings.UpdatedAt);
    }

    public async Task<PlatformAlertSettingsView> UpdateAsync(PlatformAlertSettingsCommand command, UserId actor, CancellationToken cancellationToken)
    {
        var current = await store.GetSettingsAsync(Defaults, cancellationToken);
        var settings = await store.UpdateSettingsAsync(
            command.ReminderHours ?? current.ReminderHours,
            command.HourlyCap ?? current.HourlyCap,
            command.RecoveryNotificationsEnabled ?? current.RecoveryNotificationsEnabled,
            actor, time.GetUtcNow(), cancellationToken);
        return new PlatformAlertSettingsView(settings.ReminderHours, settings.HourlyCap, settings.RecoveryNotificationsEnabled, settings.UpdatedAt);
    }

    private PlatformAlertSettingsDefaults Defaults => new(options.ReminderHours, options.AlertHourlyCap, options.RecoveryNotificationsEnabled);
}

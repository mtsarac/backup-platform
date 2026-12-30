using BackupPlatform.Application.Backups;
using BackupPlatform.Infrastructure.Backups;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupPlatform.Infrastructure.Scheduling;

public static class SchedulingServiceCollectionExtensions
{
    public static IServiceCollection AddBackupScheduling(this IServiceCollection services)
    {
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("Backups:Scheduling").Get<BackupSchedulingOptions>() ?? new BackupSchedulingOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.AddScoped<IBackupScheduleStore, PostgreSqlBackupScheduleStore>();
        services.AddScoped<IBackupSchedulePlatformStore, PostgreSqlBackupSchedulePlatformStore>();
        services.AddScoped<BackupScheduleService>();
        services.AddHostedService<BackupSchedulerRuntime>();
        return services;
    }
}

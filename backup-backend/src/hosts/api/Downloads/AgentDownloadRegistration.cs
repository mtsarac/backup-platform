using BackupPlatform.Application.Downloads;

namespace BackupPlatform.Api.Downloads;

public static class AgentDownloadRegistration
{
    public static IServiceCollection AddAgentDownloads(this IServiceCollection services)
    {
        services.AddSingleton<AgentDownloadSpool>();
        services.AddSingleton<DirectDownloadSignals>();
        services.AddScoped<AgentDownloadSource>();
        services.AddScoped<IAgentDownloadSource>(provider => provider.GetRequiredService<AgentDownloadSource>());
        return services;
    }
}

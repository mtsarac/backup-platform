using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BackupPlatform.Agent.Host;

internal static class AgentPlatformHosting
{
    public static IServiceCollection AddAgentPlatformHosting(this IServiceCollection services, string? instance)
    {
        ArgumentNullException.ThrowIfNull(services);
        var serviceName = AgentInstance.WindowsServiceName(instance);
#if AGENT_PLATFORM_WINDOWS
        services.AddWindowsService(options => options.ServiceName = serviceName);
        services.Configure<Microsoft.Extensions.Logging.EventLog.EventLogSettings>(settings => settings.SourceName = serviceName);
#endif
        return services;
    }
}

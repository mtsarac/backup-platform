using BackupPlatform.Agent.Core.Discovery;
using BackupPlatform.Agent.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
#if AGENT_PLATFORM_LINUX
using BackupPlatform.Agent.Platform.Linux.Discovery;
#elif AGENT_PLATFORM_WINDOWS
using BackupPlatform.Agent.Platform.Windows.Discovery;
#endif

namespace BackupPlatform.Agent.Host;

internal static class AgentDiscoveryServiceCollectionExtensions
{
    public static IServiceCollection AddAgentDiscovery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
#if AGENT_PLATFORM_LINUX
        services.AddSingleton<IInstanceDetector, LinuxSystemdDetector>();
#elif AGENT_PLATFORM_WINDOWS
        services.AddSingleton<IInstanceDetector, WindowsSqlServerDetector>();
        services.AddSingleton<IInstanceDetector, WindowsPostgreSqlDetector>();
#endif
        services.AddSingleton<IDockerEngineTransport>(_ => new DockerEngineHttpTransport());
        services.AddSingleton<IInstanceDetector, DockerContainerDetector>();
        services.TryAddSingleton<IListenerProbe, LoopbackListenerProbe>();
        services.AddSingleton<DiscoveryScanner>();
        services.AddSingleton<IDiscoveryScanRunner, DiscoveryScanRunner>();
        return services;
    }
}

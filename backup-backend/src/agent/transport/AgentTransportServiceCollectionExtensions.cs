using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Discovery;
using BackupPlatform.Agent.Core.Restore;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Core.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupPlatform.Agent.Transport;

public static class AgentTransportServiceCollectionExtensions
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public static IServiceCollection AddAgentTransport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(static _ => AgentClientCertificateProvider.FromEnvironment());
        services.AddHttpClient<IAgentUpdateClient, HttpAgentUpdateClient>(client =>
            {
                client.Timeout = TimeSpan.FromMinutes(10);
                client.MaxResponseContentBufferSize = 65536;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IAgentBackendClient, HttpAgentBackendClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IBackupTaskClient, HttpBackupTaskClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IAgentCapabilityClient, HttpAgentCapabilityClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IAgentDiscoveryClient, HttpAgentDiscoveryClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IDatabaseCredentialClient, HttpDatabaseCredentialClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IDeleteReplicaTaskClient, HttpDeleteReplicaTaskClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IReplicaRepairTaskClient, HttpReplicaRepairTaskClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<ICapacityProbeTaskClient, HttpCapacityProbeTaskClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IFileBrowseTaskClient, HttpFileBrowseTaskClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IRestoreTaskClient, HttpRestoreTaskClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IDownloadTaskClient, HttpDownloadTaskClient>(client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient<IArtifactKeyClient, HttpArtifactKeyClient>(client =>
            {
                client.Timeout = RequestTimeout;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHttpClient(nameof(HttpTaskStorageProviderFactory), client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddKeyedSingleton<HttpClient>("presigned-storage", static (_, _) => new HttpClient(AgentOutboundGuard.CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan });
        services.AddTransient<ITaskStorageProviderFactory>(provider =>
        {
            var clients = provider.GetRequiredService<IHttpClientFactory>();
            return new HttpTaskStorageProviderFactory(
                clients.CreateClient(nameof(HttpTaskStorageProviderFactory)),
                provider.GetRequiredService<AgentBackendEndpoint>(),
                provider.GetRequiredService<IAgentCredentialStore>(),
                windowsSession: provider.GetService<BackupPlatform.StorageProviders.Abstractions.IWindowsNetworkSession>(),
                sftpNetwork: provider.GetService<BackupPlatform.StorageProviders.Sftp.SftpNetworkOptions>(),
                time: provider.GetRequiredService<TimeProvider>(),
                storageHttp: provider.GetRequiredKeyedService<HttpClient>("presigned-storage"));
        });
        services.AddHttpClient<IRetainedUploadAborter, HttpRetainedUploadAborter>(client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.TryAddSingleton<IAgentPushChannel>(static provider => new SignalRAgentPushChannel(
            provider.GetRequiredService<AgentBackendEndpoint>(),
            provider.GetRequiredService<AgentBackoff>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>(),
            certificates: provider.GetRequiredService<AgentClientCertificateProvider>()));
        return services;
    }
}

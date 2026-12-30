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
        services.AddAgentHttpClient<IAgentUpdateClient, HttpAgentUpdateClient>(TimeSpan.FromMinutes(10), 65536);
        services.AddAgentHttpClient<IAgentBackendClient, HttpAgentBackendClient>(RequestTimeout);
        services.AddAgentHttpClient<IBackupTaskClient, HttpBackupTaskClient>(RequestTimeout);
        services.AddAgentHttpClient<IAgentCapabilityClient, HttpAgentCapabilityClient>(RequestTimeout);
        services.AddAgentHttpClient<IAgentDiscoveryClient, HttpAgentDiscoveryClient>(RequestTimeout);
        services.AddAgentHttpClient<IDatabaseCredentialClient, HttpDatabaseCredentialClient>(RequestTimeout);
        services.AddAgentHttpClient<IDeleteReplicaTaskClient, HttpDeleteReplicaTaskClient>(RequestTimeout);
        services.AddAgentHttpClient<IReplicaRepairTaskClient, HttpReplicaRepairTaskClient>(RequestTimeout);
        services.AddAgentHttpClient<ICapacityProbeTaskClient, HttpCapacityProbeTaskClient>(RequestTimeout);
        services.AddAgentHttpClient<IFileBrowseTaskClient, HttpFileBrowseTaskClient>(RequestTimeout);
        services.AddAgentHttpClient<IRestoreTaskClient, HttpRestoreTaskClient>(RequestTimeout);
        services.AddAgentHttpClient<IDownloadTaskClient, HttpDownloadTaskClient>(Timeout.InfiniteTimeSpan);
        services.AddAgentHttpClient<IArtifactKeyClient, HttpArtifactKeyClient>(RequestTimeout);
        services.AddHttpClient(nameof(HttpTaskStorageProviderFactory), client => ConfigureClient(client, Timeout.InfiniteTimeSpan)).UseAgentHandler();
        services.AddKeyedSingleton<HttpClient>("presigned-storage", static (_, _) => new HttpClient(AgentOutboundGuard.CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan });
        services.AddTransient<ITaskStorageProviderFactory>(provider =>
        {
            var clients = provider.GetRequiredService<IHttpClientFactory>();
            return new HttpTaskStorageProviderFactory(
                clients.CreateClient(nameof(HttpTaskStorageProviderFactory)),
                provider.GetRequiredService<AgentBackendEndpoint>(),
                provider.GetRequiredService<IAgentCredentialStore>(),
                sftpNetwork: provider.GetService<BackupPlatform.StorageProviders.Sftp.SftpNetworkOptions>(),
                smbNetwork: provider.GetService<BackupPlatform.StorageProviders.Smb.SmbNetworkOptions>(),
                ftpNetwork: provider.GetService<BackupPlatform.StorageProviders.Ftp.FtpNetworkOptions>(),
                time: provider.GetRequiredService<TimeProvider>(),
                storageHttp: provider.GetRequiredKeyedService<HttpClient>("presigned-storage"));
        });
        services.AddAgentHttpClient<IRetainedUploadAborter, HttpRetainedUploadAborter>(Timeout.InfiniteTimeSpan);
        services.TryAddSingleton<IAgentPushChannel>(static provider => new SignalRAgentPushChannel(
            provider.GetRequiredService<AgentBackendEndpoint>(),
            provider.GetRequiredService<AgentBackoff>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>(),
            certificates: provider.GetRequiredService<AgentClientCertificateProvider>()));
        return services;
    }

    private static void AddAgentHttpClient<TClient, TImplementation>(this IServiceCollection services, TimeSpan timeout, int maxResponseContentBufferSize = 1024 * 1024)
        where TClient : class where TImplementation : class, TClient
    {
        services.AddHttpClient<TClient, TImplementation>(client => ConfigureClient(client, timeout, maxResponseContentBufferSize)).UseAgentHandler();
    }

    private static void ConfigureClient(HttpClient client, TimeSpan timeout, int maxResponseContentBufferSize = 1024 * 1024)
    {
        client.Timeout = timeout;
        client.MaxResponseContentBufferSize = maxResponseContentBufferSize;
    }

    private static IHttpClientBuilder UseAgentHandler(this IHttpClientBuilder builder) =>
        builder.ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler).SetHandlerLifetime(TimeSpan.FromMinutes(2));
}

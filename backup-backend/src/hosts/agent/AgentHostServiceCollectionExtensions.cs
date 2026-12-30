using Microsoft.Extensions.Configuration;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Core.Restore;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Agent.Transport;
using BackupPlatform.BackupProviders.Abstractions.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BackupPlatform.Agent.Host;

public static class AgentHostServiceCollectionExtensions
{
    public static IServiceCollection AddAgentHost(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var readyFolders = AgentReadyFolders.From(configuration);
        if (readyFolders is not null) services.AddSingleton(readyFolders);
        services.AddOptions<AgentHostOptions>()
            .Bind(configuration.GetSection(AgentHostOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton(new BackupPlatform.Contracts.Flags.FeatureFlags(key => configuration.GetValue<bool?>($"Features:{key}")));
        services.AddSingleton<IValidateOptions<AgentHostOptions>, AgentHostOptionsValidator>();

        services.TryAddSingleton<TimeProvider>(static _ => new ServerAlignedTimeProvider(TimeProvider.System));
        services.AddSingleton(static provider => provider.GetRequiredService<IOptions<AgentHostOptions>>().Value.Connectivity);
        services.AddSingleton(static provider =>
        {
            var connectivity = provider.GetRequiredService<IOptions<AgentHostOptions>>().Value.Connectivity;
            return new AgentBackoff(connectivity.ReconnectBaseDelay, connectivity.ReconnectMaxDelay);
        });
        services.AddSingleton(static provider =>
            new AgentBackendEndpoint(new Uri(provider.GetRequiredService<IOptions<AgentHostOptions>>().Value.Backend.BaseUri!)));
        services.AddSingleton<IAgentCredentialStore>(static provider =>
            AgentCredentialStoreFactory.Create(provider.GetRequiredService<IOptions<AgentHostOptions>>().Value.CredentialStoreDirectory));
        services.AddSingleton(static _ => AgentSoftwareInfo.Detect(typeof(AgentHostServiceCollectionExtensions).Assembly));
        services.AddSingleton(static provider =>
        {
            var backup = provider.GetRequiredService<IConfiguration>().GetSection(AgentHostOptions.SectionName).GetSection(AgentBackupOptions.SectionName).Get<AgentBackupOptions>();
            return AgentCapabilityCatalog.Create(SqlServerEligibility.IsEligible(backup?.Staging, OperatingSystem.IsWindows(), SqlServerEligibility.IsWritableDirectory),
                provider.GetService<AgentReadyFolders>()?.Restore);
        });
        services.AddSingleton<ICapabilityRevisionSource, CatalogCapabilityRevisionSource>();

        services.AddAgentTransport();
        services.AddAgentBackupExecution(configuration);
        services.TryAddSingleton<IBackupTaskCredentialResolver, BackupTaskCredentialResolver>();
        services.AddSingleton(provider => new BackupTaskRequestFactory(
            provider.GetRequiredService<IBackupTaskCredentialResolver>(),
            provider.GetServices<StagingArea>(),
            provider.GetService<ITaskStorageProviderFactory>(),
            PacedUploads(provider),
            provider.GetService<LocalVolumes>(),
            UploadStallTimeout(provider)));
        services.AddSingleton<BackupTaskWorker>();
        services.AddSingleton(provider => new RestoreTaskRequestFactory(
            provider.GetRequiredService<IBackupTaskCredentialResolver>(),
            provider.GetServices<StagingArea>(),
            provider.GetService<ITaskStorageProviderFactory>(),
            provider.GetService<LocalVolumes>(),
            provider.GetService<IArtifactKeyClient>()));
        services.AddSingleton<RestoreTaskWorker>();
        services.AddSingleton<RestoreCleanupWorker>();
        services.TryAddSingleton<IDeleteReplicaProviderResolver, DeleteReplicaProviderResolver>();
        services.AddSingleton<DeleteReplicaTaskWorker>();
        services.AddSingleton<ReplicaRepairTaskWorker>();
        services.AddSingleton<DownloadTaskWorker>();
        services.AddSingleton(provider =>
        {
            var section = configuration.GetSection("Agent:Backup:Sftp");
            var bound = section.Get<BackupPlatform.StorageProviders.Sftp.SftpNetworkOptions>() ?? new BackupPlatform.StorageProviders.Sftp.SftpNetworkOptions();
            return section.GetSection("AllowedPrivateNetworks").Exists() ? bound
                : new BackupPlatform.StorageProviders.Sftp.SftpNetworkOptions([.. BackupPlatform.StorageProviders.Sftp.SftpNetworkOptions.AgentDefaultPrivateNetworks],
                    bound.ConnectionTimeout, bound.OperationTimeout, bound.TransferTimeout);
        });
        services.AddSingleton(provider =>
        {
            var section = configuration.GetSection("Agent:Backup:Smb");
            var bound = section.Get<BackupPlatform.StorageProviders.Smb.SmbNetworkOptions>() ?? new BackupPlatform.StorageProviders.Smb.SmbNetworkOptions();
            return section.GetSection("AllowedPrivateNetworks").Exists() ? bound
                : new BackupPlatform.StorageProviders.Smb.SmbNetworkOptions([.. BackupPlatform.StorageProviders.Smb.SmbNetworkOptions.AgentDefaultPrivateNetworks]);
        });
        services.AddSingleton(provider =>
        {
            var section = configuration.GetSection("Agent:Backup:Ftp");
            var bound = section.Get<BackupPlatform.StorageProviders.Ftp.FtpNetworkOptions>() ?? new BackupPlatform.StorageProviders.Ftp.FtpNetworkOptions();
            return section.GetSection("AllowedPrivateNetworks").Exists() ? bound
                : new BackupPlatform.StorageProviders.Ftp.FtpNetworkOptions([.. BackupPlatform.StorageProviders.Ftp.FtpNetworkOptions.AgentDefaultPrivateNetworks]);
        });
        services.AddSingleton<BackupPlatform.Contracts.Storage.IStorageCapacityProbeExecutor, Storage.SftpCapacityProbeExecutor>();
        services.AddSingleton<BackupPlatform.Contracts.Storage.IStorageCapacityProbeExecutor, Storage.SmbCapacityProbeExecutor>();
        services.AddSingleton<CapacityProbeTaskWorker>();
        services.AddHostedService<AgentCapacityTaskHostedService>();
        services.AddSingleton<IFileBrowseHandler, AgentFileBrowseHandler>();
        services.AddSingleton<FileBrowseTaskWorker>();
        services.AddHostedService<AgentFileBrowseTaskHostedService>();
        services.AddSingleton<IAgentTaskSink, AgentTaskDispatcher>();
        services.AddHostedService<AgentDeletionTaskHostedService>();
        services.AddHostedService<AgentRepairTaskHostedService>();
        services.AddHostedService<AgentBackupTaskHostedService>();
        services.AddHostedService<AgentRestoreTaskHostedService>();
        services.AddHostedService<AgentRestoreCleanupHostedService>();
        services.AddHostedService<AgentDownloadTaskHostedService>();
        services.AddAgentDiscovery();
        services.AddSingleton<AgentConnectivityService>();
        services.AddHostedService<AgentConnectivityWorker>();
        services.AddHttpClient<AgentCertificateRenewalService>(static client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
            .SetHandlerLifetime(TimeSpan.FromMinutes(2));
        services.AddHostedService(static provider => provider.GetRequiredService<AgentCertificateRenewalService>());
        services.AddAgentAutoUpdates(configuration);
        return services;
    }

    private static Func<BackupPlatform.Contracts.Backups.BackupTaskSnapshot, BackupPlatform.Agent.Core.Backup.IUploadBandwidth> PacedUploads(IServiceProvider provider)
    {
        var client = provider.GetRequiredService<IBackupTaskClient>();
        var identities = provider.GetRequiredService<IAgentCredentialStore>();
        var time = provider.GetRequiredService<TimeProvider>();
        return task => new UploadBandwidthGovernor(client, identities, task.AttemptId, task.LeaseToken, time);
    }

    private static TimeSpan? UploadStallTimeout(IServiceProvider provider)
    {
        var configured = provider.GetRequiredService<IOptions<AgentHostOptions>>().Value.Backup?.UploadStallTimeout;
        if (configured is { } value && value <= TimeSpan.Zero && value != Timeout.InfiniteTimeSpan)
            throw new InvalidOperationException("Agent:Backup:UploadStallTimeout must be positive.");
        return configured;
    }
}

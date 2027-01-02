using BackupPlatform.Agents.Platform;
using BackupPlatform.Application.Platform;
using BackupPlatform.Infrastructure.Platform;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Api.Quota;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.Api.Restores;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Discovery;
using BackupPlatform.Application.Restores;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Discovery;
using BackupPlatform.Infrastructure.Restores;
using BackupPlatform.Api.Downloads;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Infrastructure.Downloads;
using BackupPlatform.Agents;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Agents.Credentials;
using BackupPlatform.Agents.Enrollment;
using BackupPlatform.Agents.Management;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Identity;
using BackupPlatform.Api.Push;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Infrastructure.Agents;
using BackupPlatform.Infrastructure.Identity;
using BackupPlatform.Infrastructure.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Scheduling;
using BackupPlatform.ManagedService.Administration;
using BackupPlatform.ManagedService.Entitlement;
using BackupPlatform.Tenancy;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Secrets;
using BackupPlatform.Infrastructure.Storage;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.SecretProviders.DataProtection;
using BackupPlatform.Storage;
using BackupPlatform.Api.Notifications;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.Notifications;
using BackupPlatform.Notifications.Senders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BackupPlatform.Api.Security;

public static class SecurityServiceCollectionExtensions
{
    public static IServiceCollection AddPlatformSecurity(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, bool configureDataProtection = true)
    {
        services.AddHttpContextAccessor();
        services.AddOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>().PostConfigure<IConfiguration>((options, configuration) =>
        {
            options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor;
            options.ForwardLimit = null;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            options.KnownProxies.Add(System.Net.IPAddress.None);
            var configured = configuration.GetSection("Authentication:TrustedProxies");
            var entries = configured.GetChildren().Select(child => child.Value).Prepend(configured.Value)
                .SelectMany(value => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            foreach (var value in entries)
            {
                if (System.Net.IPAddress.TryParse(value, out var address))
                    options.KnownProxies.Add(address);
                else if (System.Net.IPNetwork.TryParse(value, out var network))
                    options.KnownIPNetworks.Add(network);
                else
                    throw new InvalidOperationException($"Authentication:TrustedProxies must contain IP addresses or CIDRs; invalid entry: {value}");
            }
        });
        services.AddOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>()
            .Configure<IHttpContextAccessor>((options, accessor) => options.SerializerOptions.Converters.Add(new NulFreeStringConverter(accessor)));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<AuditSealKeys>();
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<ILoginThrottle>(provider => provider.GetRequiredService<LoginThrottle>());
        services.AddSingleton<DbContextOptions<PlatformDbContext>>(CreateDatabaseOptions);
        services.AddSingleton<BackupPlatform.Infrastructure.Backups.BackupTransferLeaseService>();
        services.AddScoped<ITenantContext>(ResolveTenantContext);
        services.AddScoped<PlatformDbContext>();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddScoped<IIdentityStore, PostgreSqlIdentityStore>();
        services.AddHostedService<BackupPlatform.Api.Accounts.AccountDeletionWorker>();
        services.AddScoped<IUserAccessStore, PostgreSqlUserAccessStore>();
        services.AddScoped<ICentralAuthorizationService, PostgreSqlCentralAuthorizationService>();
        services.AddSingleton<PasswordHashService>();
        services.AddScoped<AuthenticationService>();
        services.AddScoped<AccountEmailService>();
        services.AddSingleton<BackupPlatform.Api.Notifications.AccountMailer>();
        services.AddSingleton<IAccountMailer>(provider => provider.GetRequiredService<BackupPlatform.Api.Notifications.AccountMailer>());
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Notifications.AccountMailer>());
        services.AddSingleton<BackupPlatform.Api.Notifications.SecurityNotificationMailWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Notifications.SecurityNotificationMailWorker>());
        services.AddScoped<PasskeyService>();
        services.AddScoped<TenantResolutionService>();
        services.AddScoped<IPlatformAdministrationStore, PostgreSqlPlatformAdministrationStore>();
        services.AddScoped<IDemoRequestStore, PostgreSqlDemoRequestStore>();
        services.AddScoped<ITenantPurgeService, PostgreSqlTenantPurgeService>();
        services.AddScoped<PlatformAdministrationService>();
        services.AddScoped<IPlatformAgentStore, PostgreSqlPlatformAgentStore>();
        services.AddScoped<PlatformAgentQueryService>();
        services.AddScoped<IManagedServiceStore, PostgreSqlManagedServiceStore>();
        services.AddScoped<IBackupDeletionStateStore>(provider => (PostgreSqlManagedServiceStore)provider.GetRequiredService<IManagedServiceStore>());
        services.AddSingleton(provider =>
        {
            var grace = provider.GetRequiredService<IConfiguration>().GetValue<TimeSpan?>("ManagedService:BackupDeletion:GracePeriod") ?? TimeSpan.FromDays(90);
            var environment = provider.GetRequiredService<IHostEnvironment>();
            if (grace <= TimeSpan.Zero || grace > TimeSpan.FromDays(90) ||
                (grace != TimeSpan.FromDays(90) && !environment.IsDevelopment() && !environment.IsEnvironment("Testing")))
                throw new InvalidOperationException("Backup deletion grace must be 90 days outside development and testing.");
            var section = provider.GetRequiredService<IConfiguration>().GetSection("ManagedService:BackupDeletion");
            return new BackupDeletionOptions(grace) { Enabled = section.GetValue("Enabled", true), Interval = section.GetValue<TimeSpan?>("Interval") ?? TimeSpan.FromMinutes(5) };
        });
        services.AddScoped<IBackupDeletionService, PostgreSqlBackupDeletionService>();
        services.AddSingleton<BackupPlatform.Api.Quota.BackupDeletionWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Quota.BackupDeletionWorker>());
        services.AddScoped<ITenantEntitlementReader, PostgreSqlTenantEntitlementReader>();
        services.AddScoped<ManagedServiceAdministrationService>();
        AddQuota(services);
        services.AddScoped<BrowserCookieEvents>();
        AddBrowserAuthentication(services);
        AddAgentSecurity(services);
        AddAgentConnectivity(services);
        services.AddScoped<IDiscoveryStore, PostgreSqlDiscoveryStore>();
        services.AddScoped<IDiscoveryPlatformStore, PostgreSqlDiscoveryPlatformStore>();
        services.AddSingleton<BackupPlatform.Application.Backups.IJobCredentialClaims, BackupPlatform.Infrastructure.Backups.PostgreSqlJobCredentialClaims>();
        services.AddSingleton<BackupPlatform.Application.Backups.IIdempotencyFingerprintKey, BackupPlatform.Api.Databases.IdempotencyFingerprintKey>();
        services.AddSingleton<BackupPlatform.Api.Databases.DatabaseCredentialVault>();
        services.AddSingleton<BackupPlatform.Api.Databases.JobCredentialSweepWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Databases.JobCredentialSweepWorker>());
        services.AddScoped<DiscoveryService>();
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("Backups").Get<BackupExecutionOptions>() ?? new BackupExecutionOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.AddScoped<IBackupRunStore, PostgreSqlBackupRunStore>();
        services.AddScoped<IBackupRunPlatformStore>(provider => new PostgreSqlBackupRunPlatformStore(
            provider.GetRequiredService<DbContextOptions<PlatformDbContext>>(),
            provider.GetRequiredService<QuotaOptions>().ReservationTimeToLive,
            provider.GetService<BackupExecutionOptions>(),
            metrics: provider.GetService<BackupPlatform.Application.Observability.PlatformMetrics>()));
        services.AddScoped<CentralUploadSessionStore>();
        services.AddSingleton<BackupPlatform.Api.Endpoints.CentralUploadFaults>();
        services.AddScoped<IBackupUiStore, PostgreSqlBackupUiStore>();
        services.AddScoped<IBackupHealthStore, PostgreSqlBackupHealthStore>();
        services.AddScoped<BackupHealthEvaluator>();
        services.AddScoped<ITenantWrapKeyStore, PostgreSqlTenantWrapKeyStore>();
        services.AddScoped<ITenantWrapKeyPlatformStore, PostgreSqlTenantWrapKeyPlatformStore>();
        services.AddScoped<ITenantRecoveryKeyStore, PostgreSqlTenantRecoveryKeyStore>();
        services.AddScoped<ITenantRecoveryKeyPlatformStore, PostgreSqlTenantRecoveryKeyPlatformStore>();
        services.TryAddSingleton<BackupPlatform.Api.Backups.PlatformMasterKeyService>();
        services.AddSingleton<BackupPlatform.Api.Setup.PlatformSetupService>();
        services.TryAddSingleton<IPlatformRecoveryKeyProvider>(provider => provider.GetRequiredService<BackupPlatform.Api.Backups.PlatformMasterKeyService>());
        services.AddScoped<BackupOrchestrator>();
        services.AddScoped<IUploadBandwidthStore, PostgreSqlUploadBandwidthStore>();
        services.AddScoped<IUploadBandwidthPlatformStore, PostgreSqlUploadBandwidthPlatformStore>();
        services.AddScoped<UploadBandwidthService>();
        services.AddHostedService<StaleBackupDetector>();
        services.AddSingleton<CentralUploadRecoveryWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<CentralUploadRecoveryWorker>());
        services.AddSingleton<BackupRetryWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupRetryWorker>());
        AddBackupRetention(services);
        AddStorageConnections(services, configuration, environment, configureDataProtection);
        AddRestores(services);
        AddNotifications(services);
        services.AddSingleton<InAppNotificationFanout>();
        services.AddHostedService(provider => provider.GetRequiredService<InAppNotificationFanout>());
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection(ShareRevocationOptions.SectionName).Get<ShareRevocationOptions>() ?? new ShareRevocationOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.TryAddSingleton<ActiveDownloadRegistry>();
        services.AddScoped<IDownloadStore, PostgreSqlDownloadStore>();
        services.AddScoped<IDownloadPlatformStore, PostgreSqlDownloadPlatformStore>();
        services.AddScoped<DownloadService>();
        services.AddScoped<DownloadStreamer>();
        services.TryAddSingleton(provider => new BackupPlatform.Api.Downloads.BackupArchiveIndexCache(
            timeProvider: provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<BackupPlatform.Api.Downloads.BackupArchiveLoadGate>();
        services.TryAddSingleton(provider => new BackupPlatform.Api.Downloads.BackupArchiveIndexService(
            provider.GetRequiredService<BackupPlatform.Api.Downloads.BackupArchiveIndexCache>(),
            provider.GetRequiredService<BackupPlatform.Api.Downloads.BackupArchiveLoadGate>(),
            provider.GetRequiredService<IServiceScopeFactory>()));
        services.TryAddSingleton(_ => new BackupPlatform.Api.Downloads.BackupSelectionRegistry());
        services.AddHostedService<DownloadExpiryWorker>();
        services.AddSingleton<ShareRevocationCancellationWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<ShareRevocationCancellationWorker>());
        services.AddAgentDownloads();
        services.AddSingleton<IBackupWorkSignal, AgentPushWorkSignal>();
        services.AddBackupScheduling();
        AddPolicies(services);
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "__Host-BackupPlatform.Antiforgery";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
            options.Cookie.Domain = null;
        });
        return services;
    }

    private static void AddStorageConnections(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, bool configureDataProtection)
    {
        services.AddSingleton(provider =>
        {
            var config = provider.GetRequiredService<IConfiguration>().GetSection("Backups:Sftp");
            var network = new BackupPlatform.StorageProviders.Sftp.SftpNetworkOptions
            {
                AllowedPrivateNetworks = config.GetSection("AllowedPrivateNetworks").Get<string[]>() ?? [],
                ConnectionTimeout = TimeSpan.FromSeconds(config.GetValue<int?>("ConnectionTimeoutSeconds") ?? 15),
                OperationTimeout = TimeSpan.FromSeconds(config.GetValue<int?>("OperationTimeoutSeconds") ?? 30),
                TransferTimeout = TimeSpan.FromSeconds(config.GetValue<int?>("TransferTimeoutSeconds") ?? 3600)
            };
            return new BackupPlatform.Api.Backups.SftpConnectionProviderFactory(network);
        });
        var dataProtection = services.AddDataProtection();
        if (configureDataProtection) DataProtectionKeyRing.Configure(dataProtection, configuration, environment);
        services.AddSingleton<IConfigureOptions<DataProtectionOptions>>(provider => new ConfigureOptions<DataProtectionOptions>(options =>
        {
            var applicationName = provider.GetRequiredService<IConfiguration>()["Secrets:DataProtection:ApplicationName"];
            if (!string.IsNullOrWhiteSpace(applicationName))
                options.ApplicationDiscriminator = applicationName;
        }));
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(provider => new ConfigureOptions<KeyManagementOptions>(options =>
        {
            var directory = provider.GetRequiredService<IConfiguration>()["Secrets:DataProtection:KeysDirectory"];
            if (!string.IsNullOrWhiteSpace(directory))
            {
                options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(directory), provider.GetRequiredService<ILoggerFactory>());
            }
        }));
        services.TryAddSingleton<IStorageProviderCatalog>(_ => StorageProviderCatalog.BuiltIn());
        services.TryAddSingleton<ISecretCiphertextRepository, PostgreSqlSecretCiphertextRepository>();
        services.TryAddSingleton<ISecretStore, DataProtectionSecretStore>();
        services.TryAddSingleton<ISecretProvider>(provider => provider.GetRequiredService<ISecretStore>());
        services.AddScoped<IStorageConnectionStore, PostgreSqlStorageConnectionStore>();
        services.AddScoped<IStorageConnectionPlatformStore, PostgreSqlStorageConnectionPlatformStore>();
        services.TryAddScoped<IAccessGrantAuditor, AccessGrantAuditor>();
        services.TryAddScoped<S3UploadGrantStore>();
        services.TryAddScoped<S3MultipartGrantClient>();
        services.TryAddScoped<TerminalTransferCleanup>();
        services.AddScoped<IStorageConnectionTester>(provider => new CentralConnectionTester(provider.GetRequiredService<IBackupStorageResolver>()));
        services.AddScoped<IStorageConnectionTester>(_ => new AgentSideConnectionTester(StorageProviderTypes.Local));
        services.AddScoped<IStorageConnectionTester>(provider =>
        {
            var factory = provider.GetRequiredService<BackupPlatform.Api.Backups.SftpConnectionProviderFactory>();
            return new ProviderRoundTripConnectionTester(StorageProviderTypes.Sftp, (connection, secrets) => factory.Create(connection, secrets));
        });
        services.AddSingleton(provider =>
        {
            var config = provider.GetRequiredService<IConfiguration>().GetSection("Backups:Smb");
            return new BackupPlatform.StorageProviders.Smb.SmbNetworkOptions(config.GetSection("AllowedPrivateNetworks").Get<string[]>() ?? []);
        });
        services.AddSingleton<BackupPlatform.Api.Backups.NetworkStorageConnectionProviderFactory>();
        services.AddSingleton(provider =>
        {
            var config = provider.GetRequiredService<IConfiguration>().GetSection("Backups:S3");
            return new BackupPlatform.StorageProviders.S3.S3NetworkPolicy(config.GetSection("AllowedPrivateNetworks").Get<string[]>() ?? [],
                TimeSpan.FromSeconds(config.GetValue<int?>("ConnectionTimeoutSeconds") ?? 10));
        });
        services.AddHttpClient("network-storage", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<BackupPlatform.StorageProviders.S3.S3NetworkPolicy>().CreateHandler())
            .RemoveAllLoggers();
        services.AddScoped<IStorageConnectionTester>(provider =>
            new ProviderRoundTripConnectionTester(StorageProviderTypes.Smb,
                (connection, secrets) => provider.GetRequiredService<BackupPlatform.Api.Backups.NetworkStorageConnectionProviderFactory>().Create(connection, secrets)));
        services.AddSingleton(provider =>
        {
            var config = provider.GetRequiredService<IConfiguration>().GetSection("Backups:Ftp");
            return new BackupPlatform.StorageProviders.Ftp.FtpNetworkOptions(config.GetSection("AllowedPrivateNetworks").Get<string[]>() ?? []);
        });
        services.AddScoped<IStorageConnectionTester>(provider =>
            new ProviderRoundTripConnectionTester(StorageProviderTypes.Ftp,
                (connection, secrets) => provider.GetRequiredService<BackupPlatform.Api.Backups.NetworkStorageConnectionProviderFactory>().Create(connection, secrets)));
        services.AddScoped<IStorageConnectionTester>(provider =>
            new S3ConnectionTester((connection, secrets) =>
                provider.GetRequiredService<BackupPlatform.Api.Backups.NetworkStorageConnectionProviderFactory>().Create(connection, secrets)));
        services.AddHttpClient();
        services.AddHttpClient("google-drive", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddSingleton(provider =>
        {
            var config = provider.GetRequiredService<IConfiguration>().GetSection(BackupPlatform.Api.Backups.GoogleDrivePlatformOptions.SectionName);
            return Microsoft.Extensions.Options.Options.Create(config.Get<BackupPlatform.Api.Backups.GoogleDrivePlatformOptions>() ?? new());
        });
        services.TryAddSingleton<BackupPlatform.StorageProviders.GoogleDrive.IGoogleDriveFileCatalog>(provider =>
            new BackupPlatform.Api.Backups.EfGoogleDriveFileCatalog(
                provider.GetRequiredService<Microsoft.EntityFrameworkCore.DbContextOptions<PlatformDbContext>>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider =>
        {
            var http = provider.GetService<HttpClient>() ?? provider.GetRequiredService<IHttpClientFactory>().CreateClient("google-drive");
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<BackupPlatform.Api.Backups.GoogleDrivePlatformOptions>>();
            var catalog = provider.GetRequiredService<BackupPlatform.StorageProviders.GoogleDrive.IGoogleDriveFileCatalog>();
            var secretStore = provider.GetRequiredService<ISecretStore>();
            var dbOptions = provider.GetRequiredService<Microsoft.EntityFrameworkCore.DbContextOptions<PlatformDbContext>>();
            return new BackupPlatform.Api.Backups.GoogleDriveConnectionProviderFactory(http, options, catalog, secretStore, dbOptions,
                provider.GetRequiredService<ILogger<BackupPlatform.Api.Backups.GoogleDriveConnectionProviderFactory>>());
        });
        services.AddScoped(provider =>
        {
            var http = provider.GetService<HttpClient>() ?? provider.GetRequiredService<IHttpClientFactory>().CreateClient("google-drive");
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<BackupPlatform.Api.Backups.GoogleDrivePlatformOptions>>();
            var dbOptions = provider.GetRequiredService<Microsoft.EntityFrameworkCore.DbContextOptions<PlatformDbContext>>();
            var secretStore = provider.GetRequiredService<ISecretStore>();
            var time = provider.GetRequiredService<TimeProvider>();
            var logger = provider.GetRequiredService<ILogger<BackupPlatform.Api.Backups.GoogleDriveOAuthService>>();
            return new BackupPlatform.Api.Backups.GoogleDriveOAuthService(http, options, dbOptions, secretStore, time, logger);
        });
        services.AddScoped<IStorageConnectionTester>(provider =>
        {
            var factory = provider.GetRequiredService<BackupPlatform.Api.Backups.GoogleDriveConnectionProviderFactory>();
            return new GoogleDriveConnectionTester((connection, secrets) =>
                factory.Create(connection, secrets, new BackupPlatform.StorageProviders.GoogleDrive.InMemoryGoogleDriveFileCatalog()));
        });
        services.AddScoped<StorageConnectionService>();
        services.AddScoped<BackupPlatform.Storage.IStorageCapacitySnapshotStore, BackupPlatform.Infrastructure.Storage.PostgreSqlStorageCapacitySnapshotStore>();
        services.AddScoped<BackupPlatform.Storage.IStorageCapacityTaskQueue, BackupPlatform.Infrastructure.Storage.PostgreSqlStorageCapacityTaskQueue>();
        services.AddScoped<BackupPlatform.Api.Backups.AgentCapacityProbeService>();
        services.AddSingleton<BackupPlatform.Api.Backups.FileBrowseStore>();
        services.TryAddSingleton(provider =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>().GetSection("Storage:Areas");
            var options = configuration.Get<BackupPlatform.Api.Storage.StorageAreaCatalogOptions>() ?? new BackupPlatform.Api.Storage.StorageAreaCatalogOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.TryAddSingleton<BackupPlatform.Api.Storage.StorageAreaCatalog>();
        services.TryAddSingleton<BackupPlatform.Api.Storage.IStorageAreaCatalog>(provider => provider.GetRequiredService<BackupPlatform.Api.Storage.StorageAreaCatalog>());
        services.TryAddSingleton<BackupPlatform.Application.Backups.IWorkspaceStorageResolver, BackupPlatform.Api.Storage.StorageAreaWorkspaceResolver>();
        services.TryAddScoped<BackupPlatform.Application.Platform.IWorkspacePlacement, BackupPlatform.Api.Storage.WorkspacePlacementService>();
        services.AddHostedService<BackupPlatform.Api.Storage.StorageAreaCatalogRefreshService>();
        services.TryAddSingleton(provider =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>().GetSection("Monitoring");
            var options = configuration.Get<BackupPlatform.Api.Monitoring.MonitoringOptions>() ?? new BackupPlatform.Api.Monitoring.MonitoringOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.AddScoped<BackupPlatform.Api.Monitoring.SystemStatusService>();
        services.TryAddSingleton<BackupPlatform.Api.Monitoring.IPublicHttpsCertificateObserver, BackupPlatform.Api.Monitoring.PublicHttpsCertificateObserver>();
        services.AddScoped<BackupPlatform.Api.Monitoring.IPlatformStatusSnapshotSource>(provider => provider.GetRequiredService<BackupPlatform.Api.Monitoring.SystemStatusService>());
        services.AddScoped<BackupPlatform.Application.Monitoring.IPlatformAlertStore, BackupPlatform.Infrastructure.Notifications.PostgreSqlPlatformAlertStore>();
        services.AddScoped<BackupPlatform.Api.Monitoring.PlatformAlertService>();
        services.AddScoped<BackupPlatform.Api.Monitoring.PlatformAlertMailer>();
        services.AddScoped<BackupPlatform.Api.Monitoring.IPlatformAlertSender, BackupPlatform.Api.Monitoring.PlatformAlertEmailSender>();
        services.AddScoped<BackupPlatform.Api.Monitoring.IPlatformAlertSender, BackupPlatform.Api.Monitoring.PlatformAlertWebhookSender>();
        services.AddScoped<BackupPlatform.Api.Monitoring.PlatformAlertDeliveryProcessor>();
        services.AddSingleton<BackupPlatform.Api.Monitoring.PlatformAlertSweepWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Monitoring.PlatformAlertSweepWorker>());
        services.AddHostedService(provider => new BackupPlatform.Api.Monitoring.PlatformAlertDeliveryWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<BackupPlatform.Api.Monitoring.MonitoringOptions>(),
            BackupPlatform.Domain.Monitoring.PlatformAlertDelivery.EmailTransport,
            provider.GetRequiredService<ILogger<BackupPlatform.Api.Monitoring.PlatformAlertDeliveryWorker>>()));
        services.AddHostedService(provider => new BackupPlatform.Api.Monitoring.PlatformAlertDeliveryWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<BackupPlatform.Api.Monitoring.MonitoringOptions>(),
            BackupPlatform.Domain.Monitoring.PlatformAlertDelivery.WebhookTransport,
            provider.GetRequiredService<ILogger<BackupPlatform.Api.Monitoring.PlatformAlertDeliveryWorker>>()));
        services.TryAddSingleton(provider =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>().GetSection("Storage:Move");
            var options = configuration.Get<BackupPlatform.Api.Storage.WorkspaceMoveOptions>() ?? new BackupPlatform.Api.Storage.WorkspaceMoveOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.TryAddSingleton<BackupPlatform.Api.Storage.WorkspaceOperationGate>();
        services.TryAddSingleton<BackupPlatform.Application.Storage.IWorkspaceOperationGate>(provider =>
            provider.GetRequiredService<BackupPlatform.Api.Storage.WorkspaceOperationGate>());
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Storage.WorkspaceOperationGate>());
        services.AddScoped<BackupPlatform.Api.Storage.WorkspaceMoveEngine>();
        services.AddHostedService<BackupPlatform.Api.Storage.WorkspaceMoveWorker>();
        services.AddScoped<BackupPlatform.Api.Storage.StorageAreaAdministrationService>();
        services.TryAddSingleton<BackupPlatform.Api.Storage.StorageAreaFolderPolicy>();
        services.TryAddSingleton<BackupPlatform.Api.Storage.StorageAreaMountedFolderDiscovery>();
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<BackupPlatform.Api.Backups.BackupStorageOptions>();
            var storages = provider.GetRequiredService<IBackupStorageResolver>();
            var catalog = provider.GetRequiredService<BackupPlatform.Api.Storage.IStorageAreaCatalog>();
            return new BackupPlatform.Api.Backups.CentralStorageCapacityClient(options, storages,
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<BackupPlatform.Api.Backups.CentralStorageCapacityClient>>(),
                areas: () => catalog.Areas.Select(BackupPlatform.Api.Backups.CentralStorageAreas.CapacityRoot).ToList());
        });
        services.AddScoped<BackupPlatform.Storage.IPlatformStorageCapacityClient>(provider => provider.GetRequiredService<BackupPlatform.Api.Backups.CentralStorageCapacityClient>());
        services.AddScoped<BackupPlatform.Storage.IGoogleDriveCapacityClient>(provider =>
        {
            var http = provider.GetService<HttpClient>() ?? provider.GetRequiredService<IHttpClientFactory>().CreateClient("google-drive");
            var factory = provider.GetRequiredService<BackupPlatform.Api.Backups.GoogleDriveConnectionProviderFactory>();
            var secrets = provider.GetRequiredService<ISecretProvider>();
            return new BackupPlatform.Api.Backups.GoogleDriveCapacityClient(http, factory, secrets);
        });
        services.AddScoped<BackupPlatform.Storage.StorageCapacityProbeService>();
        services.AddSingleton<BackupPlatform.Api.Storage.StorageCapacityPeriodicProbeWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Storage.StorageCapacityPeriodicProbeWorker>());
        services.AddSingleton<BackupPlatform.Application.Storage.IStorageCapacityProbeTrigger>(provider => provider.GetRequiredService<BackupPlatform.Api.Storage.StorageCapacityPeriodicProbeWorker>());
        services.TryAddSingleton(provider =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>().GetSection("Storage:ConnectionTest");
            var options = configuration.Get<BackupPlatform.Storage.StorageConnectionTestOptions>() ?? new BackupPlatform.Storage.StorageConnectionTestOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.AddSingleton<BackupPlatform.Api.Storage.StorageConnectionTestWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Storage.StorageConnectionTestWorker>());
    }

    private static void AddQuota(IServiceCollection services)
    {
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("ManagedService:Quota").Get<QuotaOptions>() ?? new QuotaOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.AddScoped<IStorageUsageService, PostgreSqlStorageUsageService>();
        services.AddScoped<IBackupAdmissionPolicy, PostgreSqlBackupAdmissionPolicy>();
        services.AddScoped<IQuotaPolicyStore, PostgreSqlQuotaPolicyStore>();
        services.AddScoped<QuotaPolicyAdministrationService>();
        services.AddSingleton<StorageUsageMaintenanceWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<StorageUsageMaintenanceWorker>());
    }


    private static DbContextOptions<PlatformDbContext> CreateDatabaseOptions(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var connectionString = PlatformConnectionString.ResolveRuntime(configuration);
        var builder = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connectionString);
        if (services.GetRequiredService<AuditSealKeys>().Interceptor is { } signing) builder.AddInterceptors(signing);
        return builder.Options;
    }

    private static void AddBackupRetention(IServiceCollection services)
    {
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("Backups:Retention").Get<BackupRetentionOptions>() ?? new BackupRetentionOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("Backups:Storage").Get<BackupStorageOptions>() ?? new BackupStorageOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.TryAddSingleton(provider => new BackupNodeIdentity(provider.GetRequiredService<BackupRetentionOptions>().ResolveNodeId()));
        services.TryAddSingleton<IBackupStorageResolver, ConfiguredBackupStorageResolver>();
        services.AddScoped<IBackupRetentionStore, PostgreSqlBackupRetentionStore>();
        services.AddScoped<IBackupRetentionPlatformStore, PostgreSqlBackupRetentionPlatformStore>();
        services.AddScoped<IAgentReplicaDeletionStore, PostgreSqlAgentReplicaDeletionStore>();
        services.AddScoped<AgentReplicaDeletionService>();
        services.AddSingleton<RetentionScanState>();
        services.AddScoped<IStoredObjectProbe, StorageObjectProbe>();
        services.AddScoped<IRetentionClock, DatabaseRetentionClock>();
        services.AddScoped<BackupRetentionService>();
        services.AddScoped<BackupStorageSweeper>();
        services.AddScoped<BackupArtifactService>();
        services.AddScoped<IBackupShareStore, PostgreSqlBackupShareStore>();
        services.AddScoped<IBackupSharePlatformStore, PostgreSqlBackupSharePlatformStore>();
        services.AddScoped<BackupShareService>();
        services.AddSingleton<AuditAndShareHistoryPruningWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<AuditAndShareHistoryPruningWorker>());
        services.AddScoped<IReplicaRepairStore, PostgreSqlReplicaRepairStore>();
        services.AddScoped<IReplicaRepairPlatformStore, PostgreSqlReplicaRepairPlatformStore>();
        services.AddScoped<IReplicaMissingReporter, PostgreSqlReplicaMissingReporter>();
        services.AddScoped<ReplicaRepairService>();
        services.AddSingleton<BackupPlatform.Api.Backups.AutomaticReplicaRepairWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupPlatform.Api.Backups.AutomaticReplicaRepairWorker>());
        services.AddSingleton<BackupRetentionWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BackupRetentionWorker>());
    }

    private static void AddRestores(IServiceCollection services)
    {
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("Restores").Get<RestoreExecutionOptions>() ?? new RestoreExecutionOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.AddScoped<IRestoreStore, PostgreSqlRestoreStore>();
        services.AddScoped<IRestorePointStore, PostgreSqlRestorePointStore>();
        services.AddScoped<RestorePointService>();
        services.AddScoped<IRestorePlanPrecheckStore, PostgreSqlRestorePlanPrecheckStore>();
        services.AddScoped<RestorePlanPrecheckService>();
        services.AddScoped<IRestorePlatformStore, PostgreSqlRestorePlatformStore>();
        services.AddScoped<RestoreService>();
        services.AddScoped<RestoreTargetsReader>();
        services.AddSingleton<StaleRestoreDetector>();
        services.AddHostedService(provider => provider.GetRequiredService<StaleRestoreDetector>());
    }

    private static void AddNotifications(IServiceCollection services)
    {
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("Notifications").Get<NotificationOptions>() ?? new NotificationOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.TryAddSingleton<NotificationNetworkGuard>();
        services.TryAddSingleton<NotificationHttpClient>(provider => new NotificationHttpClient(provider.GetRequiredService<NotificationNetworkGuard>()));
        services.AddScoped<INotificationStore, PostgreSqlNotificationStore>();
        services.AddScoped<INotificationObservationSource, PostgreSqlNotificationObservationSource>();
        services.AddScoped<NotificationEngine>();
        services.AddScoped<NotificationDeliveryProcessor>();
        services.AddScoped<NotificationAdministrationService>();
        services.AddScoped<NotificationTransportService>();
        services.AddSingleton<IRecipientTokens, DataProtectionRecipientTokens>();
        services.AddSingleton<RecipientLinkThrottle>();
        services.AddScoped<NotificationRecipientService>();
        services.AddScoped<INotificationSender, EmailNotificationSender>();
        services.AddScoped<INotificationSender, WebhookNotificationSender>();
        services.AddScoped<INotificationSender, SmsNotificationSender>();
        services.AddSingleton<ISmsProvider, GenericHttpSmsProvider>();
        services.AddSingleton<NotificationDetectionWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<NotificationDetectionWorker>());
        services.AddSingleton<NotificationDeliveryWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<NotificationDeliveryWorker>());
    }

    private static ITenantContext ResolveTenantContext(IServiceProvider services)
    {
        var context = services.GetRequiredService<IHttpContextAccessor>().HttpContext;
        if (context?.Features.Get<ResolvedTenantContext>() is { } tenantContext)
        {
            return tenantContext;
        }
        if (context?.GetEndpoint()?.Metadata.GetMetadata<TenantScopedEndpoint>() is not null)
        {
            throw new InvalidOperationException("Tenant-scoped services cannot be resolved before membership validation.");
        }
        return UnresolvedTenantContext.Instance;
    }

    private static void AddBrowserAuthentication(IServiceCollection services)
    {
        services.AddAuthentication(BrowserAuthentication.Scheme).AddCookie(BrowserAuthentication.Scheme, options =>
        {
            options.Cookie.Name = BrowserAuthentication.CookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
            options.Cookie.Domain = null;
            options.ExpireTimeSpan = TimeSpan.FromDays(31);
            options.SlidingExpiration = false;
            options.EventsType = typeof(BrowserCookieEvents);
        }).AddScheme<AgentAuthenticationOptions, AgentAuthenticationHandler>(AgentAuthentication.Scheme, _ => { });
    }

    private static void AddAgentSecurity(IServiceCollection services)
    {
        services.TryAddSingleton(new AgentSecurityOptions());
        services.AddScoped<IAgentEnrollmentStore, PostgreSqlAgentEnrollmentStore>();
        services.AddScoped<IPlatformAgentSettingsStore, PostgreSqlPlatformAgentSettingsStore>();
        services.AddScoped<IAgentRegistryStore, PostgreSqlAgentRegistryStore>();
        services.AddScoped<PlatformAgentSettingsService>();
        services.AddScoped<EnrollmentAdministrationService>();
        services.AddScoped<AgentEnrollmentService>();
        services.AddScoped<AgentCredentialService>();
        services.AddScoped<AgentManagementService>();
        services.AddScoped<ICurrentAgent, HttpCurrentAgent>();
    }

    private static void AddAgentConnectivity(IServiceCollection services)
    {
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("Agents:Connectivity").Get<AgentConnectivityOptions>()
                ?? new AgentConnectivityOptions();
            options.ThrowIfInvalid();
            return options;
        });
        services.AddSingleton<AgentProtocolGate>();
        services.AddScoped<IAgentConnectivityStore, PostgreSqlAgentConnectivityStore>();
        services.AddScoped<IAgentCapabilityStore, PostgreSqlAgentCapabilityStore>();
        services.AddScoped<AgentCapabilityService>();
        services.AddScoped<AgentConnectivityService>();
        services.AddScoped<AgentConnectivityQueryService>();
        services.AddScoped<ILocalAgentOwnership>(provider => provider.GetRequiredService<AgentConnectivityQueryService>());
        services.AddAgentRateLimiting();
        services.AddSingleton<AgentConnectionRegistry>();
        services.AddSingleton<IAgentPushDispatcher, SignalRAgentPushDispatcher>();
        services.AddHostedService<AgentConnectionAuditor>();
        services.AddSignalR(options =>
        {
            options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            options.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
            options.HandshakeTimeout = TimeSpan.FromSeconds(15);
            options.MaximumReceiveMessageSize = 4 * 1024;
            options.EnableDetailedErrors = false;
        });
        services.AddSingleton<IAgentUpdateManifestStore>(provider => new FileAgentUpdateManifestStore(
            provider.GetRequiredService<IConfiguration>()["AgentUpdates:PackagesDirectory"] ?? Path.Combine(AppContext.BaseDirectory, "agent-updates")));
    }

    private static void AddPolicies(IServiceCollection services)
    {
        services.AddScoped<IAuthorizationHandler, TenantAccessAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, PlatformAdminAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, ArtifactContentAuthorizationHandler>();
        services.AddAuthorization(options =>
        {
            var browserPolicy = new AuthorizationPolicyBuilder(BrowserAuthentication.Scheme).RequireAuthenticatedUser().Build();
            options.DefaultPolicy = browserPolicy;
            options.FallbackPolicy = browserPolicy;
            options.AddPolicy(AuthorizationPolicies.TenantAccess, policy =>
                policy.AddAuthenticationSchemes(BrowserAuthentication.Scheme).RequireAuthenticatedUser().AddRequirements(new TenantAccessRequirement()));
            options.AddPolicy(AuthorizationPolicies.PlatformAdmin, policy =>
                policy.AddAuthenticationSchemes(BrowserAuthentication.Scheme).RequireAuthenticatedUser().AddRequirements(new PlatformAdminRequirement()));
            options.AddPolicy(AuthorizationPolicies.ArtifactContentAccess, policy =>
                policy.AddAuthenticationSchemes(BrowserAuthentication.Scheme).RequireAuthenticatedUser().AddRequirements(new ArtifactContentRequirement()));
            options.AddPolicy(AuthorizationPolicies.Agent, policy =>
                policy.AddAuthenticationSchemes(AgentAuthentication.Scheme).RequireAuthenticatedUser());
        });
    }
}

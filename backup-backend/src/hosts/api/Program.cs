using BackupPlatform.Api.Endpoints;
using BackupPlatform.Api.Flags;
using BackupPlatform.Api.Health;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Api.Downloads;
using BackupPlatform.Api.Push;
using BackupPlatform.Api.Observability;
using BackupPlatform.Api.Security;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using System.Text.Json.Serialization.Metadata;

var isBootstrap = args.Contains("--bootstrap-user", StringComparer.Ordinal);
var isDocumentGeneration = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
var isServing = !isBootstrap && !isDocumentGeneration;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = isBootstrap ? args.Where(argument => argument != "--bootstrap-user").ToArray() : args,
    EnvironmentName = isDocumentGeneration ? Environments.Development : null
});
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
if (isDocumentGeneration) builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Platform"] = "Host=openapi-generation" });
builder.Services.AddOpenApi(options => options.AddSchemaTransformer((schema, context, _) =>
{
    if (context.JsonTypeInfo.Type == typeof(string) && schema.Type is null)
        schema.Type = context.JsonPropertyInfo is { IsGetNullable: true } ? JsonSchemaType.String | JsonSchemaType.Null : JsonSchemaType.String;
    if (context.JsonTypeInfo.Kind == JsonTypeInfoKind.Dictionary && context.JsonTypeInfo.Type.GetGenericArguments() is [_, var value] && value == typeof(string))
        schema.AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.String };
    if (schema.Type is { } type && (type & (JsonSchemaType.Integer | JsonSchemaType.Number)) != 0 && (type & JsonSchemaType.String) != 0)
    {
        schema.Type = type & ~JsonSchemaType.String;
        schema.Pattern = null;
    }
    if (schema.Type is { } arrayType && (arrayType & JsonSchemaType.Array) != 0 && schema.Items is null
        && context.JsonTypeInfo.Type.GetGenericArguments() is [var element] && element == typeof(string))
        schema.Items = new OpenApiSchema { Type = JsonSchemaType.String };
    return Task.CompletedTask;
}));
if (isServing)
    await DataProtectionKeyRing.ProvisionAsync(builder.Configuration, builder.Environment,
        cancellationToken => DataProtectionKeyRing.StoredSecretsExistAsync(PlatformConnectionString.ResolveRuntime(builder.Configuration), cancellationToken));
builder.Services.AddPlatformSecurity(builder.Configuration, builder.Environment, isServing);
builder.Services.AddPlatformMetrics();
builder.Services.AddHostedService<AgentLogRetentionWorker>();
var featureFlags = new FeatureFlags(key => builder.Configuration.GetValue<bool?>($"Features:{key}"));
builder.Services.AddSingleton(featureFlags);
builder.Services.AddSingleton(serviceProvider =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    return new HealthProbeSettings(
        PlatformConnectionString.ResolveRuntime(configuration),
        PlatformConnectionString.ResolveMigration(configuration));
});
builder.Services.AddScoped<ReadinessProbe>();
builder.Services.AddSingleton(serviceProvider => new StorageReadinessProbe(
    serviceProvider.GetRequiredService<BackupPlatform.Api.Storage.IStorageAreaCatalog>(),
    serviceProvider.GetRequiredService<BackupPlatform.Api.Backups.CentralStorageCapacityClient>().ProbeVolumes,
    serviceProvider.GetRequiredService<TimeProvider>(),
    serviceProvider.GetRequiredService<ILogger<StorageReadinessProbe>>()));
builder.Services.AddAgentCertificates(builder.Configuration);
if (builder.Configuration.GetValue<bool>("AgentSecurity:Mtls:Enabled"))
{
    builder.WebHost.ConfigureKestrel(server => server.ConfigureHttpsDefaults(https =>
    {
        https.ClientCertificateMode = Microsoft.AspNetCore.Server.Kestrel.Https.ClientCertificateMode.AllowCertificate;
        https.ClientCertificateValidation = (_, _, _) => true;
    }));
}

var app = builder.Build();
app.Configuration["ForwardedHeaders_Enabled"] = "false";
_ = app.Services.GetRequiredService<DbContextOptions<PlatformDbContext>>();
if (isServing)
    await DatabaseRuntimeRolePosture.ValidateAsync(PlatformConnectionString.ResolveRuntime(app.Configuration));
_ = app.Services.GetRequiredService<BackupPlatform.Notifications.NotificationOptions>();
_ = app.Services.GetRequiredService<BackupPlatform.Agents.Connectivity.AgentConnectivityOptions>();
_ = app.Services.GetRequiredService<BackupPlatform.Api.Monitoring.MonitoringOptions>();
_ = app.Services.GetRequiredService<BackupPlatform.Application.Backups.BackupExecutionOptions>();
_ = app.Services.GetRequiredService<BackupPlatform.Application.Backups.BackupSchedulingOptions>();
_ = app.Services.GetRequiredService<BackupPlatform.Application.Restores.RestoreExecutionOptions>();
_ = app.Services.GetRequiredService<BackupPlatform.Application.Downloads.ShareRevocationOptions>();
if (isServing)
{
    try
    {
        if (await app.Services.GetRequiredService<BackupPlatform.Application.Backups.IPlatformRecoveryKeyProvider>().GetAsync(CancellationToken.None) is null)
            app.Logger.LogWarning("platform_recovery_missing: the platform master key has not been created yet, so newly encrypted artifacts have no platform recovery recipient until a PlatformAdmin creates the recovery file.");
    }
    catch (BackupPlatform.SecretProviders.Abstractions.SecretUnavailableException)
    {
        app.Logger.LogError("platform_recovery_unavailable: the stored platform master key cannot be read, so encrypted backups are refused until it is readable.");
    }
}

if (isServing && app.Configuration.GetValue<bool>("AgentSecurity:Mtls:Enabled"))
{
    var issuerDirectory = app.Configuration[AgentIssuerProvisioning.DirectoryKey];
    if (!string.IsNullOrWhiteSpace(issuerDirectory))
        await AgentIssuerProvisioning.EnsureAsync(issuerDirectory, app.Configuration["AgentSecurity:Mtls:IssuerPfxPath"], Console.Out);
    _ = app.Services.GetRequiredService<AgentCertificateAuthority>();
}

if (isBootstrap)
{
    var bootstrapped = await BootstrapCommand.ExecuteAsync(app.Services);
    await app.DisposeAsync();
    return bootstrapped ? 0 : 1;
}

app.UsePlatformSecurity();
await app.UsePlatformMetricsAsync();
app.MapFeatureEndpoints();
app.MapHealthEndpoints();
app.MapAuthenticationEndpoints();
app.MapUserEndpoints();
app.MapAgentEndpoints();
app.MapAgentLogEndpoints();
app.MapAgentUpdateEndpoints();
app.MapAuditIntegrityEndpoint();
app.MapAgentAdministrationEndpoints();
app.MapDiscoveryEndpoints();
app.MapFileBrowseEndpoints();
app.MapDatabaseCredentialEndpoints();
app.MapPlatformEndpoints();
app.MapDemoRequestEndpoints();
app.MapManagedServicePlatformEndpoints();
app.MapQuotaEndpoints();
app.MapPlatformStorageAreaEndpoints();
app.MapPlatformStorageMoveEndpoints();
app.MapPlatformSystemStatusEndpoints();
app.MapStorageConnectionEndpoints();
app.MapLocalDiskEndpoints();
app.MapNotificationEndpoints();
app.MapNotificationRecipientEndpoints();
app.MapUserNotificationEndpoints();
app.MapBackupEndpoints();
app.MapBackupHealthEndpoints();
app.MapBackupArtifactEndpoints();
app.MapBackupShareEndpoints();
app.MapBackupTaskEndpoints();
app.MapReplicaRepairTaskEndpoints();
app.MapUploadBandwidthEndpoints();
app.MapRestoreEndpoints();
app.MapTenantMemberEndpoints();
app.MapRestoreTaskEndpoints();
app.MapDownloadEndpoints();
app.MapBackupFileBrowseEndpoints();
app.MapArtifactEncryptionEndpoints();
app.MapAgentDownloadEndpoints();
app.MapAgentStorageTransferEndpoints();
app.MapCentralUploadEndpoints();
app.MapCentralDownloadEndpoints();
app.MapAgentDistributionEndpoints();
app.MapHub<InAppNotificationHub>("/hubs/notifications").RequireAuthorization();
app.MapAgentHub();

app.Run();
return 0;

public partial class Program { }

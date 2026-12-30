using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Storage;

internal static class StorageConnectionProvisioner
{
    internal const string LegacyQuotaScope = "managed";

    public static async Task EnsureDefaultsAsync(PlatformDbContext context, TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var item in StorageConnectionDefaults.All)
        {
            await EnsureDefaultAsync(context, tenantId, item, now, cancellationToken);
        }
    }

    public static Task<int> EnsureDefaultAsync(
        PlatformDbContext context, TenantId tenantId, DefaultStorageConnection item, DateTimeOffset now, CancellationToken cancellationToken, bool enabled = true)
    {
        var at = now.ToUniversalTime();
        var ownership = item.Ownership.ToString();
        return context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO storage_connections ("Id", "TenantId", "Name", "NormalizedName", "ProviderType", "Ownership", "QuotaScope", "Enabled", "IsDefault",
                                             "ConfigurationJson", "SecretFieldNamesJson", "CreatedAt", "UpdatedAt")
            SELECT {Guid.NewGuid()}, t."Id", n."Name", lower(n."Name"), {item.ProviderType}, {ownership}, {LegacyQuotaScope}, {enabled}, true,
                   jsonb_build_object(), jsonb_build_array(), {at}, {at}
            FROM tenants t
            CROSS JOIN LATERAL (SELECT CASE WHEN EXISTS (SELECT 1 FROM storage_connections x WHERE x."TenantId" = t."Id" AND x."NormalizedName" = lower({item.Name}))
                                            THEN {item.Name} || ' (system)' ELSE {item.Name} END AS "Name") n
            WHERE t."Id" = {tenantId.Value}
              AND NOT EXISTS (SELECT 1 FROM storage_connections c WHERE c."TenantId" = t."Id" AND c."ProviderType" = {item.ProviderType})
            ON CONFLICT DO NOTHING
            """, cancellationToken);
    }

    public static async Task<StorageConnection?> ResolveDefaultAsync(
        PlatformDbContext context, TenantId tenantId, string providerType, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var found = await FindAsync();
        if (found is not null || StorageConnectionDefaults.For(providerType) is not { } item)
        {
            return found;
        }
        await EnsureDefaultAsync(context, tenantId, item, now, cancellationToken);
        return await FindAsync();

        async Task<StorageConnection?> FindAsync()
        {
            var candidates = await context.StorageConnections.AsNoTracking().Where(connection => connection.TenantId == tenantId && connection.ProviderType == providerType)
                .OrderByDescending(connection => connection.IsDefault).ThenBy(connection => connection.CreatedAt).ThenBy(connection => connection.Id).Take(2).ToListAsync(cancellationToken);
            return candidates.Count switch
            {
                0 => null,
                _ when candidates[0].IsDefault => candidates[0],
                1 => candidates[0],
                _ => null
            };
        }
    }
}

internal readonly record struct StorageTargetDecision(BackupConfiguration? Configuration, string? DenialCode)
{
    public bool Allowed => DenialCode is null;
}

internal static class StorageTargetGate
{
    public static async Task<StorageTargetDecision> ForNewRunAsync(
        PlatformDbContext context, TenantId tenantId, AgentId agentId, BackupConfiguration configuration, DateTimeOffset now, CancellationToken cancellationToken, FeatureFlags? flags = null)
    {
        if (!(flags?.IsEnabled(Features.Smb) ?? true) && configuration.Destinations.Any(destination => destination.StorageProvider == StorageProviderTypes.Smb))
            return new(null, BackupAdmissionDenialCodes.StorageConnectionUnavailable);
        var resolvedDestinations = new List<BackupDestination>();
        var effectiveDestinations = configuration.Destinations;

        if (!await SupportsMultiDestinationAsync(context, tenantId, agentId, cancellationToken))
        {
            return new(null, BackupAdmissionDenialCodes.AgentMultiDestinationUnsupported);
        }
        if (DatabaseEngines.IsValid(configuration.Engine) && !await SupportsCapabilityAsync(context, tenantId, agentId, configuration.Engine + ".backup.full", cancellationToken))
            return new(null, BackupAdmissionDenialCodes.AgentEngineUnsupported);
        if (configuration.EnforceThreeTwoOne && !await SupportsCapabilityAsync(context, tenantId, agentId, "backup.three-two-one", cancellationToken))
            return new(null, BackupAdmissionDenialCodes.DestinationCombinationUnsupported);
        bool? supportsDirect = null;
        foreach (var dest in effectiveDestinations)
        {
            StorageConnection? connection;
            if (dest.StorageConnectionId is { } id)
            {
                connection = await context.StorageConnections.AsNoTracking().SingleOrDefaultAsync(row => row.TenantId == tenantId && row.Id == id, cancellationToken);
                if (connection is null || connection.ProviderType != dest.StorageProvider)
                {
                    return new(null, BackupAdmissionDenialCodes.StorageConnectionUnavailable);
                }
            }
            else
            {
                connection = await StorageConnectionProvisioner.ResolveDefaultAsync(context, tenantId, dest.StorageProvider, now, cancellationToken);
                if (connection is null)
                {
                    return new(null, BackupAdmissionDenialCodes.StorageConnectionUnavailable);
                }
            }

            if (!connection.EffectiveEnabled)
            {
                return new(null, BackupAdmissionDenialCodes.StorageConnectionDisabled);
            }

            if (resolvedDestinations.Any(existing => existing.StorageProvider == dest.StorageProvider && existing.StorageConnectionId == connection.Id))
            {
                return new(null, BackupAdmissionDenialCodes.DestinationCombinationUnsupported);
            }
            var volume = connection.ProviderType == StorageProviderTypes.Local ? connection.Configuration.GetValueOrDefault("volume") : null;
            var isDirect = dest.StorageProvider == StorageProviderTypes.Local;
            if (dest.StorageProvider is StorageProviderTypes.Sftp or StorageProviderTypes.GoogleDrive or StorageProviderTypes.S3 or StorageProviderTypes.Smb)
            {
                supportsDirect ??= await SupportsDirectStorageAsync(context, tenantId, agentId, cancellationToken);
                isDirect = supportsDirect.Value;
                if (!isDirect && dest.StorageProvider is StorageProviderTypes.Sftp or StorageProviderTypes.GoogleDrive)
                    return new(null, BackupAdmissionDenialCodes.AgentDirectStorageUnsupported);
            }
            if (dest.StorageProvider == StorageProviderTypes.Central && !(flags?.IsEnabled(Features.MountedCentral) ?? true)
                && !await SupportsCapabilityAsync(context, tenantId, agentId, BackupPlatform.Contracts.Backups.BackupTaskProtocol.CentralUploadCapability, cancellationToken))
                return new(null, BackupAdmissionDenialCodes.AgentCentralUploadUnsupported);
            if (dest.StorageProvider is StorageProviderTypes.S3 or StorageProviderTypes.Smb
                && (!isDirect || !await SupportsCapabilityAsync(context, tenantId, agentId, $"storage.{dest.StorageProvider}", cancellationToken)))
                return new(null, BackupAdmissionDenialCodes.DestinationCombinationUnsupported);
            var media = connection.Configuration.GetValueOrDefault("mediaClass")
                ?? (connection.ProviderType is StorageProviderTypes.S3 or StorageProviderTypes.GoogleDrive ? "object-storage" : "disk");
            var site = connection.Configuration.GetValueOrDefault("site");
            resolvedDestinations.Add(dest with { StorageConnectionId = connection.Id, StorageTarget = volume, Direct = isDirect,
                MediaClass = media, Site = site,
                OffsiteVerified = site is not null && configuration.SourceSite is not null && site != configuration.SourceSite });
        }
        if (configuration.EnforceThreeTwoOne && (resolvedDestinations.Select(d => d.MediaClass).Distinct().Count() < 2
            || !resolvedDestinations.Any(d => d.OffsiteVerified)))
            return new(null, BackupAdmissionDenialCodes.ThreeTwoOneUnsatisfied);

        return new(configuration with { Destinations = resolvedDestinations }, null);
    }

    public static Task<bool> SupportsMultiDestinationAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, CancellationToken cancellationToken) =>
        context.AgentCapabilities.AsNoTracking().AnyAsync(record => record.TenantId == tenantId && record.AgentId == agentId
            && record.Identifier == BackupPlatform.Contracts.Backups.BackupTaskProtocol.MultiDestinationCapability
            && record.Support == BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, cancellationToken);

    public static Task<bool> SupportsDirectStorageAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, CancellationToken cancellationToken) =>
        context.AgentCapabilities.AsNoTracking().AnyAsync(record => record.TenantId == tenantId && record.AgentId == agentId
            && record.Identifier == BackupPlatform.Contracts.Backups.TaskStorageProtocol.DirectCapability
            && record.Support == BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, cancellationToken);

    private static Task<bool> SupportsCapabilityAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, string capability, CancellationToken cancellationToken) =>
        context.AgentCapabilities.AsNoTracking().AnyAsync(record => record.TenantId == tenantId && record.AgentId == agentId
            && record.Identifier == capability && record.Support == BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, cancellationToken);

    public static async Task<Guid> ForPublishAsync(
        PlatformDbContext context, TenantId tenantId, string replicaProvider, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var resolved = await StorageConnectionProvisioner.ResolveDefaultAsync(context, tenantId, replicaProvider, now, cancellationToken);
        if (resolved is null && StorageProviderTypes.IsValid(replicaProvider) && replicaProvider != StorageProviderTypes.Local)
        {
            await StorageConnectionProvisioner.EnsureDefaultAsync(
                context, tenantId, new DefaultStorageConnection(replicaProvider, replicaProvider, StorageOwnership.TenantManaged), now, cancellationToken, enabled: false);
            resolved = await StorageConnectionProvisioner.ResolveDefaultAsync(context, tenantId, replicaProvider, now, cancellationToken);
        }
        return resolved?.Id ?? throw new InvalidOperationException("No storage connection can hold this replica.");
    }

    public static async Task EnsureJobTargetAsync(PlatformDbContext context, TenantId tenantId, BackupConfiguration configuration, CancellationToken cancellationToken)
    {
        for (var i = 0; i < configuration.Destinations.Count; i++)
        {
            var dest = configuration.Destinations[i];
            if (dest.StorageConnectionId is not { } id)
            {
                continue;
            }
            var matches = await context.StorageConnections.AsNoTracking()
                .AnyAsync(row => row.TenantId == tenantId && row.Id == id && row.ProviderType == dest.StorageProvider, cancellationToken);
            if (!matches)
            {
                throw new InvalidBackupJobException($"configuration.destinations[{i}].storageConnectionId", "invalid_value");
            }
        }
    }
}

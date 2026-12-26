using System.Text.RegularExpressions;

namespace BackupPlatform.ArchitectureTests;

public sealed class PlatformOperationsContextTests
{
    private static readonly string[] Allowed =
    [
        "core/infrastructure/Agents/PostgreSqlAgentCapabilityStore.cs",
        "core/infrastructure/Agents/PostgreSqlAgentConnectivityStore.cs",
        "core/infrastructure/Agents/PostgreSqlAgentEnrollmentStore.cs",
        "core/infrastructure/Agents/PostgreSqlAgentRegistryStore.cs",
        "core/infrastructure/Agents/PostgreSqlPlatformAgentSettingsStore.cs",
        "core/infrastructure/Agents/PostgreSqlPlatformAgentStore.cs",
        "core/infrastructure/Backups/BackupCapacityLedger.cs",
        "core/infrastructure/Backups/BackupTransferLease.cs",
        "core/infrastructure/Backups/PostgreSqlAgentReplicaDeletionStore.cs",
        "core/infrastructure/Backups/PostgreSqlBackupHealthPlatformStore.cs",
        "core/infrastructure/Backups/PostgreSqlBackupRetentionPlatformStore.cs",
        "core/infrastructure/Backups/DatabaseRetentionClock.cs",
        "core/infrastructure/Backups/PostgreSqlBackupRunPlatformStore.cs",
        "core/infrastructure/Backups/PostgreSqlBackupSchedulePlatformStore.cs",
        "core/infrastructure/Backups/PostgreSqlBackupSharePlatformStore.cs",
        "core/infrastructure/Backups/PostgreSqlJobCredentialClaims.cs",
        "core/infrastructure/Backups/PostgreSqlReplicaMissingReporter.cs",
        "core/infrastructure/Backups/PostgreSqlReplicaRepairPlatformStore.cs",
        "core/infrastructure/Backups/PostgreSqlReplicaRepairStore.cs",
        "core/infrastructure/Backups/PostgreSqlTenantRecoveryKeyPlatformStore.cs",
        "core/infrastructure/Backups/PostgreSqlTenantWrapKeyPlatformStore.cs",
        "core/infrastructure/Backups/PostgreSqlUploadBandwidthPlatformStore.cs",
        "core/infrastructure/Backups/StoredLogins.cs",
        "core/infrastructure/Discovery/PostgreSqlDiscoveryPlatformStore.cs",
        "core/infrastructure/Downloads/PostgreSqlDownloadPlatformStore.cs",
        "core/infrastructure/Identity/PostgreSqlIdentityStore.cs",
        "core/infrastructure/Identity/PostgreSqlUserAccessStore.cs",
        "core/infrastructure/Identity/UserBootstrapper.cs",
        "core/infrastructure/ManagedService/CentralUploadSessionStore.cs",
        "core/infrastructure/ManagedService/PostgreSqlBackupAdmissionPolicy.cs",
        "core/infrastructure/ManagedService/PostgreSqlBackupDeletionService.cs",
        "core/infrastructure/ManagedService/PostgreSqlManagedServiceStore.cs",
        "core/infrastructure/ManagedService/PostgreSqlQuotaPolicyStore.cs",
        "core/infrastructure/ManagedService/PostgreSqlStorageUsageService.cs",
        "core/infrastructure/ManagedService/PostgreSqlTenantEntitlementReader.cs",
        "core/infrastructure/Notifications/PostgreSqlNotificationObservationSource.cs",
        "core/infrastructure/Notifications/PostgreSqlPlatformAlertStore.cs",
        "core/infrastructure/Notifications/PostgreSqlNotificationStore.cs",
        "core/infrastructure/Persistence/PlatformDbContext.cs",
        "core/infrastructure/Persistence/PlatformOperationsDbContext.cs",
        "core/infrastructure/Platform/PostgreSqlDemoRequestStore.cs",
        "core/infrastructure/Platform/PostgreSqlPlatformAdministrationStore.cs",
        "core/infrastructure/Platform/PostgreSqlTenantPurgeService.cs",
        "core/infrastructure/Restores/PostgreSqlRestorePlatformStore.cs",
        "core/infrastructure/Scheduling/SchedulingServiceCollectionExtensions.cs",
        "core/infrastructure/Secrets/PostgreSqlSecretCiphertextRepository.cs",
        "core/infrastructure/Storage/PostgreSqlStorageCapacitySnapshotStore.cs",
        "core/infrastructure/Storage/PostgreSqlStorageCapacityTaskQueue.cs",
        "core/infrastructure/Storage/PostgreSqlStorageConnectionPlatformStore.cs",
        "core/infrastructure/Tenancy/PostgreSqlCentralAuthorizationService.cs",
        "hosts/api/Backups/EfGoogleDriveFileCatalog.cs",
        "hosts/api/Backups/CentralUploadRecoveryWorker.cs",
        "hosts/api/Backups/GoogleDriveOAuthService.cs",
        "hosts/api/Backups/GoogleDriveRefreshSession.cs",
        "hosts/api/Backups/PostgreSqlGoogleDriveStagingStore.cs",
        "hosts/api/Backups/StorageSecretReauthorizationMarker.cs",
        "hosts/api/Databases/IdempotencyFingerprintKey.cs",
        "hosts/api/Downloads/ShareRevocationCancellationWorker.cs",
        "hosts/api/Endpoints/AgentLogRetentionWorker.cs",
        "hosts/api/Endpoints/AuditIntegrityEndpoint.cs",
        "hosts/api/Endpoints/UserNotificationEndpoints.cs",
        "hosts/api/Notifications/SecurityNotificationMailWorker.cs",
        "hosts/api/Observability/HeartbeatAgeGauges.cs",
        "hosts/api/Push/InAppNotificationFanout.cs",
        "hosts/api/Security/LoginThrottle.cs",
        "hosts/api/Storage/AccessGrantAuditor.cs",
        "hosts/api/Storage/S3UploadGrantStore.cs",
        "hosts/api/Storage/StorageAreaAdministration.cs",
        "hosts/api/Storage/StorageAreaAssignment.cs",
        "hosts/api/Storage/StorageAreaCatalog.cs",
        "hosts/api/Storage/StorageCapacityPeriodicProbeWorker.cs",
        "hosts/api/Storage/StorageConnectionTestWorker.cs",
        "hosts/api/Storage/WorkspaceOperationGate.cs",
        "hosts/api/Storage/WorkspaceMoveEngine.cs",
        "hosts/api/Storage/WorkspaceMoveWorker.cs",
    ];

    private static readonly string[] CompanionAllowed =
    [
        "core/infrastructure/Backups/BackupShareQueries.cs",
        "core/infrastructure/Backups/PostgreSqlBackupShareStore.cs",
        "core/infrastructure/Discovery/DiscoveryStoreCore.cs",
        "core/infrastructure/Persistence/PlatformDbContext.cs",
        "core/infrastructure/Storage/StorageConnectionStoreCore.cs",
    ];

    private static bool UsesCompanion(string source) =>
        source.Contains("PlatformCompanion", StringComparison.Ordinal)
        || source.Contains("PlatformSide", StringComparison.Ordinal);

    private static bool IsUnauthorizedCompanionAccess(string file, string source) =>
        UsesCompanion(source) && !CompanionAllowed.Contains(file, StringComparer.Ordinal);

    [Fact]
    public void OnlyAllowListedFilesAccessThePlatformCompanion()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        Assert.True(Directory.Exists(root), $"Source directory not found: {root}");
        var users = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(file => (File: Path.GetRelativePath(root, file).Replace('\\', '/'), Source: File.ReadAllText(file)))
            .Where(item => UsesCompanion(item.Source)).ToArray();

        Assert.Empty(users.Where(item => IsUnauthorizedCompanionAccess(item.File, item.Source)).Select(item => item.File));
        Assert.Empty(CompanionAllowed.Except(users.Select(item => item.File)));
    }

    [Theory]
    [InlineData("var platform = context.PlatformCompanion();")]
    [InlineData("var platform = context.PlatformSide();")]
    public void CompanionAccessIsDetectedWithoutNamingThePlatformContext(string source)
    {
        Assert.True(IsUnauthorizedCompanionAccess("core/infrastructure/Backups/TenantStore.cs", source));
    }

    [Fact]
    public void OnlyAllowListedFilesOpenTheUnfilteredPlatformContext()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        Assert.True(Directory.Exists(root), $"Source directory not found: {root}");
        var users = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && File.ReadAllText(file).Contains("PlatformOperationsDbContext", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();

        Assert.Empty(users.Except(Allowed));
        Assert.Empty(Allowed.Except(users));
    }

    private const string SettingsFile = "core/infrastructure/Persistence/DatabaseSessionSettings.cs";
    private const string FactoryFile = "core/infrastructure/Persistence/PlatformDbContextFactory.cs";

    private static bool TouchesSessionSettings(string source) =>
        source.Contains("set_config", StringComparison.OrdinalIgnoreCase) && source.Contains("app.", StringComparison.Ordinal)
        || source.Contains("app.tenant_id", StringComparison.OrdinalIgnoreCase)
        || source.Contains("app.platform_operation", StringComparison.OrdinalIgnoreCase)
        || Regex.IsMatch(source, @"DatabaseSessionSettings\.(TenantId|PlatformOperation|MigrationConnectionOptions)\b");

    private static bool DeclaresAContext(string source) =>
        Regex.IsMatch(source, @"\bclass\s+\w+[^{;]*:\s*PlatformDbContext\b");

    [Fact]
    public void OnlyThePlatformOperationsContextDerivesFromTheTenantContext()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        Assert.True(Directory.Exists(root), $"Source directory not found: {root}");
        var derived = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && DeclaresAContext(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .ToArray();

        Assert.Equal(["core/infrastructure/Persistence/PlatformOperationsDbContext.cs"], derived);
    }

    [Theory]
    [InlineData("internal sealed class Shortcut : PlatformDbContext { }")]
    [InlineData("internal sealed class Shortcut(DbContextOptions<PlatformDbContext> options) : PlatformDbContext(options);")]
    public void ANewBypassingContextIsDetected(string source) => Assert.True(DeclaresAContext(source));

    [Fact]
    public void OnlyTheSessionSettingsFileSetsTheTenantIdentityOrThePlatformBypass()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        Assert.True(Directory.Exists(root), $"Source directory not found: {root}");
        var users = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(file => (file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".sql", StringComparison.Ordinal))
                && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && TouchesSessionSettings(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();

        Assert.Equal([SettingsFile, FactoryFile], users);
    }

    [Fact]
    public void OnlyTheContextAndTheFactoryUseThePlatformMigrationContext()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        Assert.True(Directory.Exists(root), $"Source directory not found: {root}");
        var users = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && Regex.IsMatch(File.ReadAllText(file), @"\b(ForPlatformOperations|CreateMigrationContext|MigrationOptions)\b"))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["core/infrastructure/Persistence/PlatformDbContext.cs", FactoryFile], users);
    }

    [Theory]
    [InlineData("SELECT set_config('app.platform_operation', 'on', true)")]
    [InlineData("SET LOCAL app.platform_operation = 'on'")]
    [InlineData("SET app.tenant_id = '00000000-0000-0000-0000-000000000000'")]
    [InlineData("$\"SELECT set_config('{DatabaseSessionSettings.PlatformOperation}', 'on', true)\"")]
    public void ANewSetterIsDetected(string source) => Assert.True(TouchesSessionSettings(source));
}

using Microsoft.EntityFrameworkCore.Storage;
using System.Reflection;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Agents.Credentials;
using BackupPlatform.Agents.Enrollment;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Discovery;
using BackupPlatform.Domain.Downloads;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Storage;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.ManagedService.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Persistence;

public class PlatformDbContext : DbContext
{
    private readonly DbContextOptions<PlatformDbContext> _options;
    private readonly TenantId? _tenantId;
    private readonly bool _platformOperations;
    private List<AuditEvent>? _deferredAudit;
    private PlatformOperationsDbContext? _companion;

    public PlatformDbContext(DbContextOptions<PlatformDbContext> options, ITenantContext tenantContext)
        : base(options)
    {
        ArgumentNullException.ThrowIfNull(tenantContext);
        _options = options;
        _tenantId = tenantContext.TenantId;
        Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
    }

    private protected PlatformDbContext(DbContextOptions<PlatformDbContext> options) : base(options)
    {
        _options = options;
        _platformOperations = true;
        Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
    }

    public static PlatformDbContext ForTenant(DbContextOptions<PlatformDbContext> options, ITenantContext tenant, TenantId? expected = null)
    {
        if (tenant.TenantId is not { } id)
        {
            throw new InvalidOperationException("Tenant data needs a resolved tenant; platform and agent work belongs to the platform-operations stores.");
        }
        if (expected is { } other && other != id)
        {
            throw new InvalidOperationException("The operation names a tenant other than the one of the request.");
        }
        return new PlatformDbContext(options, tenant);
    }

    internal static PlatformDbContext ForPlatformOperations(DbContextOptions<PlatformDbContext> options) => new(options);

    internal TenantId? CurrentTenantId => _tenantId;
    private Guid CurrentTenantGuid => _tenantId?.Value ?? Guid.Empty;
    internal bool IsPlatformOperations => _platformOperations;
    private protected TenantId? SharedTenantId { get; init; }
    private protected UserId? SharedUserId { get; init; }
    internal (TenantId? Tenant, bool PlatformOperation, UserId? User) SessionScope =>
        SharedUserId is { } user ? (null, false, user)
        : SharedTenantId is { } shared ? (shared, false, null)
        : (_tenantId, _platformOperations, null);

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.AddInterceptors(DatabaseSessionSettings.Interceptors);

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<User> Users => Set<User>();
    public DbSet<TenantMembership> TenantMemberships => Set<TenantMembership>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<TenantAgentEnrollmentPolicy> TenantAgentEnrollmentPolicies => Set<TenantAgentEnrollmentPolicy>();
    public DbSet<PlatformAgentSettings> PlatformAgentSettings => Set<PlatformAgentSettings>();
    public DbSet<EnrollmentToken> EnrollmentTokens => Set<EnrollmentToken>();
    public DbSet<AgentCredential> AgentCredentials => Set<AgentCredential>();
    public DbSet<AgentConnectivityRecord> AgentConnectivity => Set<AgentConnectivityRecord>();
    public DbSet<AgentCapabilityRecord> AgentCapabilities => Set<AgentCapabilityRecord>();
    public DbSet<PasswordCredential> PasswordCredentials => Set<PasswordCredential>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<KnownSignIn> KnownSignIns => Set<KnownSignIn>();
    public DbSet<AccountEmailToken> AccountEmailTokens => Set<AccountEmailToken>();
    public DbSet<LoginThrottleEntry> LoginThrottleEntries => Set<LoginThrottleEntry>();
    public DbSet<TotpCredential> TotpCredentials => Set<TotpCredential>();
    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();
    public DbSet<PasskeyCredential> PasskeyCredentials => Set<PasskeyCredential>();
    public DbSet<PasskeyChallenge> PasskeyChallenges => Set<PasskeyChallenge>();
    public DbSet<BackupJob> BackupJobs => Set<BackupJob>();
    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();
    public DbSet<BackupRunAttempt> BackupRunAttempts => Set<BackupRunAttempt>();
    public DbSet<BackupArtifact> BackupArtifacts => Set<BackupArtifact>();
    public DbSet<BackupChain> BackupChains => Set<BackupChain>();
    public DbSet<BackupCapacityCounter> BackupCapacityCounters => Set<BackupCapacityCounter>();
    public DbSet<BackupCapacityReservation> BackupCapacityReservations => Set<BackupCapacityReservation>();
    public DbSet<BackupDeletionRecord> BackupDeletionRecords => Set<BackupDeletionRecord>();
    public DbSet<BackupReplica> BackupReplicas => Set<BackupReplica>();
    public DbSet<BackupDestinationOutcome> BackupDestinationOutcomes => Set<BackupDestinationOutcome>();
    public DbSet<ReplicaRepairOperation> ReplicaRepairOperations => Set<ReplicaRepairOperation>();
    public DbSet<ReplicaRepairRefusal> ReplicaRepairRefusals => Set<ReplicaRepairRefusal>();
    public DbSet<TenantWrapKey> TenantWrapKeys => Set<TenantWrapKey>();
    public DbSet<TenantRecoveryKey> TenantRecoveryKeys => Set<TenantRecoveryKey>();
    public DbSet<BackupLifecycleFact> BackupLifecycleFacts => Set<BackupLifecycleFact>();
    public DbSet<BackupScheduleOccurrence> BackupScheduleOccurrences => Set<BackupScheduleOccurrence>();
    public DbSet<RestoreOperation> RestoreOperations => Set<RestoreOperation>();
    public DbSet<RestoreAttempt> RestoreAttempts => Set<RestoreAttempt>();
    public DbSet<RestoreReplicaPin> RestoreReplicaPins => Set<RestoreReplicaPin>();
    public DbSet<RestorePart> RestoreParts => Set<RestorePart>();
    public DbSet<RestorePlanPrecheck> RestorePlanPrechecks => Set<RestorePlanPrecheck>();
    public DbSet<DownloadSession> DownloadSessions => Set<DownloadSession>();
    public DbSet<BackupShare> BackupShares => Set<BackupShare>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<PlatformAuditRetentionSettings> PlatformAuditRetentionSettings => Set<PlatformAuditRetentionSettings>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<TenantSubscription> TenantSubscriptions => Set<TenantSubscription>();
    public DbSet<QuotaPolicy> QuotaPolicies => Set<QuotaPolicy>();
    public DbSet<TenantStorageUsage> TenantStorageUsages => Set<TenantStorageUsage>();
    public DbSet<QuotaReservation> QuotaReservations => Set<QuotaReservation>();
    public DbSet<StorageConnection> StorageConnections => Set<StorageConnection>();
    public DbSet<StorageArea> StorageAreas => Set<StorageArea>();
    public DbSet<WorkspaceStorageBinding> WorkspaceStorageBindings => Set<WorkspaceStorageBinding>();
    public DbSet<WorkspaceFence> WorkspaceFences => Set<WorkspaceFence>();
    public DbSet<WorkspaceMove> WorkspaceMoves => Set<WorkspaceMove>();
    public DbSet<StorageCapacitySnapshot> StorageCapacitySnapshots => Set<StorageCapacitySnapshot>();
    public DbSet<StorageCapacityTask> StorageCapacityTasks => Set<StorageCapacityTask>();
    public DbSet<GoogleDriveOAuthState> GoogleDriveOAuthStates => Set<GoogleDriveOAuthState>();
    public DbSet<GoogleDriveFileMetadata> GoogleDriveFileMetadata => Set<GoogleDriveFileMetadata>();
    public DbSet<GoogleDriveStagingReservation> GoogleDriveStagingReservations => Set<GoogleDriveStagingReservation>();
    public DbSet<BackupStorageCleanup> BackupStorageCleanups => Set<BackupStorageCleanup>();
    public DbSet<UploadBandwidthLimit> UploadBandwidthLimits => Set<UploadBandwidthLimit>();
    public DbSet<UploadBandwidthGrant> UploadBandwidthGrants => Set<UploadBandwidthGrant>();
    public DbSet<BandwidthProfile> BandwidthProfiles => Set<BandwidthProfile>();
    public DbSet<TransferScheduleWindow> TransferScheduleWindows => Set<TransferScheduleWindow>();
    public DbSet<BandwidthProfileAssignment> BandwidthProfileAssignments => Set<BandwidthProfileAssignment>();
    public DbSet<BackupTransferLease> BackupTransferLeases => Set<BackupTransferLease>();
    public DbSet<NotificationChannel> NotificationChannels => Set<NotificationChannel>();
    public DbSet<NotificationPolicy> NotificationPolicies => Set<NotificationPolicy>();
    public DbSet<NotificationCondition> NotificationConditions => Set<NotificationCondition>();
    public DbSet<NotificationEvent> NotificationEvents => Set<NotificationEvent>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();
    public DbSet<DemoRequest> DemoRequests => Set<DemoRequest>();
    public DbSet<DemoRequestEmailOptIn> DemoRequestEmailOptIns => Set<DemoRequestEmailOptIn>();
    public DbSet<NotificationTransportSettings> NotificationTransports => Set<NotificationTransportSettings>();
    public DbSet<PlatformAlertCondition> PlatformAlertConditions => Set<PlatformAlertCondition>();
    public DbSet<PlatformAlertDelivery> PlatformAlertDeliveries => Set<PlatformAlertDelivery>();
    public DbSet<PlatformAlertSettings> PlatformAlertSettings => Set<PlatformAlertSettings>();
    public DbSet<PlatformFailedRunDigestState> PlatformFailedRunDigestState => Set<PlatformFailedRunDigestState>();
    public DbSet<PlatformFailedRunDigestEntry> PlatformFailedRunDigestEntries => Set<PlatformFailedRunDigestEntry>();
    public DbSet<DiscoveryAgentState> DiscoveryAgentStates => Set<DiscoveryAgentState>();
    public DbSet<DiscoveredInstance> DiscoveredInstances => Set<DiscoveredInstance>();
    public DbSet<DiscoveredDatabase> DiscoveredDatabases => Set<DiscoveredDatabase>();

    public PlatformOperationsDbContext PlatformCompanion()
    {
        if (_platformOperations || CurrentTenantId is null)
        {
            throw new InvalidOperationException("Only a tenant context has a platform-operations companion.");
        }
        var transaction = Database.CurrentTransaction
            ?? throw new InvalidOperationException("The platform-operations companion joins the business transaction, which must be open.");
        if (_companion is null)
        {
            _companion = PlatformOperationsDbContext.CreateSharing(_options, Database.GetDbConnection(), CurrentTenantId);
            _companion.Database.UseTransaction(transaction.GetDbTransaction());
        }
        return _companion;
    }

    internal DbContextOptions<PlatformDbContext> Options => _options;

    internal PlatformDbContext PlatformSide() => _platformOperations ? this : PlatformCompanion();

    public void RecordAudit(AuditEvent auditEvent)
    {
        if (_platformOperations)
        {
            AuditEvents.Add(auditEvent);
            return;
        }
        if (CurrentTenantId is null || auditEvent.TenantId != CurrentTenantId)
        {
            throw new InvalidOperationException("A tenant context records audit events of its own tenant only.");
        }
        (_deferredAudit ??= []).Add(auditEvent);
    }

    public IQueryable<UserId> TenantAdminIds(TenantId? tenantId) =>
        from membership in TenantMemberships
        join user in Users on membership.UserId equals user.Id
        where membership.TenantId == tenantId && user.Role == UserRole.UserAdmin
        select user.Id;

    public IQueryable<UserNotification> VisibleUserNotifications(UserId userId) =>
        from item in UserNotifications
        join notificationEvent in NotificationEvents on item.EventId equals notificationEvent.Id
        where item.UserId == userId && (notificationEvent.TenantId == null
            || Users.Any(user => user.Id == userId && user.Role == UserRole.PlatformAdmin)
            || TenantMemberships.Any(membership => membership.UserId == userId && membership.TenantId == notificationEvent.TenantId))
        select item;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PlatformDbContext).Assembly);
        TextFold.RegisterWith(modelBuilder);
        modelBuilder.Entity<Tenant>().HasQueryFilter(tenant =>
            IsPlatformOperations || (CurrentTenantId != null && tenant.Id == CurrentTenantId));
        modelBuilder.Entity<AuditEvent>().HasQueryFilter(audit =>
            IsPlatformOperations || (CurrentTenantId != null && audit.TenantId == CurrentTenantId));
        modelBuilder.Entity<NotificationEvent>().HasQueryFilter(notification =>
            IsPlatformOperations || (CurrentTenantId != null && notification.TenantId == CurrentTenantId));
        modelBuilder.Entity<UserNotification>().HasQueryFilter(_ => IsPlatformOperations);
        modelBuilder.Entity<PlatformFailedRunDigestEntry>().HasQueryFilter(_ => IsPlatformOperations);
        modelBuilder.Entity<BackupDeletionRecord>().HasQueryFilter(record =>
            IsPlatformOperations || (CurrentTenantId != null && record.TenantId == CurrentTenantGuid));
        modelBuilder.Entity<BackupCapacityCounter>().HasQueryFilter(counter =>
            IsPlatformOperations || (CurrentTenantId != null && counter.TenantId == CurrentTenantGuid));
        var configureFilter = typeof(PlatformDbContext).GetMethod(nameof(ConfigureTenantFilter), BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType))
            {
                configureFilter.MakeGenericMethod(entityType.ClrType).Invoke(this, [modelBuilder]);
            }
        }
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (entityType.FindPrimaryKey() is null || entityType.GetTableName() is not { } table) continue;
            var entry = MappedTableInventory.For(table);
            if (entry.Access == MappedTableAccess.SharedPlatform)
            {
                if (typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType))
                    throw new InvalidOperationException($"Tenant-owned table \"{table}\" is classified as shared platform-only.");
                continue;
            }
            if (entry.Access == MappedTableAccess.TenantPolicy && entityType.FindProperty("TenantId") is null)
                throw new InvalidOperationException($"Tenant-policy table \"{table}\" has no tenant identifier.");
        }
    }

    private void ConfigureTenantFilter<TEntity>(ModelBuilder modelBuilder) where TEntity : class, ITenantOwned
    {
        modelBuilder.Entity<TEntity>().HasQueryFilter(entity =>
            IsPlatformOperations || (CurrentTenantId != null && EF.Property<TenantId>(entity, nameof(ITenantOwned.TenantId)) == CurrentTenantId));
    }

    public override void Dispose()
    {
        _companion?.Dispose();
        base.Dispose();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_companion is not null)
        {
            await _companion.DisposeAsync();
        }
        await base.DisposeAsync();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyLegacyColumnDefaults();
        ValidateTrackedWrites();
        if (StorageUsageProjection.Capture(this) is not null || _deferredAudit is { Count: > 0 } || _companion is not null && _companion.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException("Replica and run lifecycle writes keep the storage usage projection current and tenant audit rows are written beside the save; both must use SaveChangesAsync.");
        }
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplyLegacyColumnDefaults();
        ValidateTrackedWrites();
        var projection = StorageUsageProjection.Capture(this);
        var audit = _deferredAudit is { Count: > 0 } ? _deferredAudit : null;
        var companionChanged = _companion is not null && _companion.ChangeTracker.HasChanges();
        if (projection is null && audit is null && !companionChanged)
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        await using var own = Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(cancellationToken) : null;
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (projection is not null)
        {
            await projection.ApplyAsync(this, cancellationToken);
        }
        if (audit is not null)
        {
            PlatformCompanion().AuditEvents.AddRange(audit);
            audit.Clear();
        }
        if (_companion is not null)
        {
            await _companion.SaveChangesAsync(cancellationToken);
        }
        if (own is not null)
        {
            await own.CommitAsync(cancellationToken);
        }
        return saved;
    }

    private void ApplyLegacyColumnDefaults()
    {
        foreach (var entry in ChangeTracker.Entries<StorageConnection>().Where(entry => entry.State == EntityState.Added))
        {
            entry.Property<string>("QuotaScope").CurrentValue ??= StorageConnectionProvisioner.LegacyQuotaScope;
        }
    }

    private void ValidateTrackedWrites()
    {
        ChangeTracker.DetectChanges();
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }
            if (entry.Entity is Agent agent && agent.Capabilities.Count != 0 && entry.State != EntityState.Deleted)
            {
                throw new InvalidOperationException("Agent.Capabilities is not persisted; nonempty capabilities cannot be saved with an agent (use the capability snapshot store).");
            }
            if (entry.Entity is ITenantOwned owned)
            {
                var originalTenantId = entry.Property(nameof(ITenantOwned.TenantId)).OriginalValue;
                if (entry.State != EntityState.Added && !Equals(originalTenantId, owned.TenantId))
                {
                    throw new InvalidOperationException("Tenant ownership cannot be changed.");
                }
                if (!IsPlatformOperations && (CurrentTenantId is null || owned.TenantId != CurrentTenantId))
                {
                    throw new InvalidOperationException("A matching trusted tenant context is required for tenant-owned writes.");
                }
            }
            if (!IsPlatformOperations && entry.Entity is Tenant tenant && (CurrentTenantId is null || tenant.Id != CurrentTenantId))
            {
                throw new InvalidOperationException("A matching trusted tenant context is required for tenant writes.");
            }
            if (!IsPlatformOperations && entry.Entity is PasswordCredential or UserSession or TotpCredential or RecoveryCode)
            {
                throw new InvalidOperationException("Authentication state writes require explicit identity infrastructure operations.");
            }
            if (!IsPlatformOperations && (entry.Entity is TenantAgentEnrollmentPolicy or AgentCredential or AgentConnectivityRecord or AgentCapabilityRecord || entry.Entity is BackupPlatform.Agents.Enrollment.PlatformAgentSettings))
            {
                throw new InvalidOperationException("Enrollment policy, agent credential, connectivity and capability writes require explicit platform operations.");
            }
            if (!IsPlatformOperations && entry.Entity is Plan or TenantSubscription or QuotaPolicy or TenantStorageUsage or QuotaReservation)
            {
                throw new InvalidOperationException("Plan, subscription and quota writes require explicit platform operations.");
            }
            if (entry.Entity is BackupReplica { StorageConnectionId: var connectionId } && connectionId == Guid.Empty && entry.State == EntityState.Added)
            {
                throw new InvalidOperationException("A replica must be assigned to a storage connection before it is saved.");
            }
            if (!IsPlatformOperations && entry.Entity is StorageConnection)
            {
                throw new InvalidOperationException("Storage connection writes require explicit platform operations.");
            }
            if (!IsPlatformOperations && entry.Entity is NotificationChannel or NotificationPolicy or NotificationCondition or NotificationEvent or NotificationDelivery or NotificationTransportSettings or UserNotification or BackupPlatform.Infrastructure.Persistence.Configurations.NotificationHistorySettings)
            {
                throw new InvalidOperationException("Notification writes require explicit platform operations.");
            }
            if (!IsPlatformOperations && entry.Entity is DiscoveryAgentState or DiscoveredInstance or DiscoveredDatabase)
            {
                throw new InvalidOperationException("Discovery inventory writes require explicit platform operations.");
            }
            if (!IsPlatformOperations && (entry.Entity is AuditEvent || entry.Entity is BackupPlatform.Domain.Audit.PlatformAuditRetentionSettings))
            {
                throw new InvalidOperationException("Audit events require explicit platform operations.");
            }
            if (entry.Entity is AuditEvent && entry.State != EntityState.Added)
            {
                throw new InvalidOperationException("Audit events are append-only.");
            }
        }
    }
}

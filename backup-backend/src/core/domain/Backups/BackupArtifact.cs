using BackupPlatform.Domain.Backups;
using System.Text.Json;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public sealed class BackupArtifact : ITenantOwned
{
    private IReadOnlyList<BackupReplica>? _replicaView;
    private readonly List<BackupReplica> _replicas = [];
    private bool _sealed;
    public const string PlainFormat = "v1-plain";
    public const string BpeFormat = "v2-bpe";
    private BackupArtifact() { TenantId = null!; SourceChecksum = null!; ArtifactChecksum = null!; ChecksumAlgorithm = null!; SourceMetadataJson = null!; AppliedOptionsJson = null!; Format = null!; }
    public BackupArtifact(Guid id, TenantId tenantId, Guid attemptId, long sizeBytes, string sourceChecksum,
        string artifactChecksum, string checksumAlgorithm, DateTimeOffset createdAt, string sourceMetadataJson, string appliedOptionsJson,
        string format = PlainFormat, string? encryptionKeyId = null, int? encryptionKeyVersion = null, string? encryptionWrappedDekBase64 = null, string? encryptionRecipientsJson = null,
        string backupType = BackupTypes.Full, BackupChainMetadata? chainMetadata = null)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(attemptId);
        ArgumentNullException.ThrowIfNull(tenantId);
        if (sizeBytes <= 0) throw new ArgumentException("An artifact must contain bytes.");
        BackupGuard.Checksum(sourceChecksum, checksumAlgorithm);
        BackupGuard.Checksum(artifactChecksum, checksumAlgorithm);
        ValidateMetadata(sourceMetadataJson);
        ValidateMetadata(appliedOptionsJson);
        if (!BackupTypes.IsKnown(backupType)) throw new ArgumentException("Unknown backup type.", nameof(backupType));
        ValidateEncryption(format, encryptionKeyId, encryptionKeyVersion, encryptionWrappedDekBase64, encryptionRecipientsJson);
        Id = id;
        TenantId = tenantId;
        AttemptId = attemptId;
        SizeBytes = sizeBytes;
        SourceChecksum = sourceChecksum.ToLowerInvariant();
        ArtifactChecksum = artifactChecksum.ToLowerInvariant();
        ChecksumAlgorithm = checksumAlgorithm;
        CreatedAt = BackupGuard.Timestamp(createdAt);
        SourceMetadataJson = sourceMetadataJson;
        AppliedOptionsJson = appliedOptionsJson;
        Format = format;
        BackupType = backupType;
        ChainMetadata = chainMetadata;
        if (chainMetadata is not null)
        {
            FirstLsn = chainMetadata.FirstLsn;
            LastLsn = chainMetadata.LastLsn;
            AnchorBaseLsn = chainMetadata.AnchorBaseLsn;
            DifferentialBaseLsn = chainMetadata.DifferentialBaseLsn;
            DatabaseFamilyId = chainMetadata.DatabaseFamilyId;
            RecoveryForkId = chainMetadata.RecoveryForkId;
            ForkPointLsn = chainMetadata.ForkPointLsn;
            BackupFinishedAt = chainMetadata.BackupFinishedAt;
            LastValidRestoreTime = chainMetadata.LastValidRestoreTime;
            RecoveryModel = chainMetadata.RecoveryModel;
            HasBulkLoggedData = chainMetadata.HasBulkLoggedData;
            IsCopyOnly = chainMetadata.IsCopyOnly;
            SourceDatabaseName = chainMetadata.DatabaseName;
            SourceUtcOffsetMinutes = chainMetadata.SourceUtcOffsetMinutes;
        }
        EncryptionKeyId = encryptionKeyId;
        EncryptionKeyVersion = encryptionKeyVersion;
        EncryptionWrappedDekBase64 = encryptionWrappedDekBase64;
        EncryptionRecipientsJson = encryptionRecipientsJson;
    }
    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public string BackupType { get; private set; } = BackupTypes.Full;
    public Guid? ChainId { get; private set; }
    public decimal? FirstLsn { get; private set; }
    public decimal? LastLsn { get; private set; }
    public decimal? AnchorBaseLsn { get; private set; }
    public decimal? DifferentialBaseLsn { get; private set; }
    public Guid? DatabaseFamilyId { get; private set; }
    public Guid? RecoveryForkId { get; private set; }
    public decimal? ForkPointLsn { get; private set; }
    public DateTimeOffset? BackupFinishedAt { get; private set; }
    public DateTimeOffset? LastValidRestoreTime { get; private set; }
    public string? RecoveryModel { get; private set; }
    public bool? HasBulkLoggedData { get; private set; }
    public bool? IsCopyOnly { get; private set; }
    public string? SourceDatabaseName { get; private set; }
    public int? SourceUtcOffsetMinutes { get; private set; }
    public BackupChainMetadata? ChainMetadata { get; private set; }
    public Guid AttemptId { get; private set; }
    public long SizeBytes { get; private set; }
    public string SourceChecksum { get; private set; }
    public string ArtifactChecksum { get; private set; }
    public string ChecksumAlgorithm { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string SourceMetadataJson { get; private set; }
    public string AppliedOptionsJson { get; private set; }
    public string Format { get; private set; }
    public string? EncryptionKeyId { get; private set; }
    public int? EncryptionKeyVersion { get; private set; }
    public string? EncryptionWrappedDekBase64 { get; private set; }
    public string? EncryptionRecipientsJson { get; private set; }
    public IReadOnlyList<BackupReplica> Replicas => _replicaView ??= _replicas.AsReadOnly();

    public void AttachToChain(Guid chainId)
    {
        if (ChainId is not null) throw new InvalidOperationException("The artifact already belongs to a chain.");
        BackupGuard.Id(chainId);
        ChainId = chainId;
    }
    public void AddReplica(BackupReplica replica)
    {
        ArgumentNullException.ThrowIfNull(replica);
        if (_sealed) throw new InvalidOperationException("Terminal artifact metadata is immutable.");
        if (replica.ArtifactId != Id || replica.TenantId != TenantId || replica.SizeBytes != SizeBytes ||
            replica.Checksum != ArtifactChecksum || replica.ChecksumAlgorithm != ChecksumAlgorithm ||
            _replicas.Any(existing => existing.StorageProvider == replica.StorageProvider && existing.StorageTarget == replica.StorageTarget && existing.Key == replica.Key) ||
            replica.VerificationState == "Verified" && replica.StorageConnectionId != Guid.Empty && _replicas.Any(existing => existing.VerificationState == "Verified" && existing.Status != BackupReplicaStatus.Deleted &&
                existing.StorageProvider == replica.StorageProvider && existing.StorageConnectionId == replica.StorageConnectionId))
            throw new ArgumentException("Replica does not match its artifact.");
        _replicas.Add(replica);
    }
    public void AddRepairedReplica(BackupReplica replica)
    {
        ArgumentNullException.ThrowIfNull(replica);
        if (!_sealed) throw new InvalidOperationException("Only a sealed artifact can accept a repaired replica.");
        if (replica.ArtifactId != Id || replica.TenantId != TenantId || replica.SizeBytes != SizeBytes ||
            replica.Checksum != ArtifactChecksum || replica.ChecksumAlgorithm != ChecksumAlgorithm)
            throw new ArgumentException("Replica does not match its artifact.");
        if (replica.VerificationState != "Verified")
            throw new ArgumentException("A repaired replica must be verified.");
        if (replica.StorageConnectionId != Guid.Empty && _replicas.Any(existing => existing.VerificationState == "Verified" && existing.Status != BackupReplicaStatus.Deleted &&
            existing.StorageProvider == replica.StorageProvider && existing.StorageConnectionId == replica.StorageConnectionId))
            throw new ArgumentException("Artifact already has a live verified replica for this destination.");

        var existingKeyIndex = _replicas.FindIndex(existing => existing.StorageProvider == replica.StorageProvider && existing.StorageTarget == replica.StorageTarget && existing.Key == replica.Key);
        if (existingKeyIndex >= 0)
        {
            var existing = _replicas[existingKeyIndex];
            if (existing.VerificationState == "Verified" && existing.Status != BackupReplicaStatus.Deleted)
                throw new ArgumentException("Artifact already has a live verified replica for this destination.");
            _replicas[existingKeyIndex] = replica;
        }
        else
        {
            _replicas.Add(replica);
        }
    }
    public void AddQuarantinedReplica(BackupReplica replica)
    {
        ArgumentNullException.ThrowIfNull(replica);
        if (!_sealed || replica.ArtifactId != Id || replica.TenantId != TenantId)
            throw new ArgumentException("Replica does not match a sealed artifact.");
        replica.Quarantine();
        _replicas.Add(replica);
    }

    public void AddOrphanReplica(BackupReplica replica, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(replica);
        if (!_sealed) throw new InvalidOperationException("Only a sealed artifact can accept an orphan replica.");
        if (replica.ArtifactId != Id || replica.TenantId != TenantId)
            throw new ArgumentException("Replica does not match its artifact.");
        if (replica.VerificationState == "Verified")
            throw new ArgumentException("An orphan replica cannot be verified.");

        var existingKeyIndex = _replicas.FindIndex(existing => existing.StorageProvider == replica.StorageProvider && existing.StorageTarget == replica.StorageTarget && existing.Key == replica.Key);
        if (existingKeyIndex >= 0)
        {
            var existing = _replicas[existingKeyIndex];
            if (existing.VerificationState != "Verified")
            {
                existing.ReopenOrphan(now);
            }
        }
        else
        {
            replica.RequestDelete(now, BackupDeleteReason.RetentionExpired, TimeSpan.Zero, null);
            _replicas.Add(replica);
        }
    }
    internal void Seal(DateTimeOffset acceptedAt, BackupRetentionPolicy retention)
    {
        ArgumentNullException.ThrowIfNull(retention);
        if (!_replicas.Any(replica => replica.VerificationState == "Verified"))
            throw new InvalidOperationException("A successful artifact requires a verified replica.");
        retention.Validate();
        AcceptedAt = BackupGuard.Timestamp(acceptedAt);
        RetentionExpiresAt = retention.ExpiresAt(AcceptedAt.Value);
        RetentionGracePeriod = retention.DeleteGracePeriod;
        _sealed = true;
        QueueOrphanCleanup(acceptedAt);
    }

    internal void SealOrphans(DateTimeOffset acceptedAt)
    {
        if (_replicas.Count == 0 || _replicas.Any(replica => replica.VerificationState == "Verified"))
            throw new ArgumentException("An unsuccessful artifact may only retain cleanup-bound unverified objects.");
        AcceptedAt = BackupGuard.Timestamp(acceptedAt);
        _sealed = true;
        QueueOrphanCleanup(acceptedAt);
    }

    internal void QueueOrphanCleanup(DateTimeOffset now)
    {
        foreach (var replica in _replicas.Where(replica => replica.VerificationState != "Verified"))
            replica.RequestDelete(now, BackupDeleteReason.RetentionExpired, TimeSpan.Zero, null);
    }

    public DateTimeOffset? AcceptedAt { get; private set; }
    public DateTimeOffset? RetentionExpiresAt { get; private set; }
    public TimeSpan RetentionGracePeriod { get; private set; } = TimeSpan.FromHours(24);
    public DateTimeOffset? RetentionPinnedAt { get; private set; }
    public DateTimeOffset? RetentionAppliedAt { get; private set; }

    public bool HasExpired(DateTimeOffset now) => RetentionExpiresAt is { } expires && expires <= now;

    public BackupArtifactState State =>
        _replicas.Any(replica => replica.Status == BackupReplicaStatus.Available && replica.VerificationState == "Verified") ? BackupArtifactState.Available
        : _replicas.Count > 0 && _replicas.All(replica => replica.Status == BackupReplicaStatus.Deleted) ? BackupArtifactState.Deleted
        : _replicas.Any(replica => replica.Status is BackupReplicaStatus.DeletePending or BackupReplicaStatus.Deleting or BackupReplicaStatus.DeleteFailed) ? BackupArtifactState.DeletePending
        : BackupArtifactState.Unverified;

    public int ApplyRetention(DateTimeOffset now, IReadOnlySet<Guid> approvedReplicaIds)
    {
        ArgumentNullException.ThrowIfNull(approvedReplicaIds);
        if (RetentionPinnedAt is not null) return 0;
        var moved = _replicas.Where(replica => replica.Status == BackupReplicaStatus.Available && replica.VerificationState == "Verified"
                && approvedReplicaIds.Contains(replica.Id)).ToList()
            .Count(replica => replica.RequestDelete(now, BackupDeleteReason.RetentionExpired, RetentionGracePeriod, null));
        if (!_replicas.Any(replica => replica.Status == BackupReplicaStatus.Available && replica.VerificationState == "Verified"))
            RetentionAppliedAt ??= BackupGuard.Timestamp(now);
        return moved;
    }

    public bool Withhold(Guid replicaId)
    {
        if (_replicas.SingleOrDefault(replica => replica.Id == replicaId) is not { } replica
            || !replica.CancelDelete() && !replica.RevokeUntouchedDispatch()) return false;
        RetentionAppliedAt = null;
        return true;
    }

    public bool ReturnWithheld(Guid replicaId)
    {
        if (_replicas.SingleOrDefault(replica => replica.Id == replicaId) is not { } replica || !replica.ReturnWithheld()) return false;
        RetentionAppliedAt = null;
        return true;
    }

    public int Teardown(DateTimeOffset now, BackupDeleteReason reason) =>
        _replicas.Count(replica => replica.TakeForTeardown(now, reason, RetentionGracePeriod));

    public BackupArtifactDeleteOutcome RequestDelete(DateTimeOffset now, Guid? requestedBy, BackupDeleteReason reason = BackupDeleteReason.Manual)
    {
        var moved = _replicas.Count(replica => replica.RequestDelete(now, reason, RetentionGracePeriod, requestedBy));
        if (moved > 0) return BackupArtifactDeleteOutcome.Requested;
        return _replicas.Count > 0 && _replicas.All(replica => replica.Status == BackupReplicaStatus.Deleted)
            ? BackupArtifactDeleteOutcome.AlreadyDeleted
            : BackupArtifactDeleteOutcome.AlreadyInProgress;
    }

    public int CancelDelete(DateTimeOffset now, BackupDeleteReason? onlyReason = null)
    {
        var automatic = _replicas.Any(replica => replica.Status == BackupReplicaStatus.DeletePending && replica.DeleteReason == BackupDeleteReason.RetentionExpired);
        var restored = _replicas.Count(replica => replica.CancelDelete(onlyReason));
        if (restored > 0 && onlyReason is null && (automatic || HasExpired(now))) RetentionPinnedAt ??= BackupGuard.Timestamp(now);
        return restored;
    }
    internal bool SameResult(BackupArtifact other) => SizeBytes == other.SizeBytes && SourceChecksum == other.SourceChecksum &&
        ArtifactChecksum == other.ArtifactChecksum && ChecksumAlgorithm == other.ChecksumAlgorithm && CreatedAt == other.CreatedAt &&
        Format == other.Format && EncryptionKeyId == other.EncryptionKeyId && EncryptionKeyVersion == other.EncryptionKeyVersion &&
        EncryptionWrappedDekBase64 == other.EncryptionWrappedDekBase64 && EncryptionRecipientsJson == other.EncryptionRecipientsJson &&
        SameMetadata(SourceMetadataJson, other.SourceMetadataJson) && SameMetadata(AppliedOptionsJson, other.AppliedOptionsJson) &&
        _replicas.Count == other._replicas.Count && _replicas.All(replica => other._replicas.Any(replica.SameResult));
    private static void ValidateEncryption(string format, string? keyId, int? version, string? wrappedDek, string? recipientsJson)
    {
        if (format == PlainFormat)
        {
            if (keyId is not null || version is not null || wrappedDek is not null || recipientsJson is not null) throw new ArgumentException("A plain artifact has no encryption key.");
            return;
        }
        if (recipientsJson is { Length: > 2048 }) throw new ArgumentException("The recipient index is too large.");
        if (format != BpeFormat || keyId is not { Length: 32 } || !keyId.All(c => char.IsAsciiHexDigitLower(c)) || version is not >= 1 ||
            wrappedDek is not { Length: > 0 and <= 4096 } || !Convert.TryFromBase64String(wrappedDek, new byte[3072], out _))
            throw new ArgumentException("An encrypted artifact requires a key id, version and wrapped DEK.");
    }
    private static bool SameMetadata(string first, string second)
    {
        if (string.Equals(first, second, StringComparison.Ordinal)) return true;
        using var left = JsonDocument.Parse(first);
        using var right = JsonDocument.Parse(second);
        return JsonElement.DeepEquals(left.RootElement, right.RootElement);
    }
    private static void ValidateMetadata(string metadata)
    {
        if (metadata.Length > 16384) throw new ArgumentException("Backup metadata is too large.");
        using var document = JsonDocument.Parse(metadata, new JsonDocumentOptions { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("Backup metadata must be an object.");
    }
}

public static class BackupArtifactEngine
{
    public static string? Read(string metadata)
    {
        using var document = JsonDocument.Parse(metadata);
        string? engine = DatabaseEngines.MsSql;
        var found = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!property.Name.Equals("engine", StringComparison.OrdinalIgnoreCase)) continue;
            if (found || property.Value.ValueKind != JsonValueKind.String) return null;
            found = true;
            engine = property.Value.GetString();
        }
        return DatabaseEngines.IsValid(engine) ? engine : null;
    }

    public static bool IsPhysical(string metadata)
    {
        using var document = JsonDocument.Parse(metadata);
        return document.RootElement.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object
            && details.TryGetProperty("archive-format", out var format) && format.ValueKind == JsonValueKind.String
            && format.GetString()!.StartsWith("physical", StringComparison.OrdinalIgnoreCase);
    }
}

public enum BackupArtifactState
{
    Available = 1,
    DeletePending,
    Deleted,
    Unverified
}

public enum BackupArtifactDeleteOutcome
{
    Requested = 1,
    AlreadyInProgress,
    AlreadyDeleted
}

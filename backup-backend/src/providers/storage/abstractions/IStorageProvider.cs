using System.Collections;

namespace BackupPlatform.StorageProviders.Abstractions;

public enum StorageTopology
{
    AgentDirect = 1,
    BackendRelayed
}

public sealed record StorageCapabilityId
{
    public StorageCapabilityId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var segments = value.Split('.');
        if (segments.Length < 2
            || segments.Any(segment => segment.Length == 0
                || !segment.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')))
        {
            throw new ArgumentException(
                "Capability names need at least two nonempty dot-separated segments of ASCII lowercase letters, digits and hyphens.",
                nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

public static class StorageCapabilityIds
{
    public static StorageCapabilityId Delete { get; } = new("storage.delete");
    public static StorageCapabilityId Enumerate { get; } = new("storage.enumerate");
    public static StorageCapabilityId VerifyAbsence { get; } = new("storage.verify-absence");
    public static StorageCapabilityId ImmutableStorage { get; } = new("storage.immutable");
    public static StorageCapabilityId Read { get; } = new("storage.read");
}

public enum StorageEntryKind
{
    Object = 1,

    UnpublishedUpload
}

public sealed record StorageEntry(StorageObjectKey Key, StorageEntryKind Kind, long SizeBytes, DateTimeOffset LastModifiedUtc, bool? InUse);

public sealed class StorageCapabilities : IReadOnlyCollection<StorageCapabilityId>
{
    private readonly HashSet<StorageCapabilityId> _supported;

    public StorageCapabilities(IEnumerable<StorageCapabilityId> supported)
    {
        ArgumentNullException.ThrowIfNull(supported);
        _supported = [.. supported];
    }

    public static StorageCapabilities None { get; } = new([]);

    public int Count => _supported.Count;

    public bool Supports(StorageCapabilityId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _supported.Contains(id);
    }

    public IEnumerator<StorageCapabilityId> GetEnumerator() => _supported.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public enum StorageOverwritePolicy
{
    Fail = 0,

    Replace
}

public sealed record StoragePutOptions(
    StorageOverwritePolicy Overwrite,
    ContentChecksum? ExpectedChecksum = null,
    long? ExpectedLength = null,
    TimeSpan TransferAllowance = default)
{
    public long ContentOffset { get; init; }
    public bool KeepPartialOnFailure { get; init; }
    public StorageTransferCheckpoint? Checkpoint { get; init; }
    public Func<StorageTransferCheckpoint, CancellationToken, Task>? RecordCheckpointAsync { get; init; }
}

public sealed record StorageTransferCheckpoint(long VerifiedByteOffset, string? ProviderState);

public sealed record StorageObjectMetadata(
    StorageLocation Location,
    long SizeBytes,
    ContentChecksum? Checksum,
    DateTimeOffset LastModifiedUtc);

public enum StorageVerificationMethod
{
    ReadBack = 1,

    ServerSideChecksum,

    SizeOnly
}

public enum StorageVerificationStatus
{
    Verified = 1,
    Missing,
    SizeMismatch,
    ChecksumMismatch,

    Inconclusive
}

public sealed record StorageVerificationExpectation(long SizeBytes, ContentChecksum Checksum);

public sealed record StorageVerificationResult(
    StorageLocation Location,
    StorageVerificationStatus Status,
    StorageVerificationMethod Method,
    long? ActualSizeBytes,
    ContentChecksum? ActualChecksum);

public enum StorageFailureKind
{
    Unexpected = 0,
    InvalidConfiguration,
    AlreadyExists,
    NotFound,

    IntegrityMismatch,
    InsufficientSpace,
    AccessDenied,

    Io,
    NotSupported,
    HostKeyMismatch,
    AuthenticationFailed,
    Timeout,
    NetworkDenied,
    NetworkUnavailable,

    QuotaExceeded,
    ScopeNotConfigured,
    FolderIsLink,
    UnsupportedSecurity,
    ShareNotFound,
    FolderNotFound,
    TlsNotOffered,
    CertificateUntrusted,
    CertificateMismatch,
    TlsSessionReuseRequired
}

public sealed class StorageException : Exception
{
    public StorageException(StorageFailureKind kind, string userMessage, Exception? innerException = null,
        bool objectMayRemain = false, StorageObjectKey? remainingObjectKey = null)
        : base(userMessage, innerException)
    {
        Kind = kind;
        ObjectMayRemain = objectMayRemain;
        RemainingObjectKey = remainingObjectKey;
    }

    public StorageFailureKind Kind { get; }
    public bool ObjectMayRemain { get; }
    public StorageObjectKey? RemainingObjectKey { get; }
}

public sealed record StorageFolderEntry(string Name, string Path, bool CanOpen);

public sealed record StorageFolderListing(string LoginFolder, string CurrentFolder, string ResolvedBaseDirectory, IReadOnlyList<StorageFolderEntry> Entries, bool Truncated);

public interface IFolderBrowser
{
    const int MaximumFolderEntries = 500;

    Task<StorageFolderListing> ListFoldersAsync(string folder, CancellationToken cancellationToken);

    Task<StorageFolderEntry> CreateFolderAsync(string parent, string name, CancellationToken cancellationToken);
}

public interface IDefaultFolderProvider
{
    Task<string> EnsureDefaultFolderAsync(CancellationToken cancellationToken);
}
public interface IStorageProvider
{
    StorageProviderId Id { get; }

    StorageTopology Topology { get; }

    StorageCapabilities Capabilities { get; }

    Task<StorageObjectMetadata> PutAsync(
        StorageObjectKey key,
        Stream content,
        StoragePutOptions options,
        IProgress<long>? progress,
        CancellationToken cancellationToken);

    Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken);

    Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken);

    Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken);

    Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
        Task.FromException<Stream>(new StorageException(StorageFailureKind.NotSupported, "This storage cannot be read."));

    Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken);

    Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken);

    IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken);
}

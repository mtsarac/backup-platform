using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;

namespace BackupPlatform.StorageProviders.Smb;

public sealed record SmbCredential(string Username, string Password, string? Domain = null)
{
    public override string ToString() => "SmbCredential { [REDACTED] }";
}

public sealed record SmbCapacity(long TotalBytes, long UsedBytes, long FreeBytes);

public sealed record SmbStorageOptions(string Host, string Share, string? Folder, Guid TenantId, Guid ConnectionId, IReadOnlyList<string>? ScopeSegments = null)
{
    public const string DefaultFolderName = "backup-platform";

    public SmbStorageOptions Validate()
    {
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown || Host.Contains('%') || Host.Contains(':')
            || Share.Length is < 1 or > 80 || Share.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '$'))
            || TenantId == Guid.Empty || ConnectionId == Guid.Empty
            || ScopeSegments?.Any(segment => string.IsNullOrEmpty(segment) || segment is "." or ".."
                || segment.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|', '\0']) >= 0) == true)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The SMB share configuration is invalid.");
        _ = SmbFolderPath.Normalize(Folder);
        return this;
    }

    public string EffectiveFolder => SmbFolderPath.Normalize(Folder);

    public string[] Prefix => [.. SmbFolderPath.Segments(EffectiveFolder), "tenants", TenantId.ToString("N"), "connections", ConnectionId.ToString("N")];
}

internal static class SmbFolderPath
{
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/" + SmbStorageOptions.DefaultFolderName;
        if (path.Length > 512 || !path.StartsWith('/') || path.Any(char.IsControl))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The SMB folder must be an absolute path of at most 512 characters.");
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
            if (segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ')
                || segment.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "The SMB folder name is not valid on a share.");
        return segments.Length == 0 ? "/" : "/" + string.Join('/', segments);
    }

    public static string[] Segments(string normalized) => normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);

    public static string Join(string[] segments) => "/" + string.Join('/', segments);
}

public sealed class SmbStorageProvider(SmbStorageOptions configuration,
    Func<CancellationToken, ValueTask<SmbCredential>> credentials, SmbNetworkOptions? network = null) : IStorageProvider, IDefaultFolderProvider, IFolderBrowser
{
    private readonly SmbStorageOptions _options = configuration.Validate();
    private readonly SmbUserSpaceStore _store = new(configuration, new("smb"), network: network);
    public StorageProviderId Id { get; } = new("smb");
    public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Read, StorageCapabilityIds.Delete,
        StorageCapabilityIds.VerifyAbsence]);
    public StorageTopology Topology => StorageTopology.AgentDirect;

    public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken token) =>
        Run(key, (store, credential, cancellation) => store.PutAsync(key, content, options, progress, credential, cancellation), token);
    public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken token) =>
        Run(key, (store, credential, cancellation) => store.ExistsAsync(key, credential, cancellation), token);
    public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken token) =>
        Run(key, (store, credential, cancellation) => store.GetMetadataAsync(key, credential, cancellation), token);
    public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken token) =>
        Run(key, (store, credential, cancellation) => store.VerifyAsync(key, expected, credential, cancellation), token);
    public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken token) =>
        Run(key, (store, credential, cancellation) => store.DeleteAsync(key, credential, cancellation), token);

    public async Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!FileSystemStorageProvider.IsRetainedUploadName(key, providerState))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "Invalid retained upload identity.");
        Scoped(key);
        var credential = await ReadCredentialAsync(token);
        await _store.DeleteAsync(new(string.Join('/', key.Segments.SkipLast(1).Append(providerState))), credential, token).ConfigureAwait(false);
    }

    public async Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken token)
    {
        Scoped(key);
        return await _store.OpenReadAsync(key, await ReadCredentialAsync(token), token);
    }

    public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken token) =>
        throw new StorageException(StorageFailureKind.NotSupported, "SMB enumeration is not exposed through a connection.");

    public async Task<string> EnsureDefaultFolderAsync(CancellationToken token)
    {
        var folder = _options.EffectiveFolder;
        var segments = SmbFolderPath.Segments(folder);
        if (segments.Length > 0)
        {
            await _store.EnsureDirectoriesAsync(segments, await ReadCredentialAsync(token), create: true, token).ConfigureAwait(false);
        }
        return folder;
    }

    public async Task<StorageFolderListing> ListFoldersAsync(string folder, CancellationToken token)
    {
        var normalized = SmbFolderPath.Normalize(folder);
        var credential = await ReadCredentialAsync(token);
        var (entries, truncated) = await _store.ListFoldersAsync(normalized, credential, token).ConfigureAwait(false);
        return new StorageFolderListing("/", normalized, _options.EffectiveFolder, entries, truncated);
    }

    public async Task<StorageFolderEntry> CreateFolderAsync(string parent, string name, CancellationToken token)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 128 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ')
            || name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0']) >= 0 || name.Any(char.IsControl))
            throw new ArgumentException("SMB folder name must be a single valid segment.", nameof(name));
        var normalizedParent = SmbFolderPath.Normalize(parent);
        var target = SmbFolderPath.Segments(normalizedParent).Append(name).ToArray();
        var credential = await ReadCredentialAsync(token);
        if (await _store.DirectoryExistsAsync(target, credential, token).ConfigureAwait(false))
            throw new StorageException(StorageFailureKind.AlreadyExists, "The SMB folder already exists.");
        await _store.EnsureDirectoriesAsync(target, credential, create: true, token).ConfigureAwait(false);
        return new StorageFolderEntry(name, SmbFolderPath.Join(target), true);
    }

    public async Task<SmbCapacity> GetCapacityAsync(CancellationToken token) =>
        await _store.GetCapacityAsync(await ReadCredentialAsync(token), token).ConfigureAwait(false);

    private async Task<T> Run<T>(StorageObjectKey key, Func<SmbUserSpaceStore, SmbCredential, CancellationToken, Task<T>> operation, CancellationToken token)
    {
        Scoped(key);
        return await operation(_store, await ReadCredentialAsync(token), token).ConfigureAwait(false);
    }

    private StorageObjectKey Scoped(StorageObjectKey key)
    {
        if (_options.ScopeSegments is not { Count: > 0 } scope) return key;
        if (key.Segments.Count < scope.Count || !key.Segments.Take(scope.Count).SequenceEqual(scope))
            throw new StorageException(StorageFailureKind.AccessDenied, "The object is outside the run-scoped SMB path.");
        return key;
    }

    private async ValueTask<SmbCredential> ReadCredentialAsync(CancellationToken token)
    {
        var credential = await credentials(token);
        if (string.IsNullOrWhiteSpace(credential.Username) || string.IsNullOrEmpty(credential.Password)
            || new[] { credential.Username, credential.Password, credential.Domain }.Any(value => value?.Any(c => c is '\r' or '\n' or '\0') == true))
            throw new StorageException(StorageFailureKind.AuthenticationFailed, "The SMB credentials are invalid.");
        return credential;
    }
}

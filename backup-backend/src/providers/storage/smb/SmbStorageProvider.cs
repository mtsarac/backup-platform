using BackupPlatform.StorageProviders.Abstractions.FileSystem;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.Smb;

public sealed record SmbCredential(string Username, string Password, string? Domain = null)
{
    public override string ToString() => "SmbCredential { [REDACTED] }";
}

public sealed record SmbStorageOptions(string Host, string Share, Guid TenantId, Guid ConnectionId, IReadOnlyList<string>? ScopeSegments = null)
{
    public SmbStorageOptions Validate()
    {
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown || Host.Contains('%') || Host.Contains(':')
            || Share.Length is < 1 or > 80 || Share.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '$'))
            || TenantId == Guid.Empty || ConnectionId == Guid.Empty
            || ScopeSegments?.Any(segment => string.IsNullOrEmpty(segment) || segment is "." or ".."
                || segment.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|', '\0']) >= 0) == true)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The SMB share configuration is invalid.");
        return this;
    }
}

public sealed class SmbStorageProvider(SmbStorageOptions configuration,
    Func<CancellationToken, ValueTask<SmbCredential>> credentials, IWindowsNetworkSession? windowsSession) : IStorageProvider
{
    private readonly SmbStorageOptions _options = configuration.Validate();
    private readonly SmbUserSpaceStore _store = new(configuration, new("smb"));
    public StorageProviderId Id { get; } = new("smb");
    public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Read, StorageCapabilityIds.Delete,
        StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.VerifyAbsence]);
    public StorageTopology Topology => StorageTopology.AgentDirect;

    public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken token) =>
        Run(key, (provider, cancellation) => provider.PutAsync(key, content, options, progress, cancellation), (store, credential, cancellation) => store.PutAsync(key, content, options, progress, credential, cancellation), token);
    public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken token) =>
        Run(key, (provider, cancellation) => provider.ExistsAsync(key, cancellation), (store, credential, cancellation) => store.ExistsAsync(key, credential, cancellation), token);
    public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken token) =>
        Run(key, (provider, cancellation) => provider.GetMetadataAsync(key, cancellation), (store, credential, cancellation) => store.GetMetadataAsync(key, credential, cancellation), token);
    public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken token) =>
        Run(key, (provider, cancellation) => provider.VerifyAsync(key, expected, cancellation), (store, credential, cancellation) => store.VerifyAsync(key, expected, credential, cancellation), token);
    public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken token) =>
        Run(key, (provider, cancellation) => provider.DeleteAsync(key, cancellation), (store, credential, cancellation) => store.DeleteAsync(key, credential, cancellation), token);

    public async Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!FileSystemStorageProvider.IsRetainedUploadName(key, providerState))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "Invalid retained upload identity.");
        await Run(key, async (provider, cancellation) =>
            {
                await provider.AbortTransferAsync(key, providerState, cancellation).ConfigureAwait(false);
                return true;
            },
            (store, credential, cancellation) => store.DeleteAsync(new(string.Join('/', key.Segments.SkipLast(1).Append(providerState))), credential, cancellation), token).ConfigureAwait(false);
    }

    public async Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken token)
    {
        if (OperatingSystem.IsWindows()) return await Run(key, (provider, cancellation) => provider.OpenReadAsync(key, cancellation), null, token);
        Scoped(key);
        return await _store.OpenReadAsync(key, await ReadCredentialAsync(token), token);
    }

    public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken token) =>
        throw new StorageException(StorageFailureKind.NotSupported, "SMB enumeration is not exposed through a connection.");

    private ShareProvider Provider(string root) => new(root, _options);

    private async Task<T> Run<T>(StorageObjectKey key, Func<IStorageProvider, CancellationToken, Task<T>> windows,
        Func<SmbUserSpaceStore, SmbCredential, CancellationToken, Task<T>>? other, CancellationToken token)
    {
        Scoped(key);
        var credential = await ReadCredentialAsync(token);
        if (OperatingSystem.IsWindows())
        {
            if (windowsSession is null) throw new StorageException(StorageFailureKind.NotSupported, "SMB requires the Windows network session adapter.");
            return await windowsSession.RunAsync(credential.Username, credential.Password, credential.Domain,
                () => windows(Provider($"\\\\{_options.Host}\\{_options.Share}"), token)).ConfigureAwait(false);
        }
        if (other is null || !OperatingSystem.IsLinux()) throw new StorageException(StorageFailureKind.NotSupported, "SMB storage requires Windows or Linux.");
        return await other(_store, credential, token).ConfigureAwait(false);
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

    private sealed class ShareProvider(string root, SmbStorageOptions options) : FileSystemStorageProvider(new("smb"), StorageTopology.AgentDirect, root,
        ["tenants", options.TenantId.ToString("N"), "connections", options.ConnectionId.ToString("N")]);
}

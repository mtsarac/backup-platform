using System.Security.Cryptography;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Storage;

public static class StorageTestCodes
{
    public const string Ok = "ok";
    public const string AccessVerified = "access_verified";
    public const string StorageNotConfigured = "storage_not_configured";
    public const string AgentSideStorage = "agent_side_storage";
    public const string ProviderNotImplemented = "provider_not_implemented";
    public const string SecretUnavailable = "secret_unavailable";
    public const string SecretUndecryptable = "secret_undecryptable";
    public const string AccessDenied = "access_denied";
    public const string FolderIsLink = "folder_is_link";
    public const string InvalidConfiguration = "invalid_configuration";
    public const string InsufficientSpace = "insufficient_space";
    public const string IoError = "io_error";
    public const string IntegrityMismatch = "integrity_mismatch";
    public const string NotSupported = "not_supported";
    public const string HostKeyMismatch = "host_key_mismatch";
    public const string AuthenticationFailed = "authentication_failed";
    public const string Timeout = "timeout";
    public const string NetworkDenied = "network_denied";
    public const string NetworkUnavailable = "network_unavailable";
    public const string UnsupportedSecurity = "unsupported_security";
    public const string ShareNotFound = "storage_share_not_found";
    public const string FolderNotFound = "storage_folder_not_found";
    public const string TlsNotOffered = "tls_not_offered";
    public const string CertificateUntrusted = "certificate_untrusted";
    public const string CertificateMismatch = "certificate_mismatch";
    public const string TlsSessionReuseRequired = "tls_session_reuse_required";
    public const string Unexpected = "unexpected";
}

public interface IStorageConnectionTester
{
    string ProviderType { get; }

    Task<StorageTestResult> TestAsync(StorageConnection connection, ISecretProvider secrets, CancellationToken cancellationToken);
}

public sealed class AgentSideConnectionTester(string providerType) : IStorageConnectionTester
{
    public string ProviderType { get; } = providerType;

    public Task<StorageTestResult> TestAsync(StorageConnection connection, ISecretProvider secrets, CancellationToken cancellationToken) =>
        Task.FromResult(new StorageTestResult(StorageTestStatus.NotTestable, StorageTestCodes.AgentSideStorage));
}

internal static class ConnectionProbe
{
    public static async Task<StorageTestResult> RunAsync(IStorageProvider provider, StorageObjectKey key, CancellationToken cancellationToken)
    {
        if (!provider.Capabilities.Supports(StorageCapabilityIds.Delete))
        {
            return new(StorageTestStatus.Failed, StorageTestCodes.NotSupported);
        }
        var content = RandomNumberGenerator.GetBytes(64);
        var checksum = ContentChecksum.Sha256(SHA256.HashData(content));
        var written = false;
        try
        {
            await using (var stream = new MemoryStream(content, writable: false))
            {
                await provider.PutAsync(key, stream, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, content.Length), null, cancellationToken).ConfigureAwait(false);
            }
            written = true;
            var verification = await provider.VerifyAsync(key, new StorageVerificationExpectation(content.Length, checksum), cancellationToken).ConfigureAwait(false);
            if (verification.Status != StorageVerificationStatus.Verified)
            {
                return new(StorageTestStatus.Failed, StorageTestCodes.IntegrityMismatch);
            }
            await provider.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
            written = false;
            if (await provider.ExistsAsync(key, cancellationToken).ConfigureAwait(false))
            {
                return new(StorageTestStatus.Failed, StorageTestCodes.IoError);
            }
            return new(StorageTestStatus.Succeeded, StorageTestCodes.Ok);
        }
        finally
        {
            if (written)
            {
                try { await provider.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false); }
                catch (StorageException) { }
            }
        }
    }

    public static string CodeFor(StorageFailureKind kind) => kind switch
    {
        StorageFailureKind.AccessDenied => StorageTestCodes.AccessDenied,
        StorageFailureKind.FolderIsLink => StorageTestCodes.FolderIsLink,
        StorageFailureKind.InvalidConfiguration => StorageTestCodes.InvalidConfiguration,
        StorageFailureKind.InsufficientSpace => StorageTestCodes.InsufficientSpace,
        StorageFailureKind.IntegrityMismatch => StorageTestCodes.IntegrityMismatch,
        StorageFailureKind.NotSupported => StorageTestCodes.NotSupported,
        StorageFailureKind.Io or StorageFailureKind.NotFound or StorageFailureKind.AlreadyExists => StorageTestCodes.IoError,
        StorageFailureKind.HostKeyMismatch => StorageTestCodes.HostKeyMismatch,
        StorageFailureKind.AuthenticationFailed => StorageTestCodes.AuthenticationFailed,
        StorageFailureKind.Timeout => StorageTestCodes.Timeout,
        StorageFailureKind.NetworkDenied => StorageTestCodes.NetworkDenied,
        StorageFailureKind.NetworkUnavailable => StorageTestCodes.NetworkUnavailable,
        StorageFailureKind.UnsupportedSecurity => StorageTestCodes.UnsupportedSecurity,
        StorageFailureKind.ShareNotFound => StorageTestCodes.ShareNotFound,
        StorageFailureKind.FolderNotFound => StorageTestCodes.FolderNotFound,
        StorageFailureKind.TlsNotOffered => StorageTestCodes.TlsNotOffered,
        StorageFailureKind.CertificateUntrusted => StorageTestCodes.CertificateUntrusted,
        StorageFailureKind.CertificateMismatch => StorageTestCodes.CertificateMismatch,
        StorageFailureKind.TlsSessionReuseRequired => StorageTestCodes.TlsSessionReuseRequired,
        _ => StorageTestCodes.Unexpected
    };
}

public sealed class CentralConnectionTester(IBackupStorageResolver resolver) : IStorageConnectionTester
{
    public string ProviderType => StorageProviderTypes.Central;

    public async Task<StorageTestResult> TestAsync(StorageConnection connection, ISecretProvider secrets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var provider = resolver.Resolve(connection.TenantId, StorageProviderTypes.Central, StorageProviderTypes.Central);
        if (provider is null)
        {
            return new(StorageTestStatus.Failed, StorageTestCodes.StorageNotConfigured);
        }
        try
        {
            return await ConnectionProbe.RunAsync(provider, new StorageObjectKey($"connection-tests/{Guid.NewGuid():N}.probe"), cancellationToken).ConfigureAwait(false);
        }
        catch (StorageException exception)
        {
            return new(StorageTestStatus.Failed, ConnectionProbe.CodeFor(exception.Kind));
        }
    }
}

public sealed class ProviderRoundTripConnectionTester(string providerType, Func<StorageConnection, ISecretProvider, IStorageProvider> factory) : IStorageConnectionTester
{
    public string ProviderType { get; } = providerType;

    public async Task<StorageTestResult> TestAsync(StorageConnection connection, ISecretProvider secrets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        IStorageProvider provider;
        try
        {
            provider = factory(connection, secrets);
        }
        catch (StorageException exception)
        {
            return new(StorageTestStatus.Failed, ConnectionProbe.CodeFor(exception.Kind));
        }
        catch (Exception)
        {
            return new(StorageTestStatus.Failed, StorageTestCodes.InvalidConfiguration);
        }
        var key = new StorageObjectKey($"tenants/{connection.TenantId.Value:N}/connection-tests/{Guid.NewGuid():N}.probe");
        try
        {
            var result = await ConnectionProbe.RunAsync(provider, key, cancellationToken).ConfigureAwait(false);
            if (result.Status != StorageTestStatus.Succeeded)
            {
                return result;
            }
            var resolved = provider is IDefaultFolderProvider defaults ? await defaults.EnsureDefaultFolderAsync(cancellationToken).ConfigureAwait(false) : null;
            return result with { ResolvedFolder = resolved };
        }
        catch (StorageException exception) when (exception.Kind == StorageFailureKind.NetworkDenied)
        {
            return new(StorageTestStatus.NotTestable, StorageTestCodes.AgentSideStorage);
        }
        catch (StorageException exception)
        {
            return new(StorageTestStatus.Failed, ConnectionProbe.CodeFor(exception.Kind));
        }
    }
}

public sealed class GoogleDriveConnectionTester(Func<StorageConnection, ISecretProvider, IStorageProvider> factory) : IStorageConnectionTester
{
    public string ProviderType => StorageProviderTypes.GoogleDrive;

    public async Task<StorageTestResult> TestAsync(StorageConnection connection, ISecretProvider secrets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!connection.HasSecret)
        {
            return new(StorageTestStatus.Failed, StorageTestCodes.SecretUnavailable);
        }
        IStorageProvider provider;
        try
        {
            provider = factory(connection, secrets);
        }
        catch (StorageException exception)
        {
            return new(StorageTestStatus.Failed, ConnectionProbe.CodeFor(exception.Kind));
        }
        catch (Exception)
        {
            return new(StorageTestStatus.Failed, StorageTestCodes.InvalidConfiguration);
        }
        try
        {
            return await ConnectionProbe.RunAsync(provider, new StorageObjectKey($"{connection.TenantId.Value:N}/connection-tests/{Guid.NewGuid():N}.probe"), cancellationToken).ConfigureAwait(false);
        }
        catch (StorageException exception)
        {
            return new(StorageTestStatus.Failed, ConnectionProbe.CodeFor(exception.Kind));
        }
    }
}

public sealed class S3ConnectionTester(Func<StorageConnection, ISecretProvider, IStorageProvider> factory, TimeSpan? timeout = null) : IStorageConnectionTester
{
    public string ProviderType => StorageProviderTypes.S3;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public async Task<StorageTestResult> TestAsync(StorageConnection connection, ISecretProvider secrets, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout ?? DefaultTimeout);
        try
        {
            if (factory(connection, secrets) is not IS3AccessChecker checker)
            {
                return new(StorageTestStatus.Failed, StorageTestCodes.IoError);
            }
            await checker.CheckAccessAsync(limit.Token);
            return new(StorageTestStatus.Succeeded, StorageTestCodes.AccessVerified);
        }
        catch (StorageException error)
        {
            return new(StorageTestStatus.Failed, ConnectionProbe.CodeFor(error.Kind));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(StorageTestStatus.Failed, StorageTestCodes.Timeout);
        }
    }
}

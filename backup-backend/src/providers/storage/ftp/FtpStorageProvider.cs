using System.Buffers;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;
using FluentFTP;
using FluentFTP.Exceptions;

namespace BackupPlatform.StorageProviders.Ftp;

public sealed class FtpStorageProvider(FtpStorageOptions configuration,
    Func<CancellationToken, ValueTask<FtpCredential>> credentials, FtpNetworkOptions? network = null) : IStorageProvider, IDefaultFolderProvider, IFolderBrowser
{
    private const int BufferSize = 64 * 1024;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(120);
    private readonly FtpStorageOptions _options = configuration.Validate();
    private readonly FtpNetworkOptions _network = network ?? new FtpNetworkOptions();
    public StorageProviderId Id { get; } = new("ftp");
    public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Read, StorageCapabilityIds.Delete, StorageCapabilityIds.VerifyAbsence]);
    public StorageTopology Topology => StorageTopology.AgentDirect;

    public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(options);
        if (!content.CanRead) throw new ArgumentException("The content stream must be readable.", nameof(content));
        if (options.ExpectedLength is < 0) throw new ArgumentOutOfRangeException(nameof(options), "The expected length must not be negative.");
        return PutCoreAsync(key, content, options, progress, token);
    }

    private async Task<StorageObjectMetadata> PutCoreAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken token)
    {
        var finalPath = ResolvePath(key);
        var directory = Parent(finalPath);
        var finalName = FileName(finalPath);
        using var session = await ConnectAsync(token).ConfigureAwait(false);
        var client = session.Client;
        try
        {
            await EnsureFolderAsync(client, createDefault: true, token).ConfigureAwait(false);
            await CreateDirectoryAsync(client, directory, token).ConfigureAwait(false);
            if (await ObjectExistsAsync(client, finalPath, token).ConfigureAwait(false)) throw AlreadyExists();
            var earlierName = options.Checkpoint?.ProviderState is { } name && TemporaryObjectName.IsUniqueFor(name, finalName) ? name : null;
            var temporaryName = earlierName ?? TemporaryObjectName.Unique(finalName);
            var temporaryPath = $"{directory}/{temporaryName}";
            if (options.RecordCheckpointAsync is { } record) await record(new StorageTransferCheckpoint(0, temporaryName), token).ConfigureAwait(false);
            var published = false;
            try
            {
                var (length, checksum) = await UploadAsync(client, temporaryPath, content, options, progress, token).ConfigureAwait(false);
                await VerifyReadbackAsync(client, temporaryPath, length, checksum, progress, token).ConfigureAwait(false);
                if (options.ExpectedLength is { } expectedLength && length != expectedLength) throw LengthMismatch();
                if (options.ExpectedChecksum is { } expectedChecksum && checksum != expectedChecksum) throw ChecksumMismatch();
                if (await ObjectExistsAsync(client, finalPath, token).ConfigureAwait(false)) throw AlreadyExists();
                await client.Rename(temporaryPath, finalPath, token).ConfigureAwait(false);
                published = true;
                var modified = await ModifiedAsync(client, finalPath, token).ConfigureAwait(false);
                return new StorageObjectMetadata(new StorageLocation(Id, key), length, checksum, modified);
            }
            finally
            {
                if (!published)
                {
                    try
                    {
                        if (await ObjectExistsAsync(client, temporaryPath, CancellationToken.None).ConfigureAwait(false))
                            await client.DeleteFile(temporaryPath, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not StorageException and not OperationCanceledException)
        {
            throw FtpExceptionMapper.Map(exception, session.CertificateFailure);
        }
    }

    public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken token)
    {
        var path = ResolvePath(key);
        return WithClientAsync(async (client, cancellation) =>
        {
            await EnsureFolderAsync(client, createDefault: false, cancellation).ConfigureAwait(false);
            return await ObjectExistsAsync(client, path, cancellation).ConfigureAwait(false);
        }, token);
    }

    public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken token)
    {
        var path = ResolvePath(key);
        return WithClientAsync<StorageObjectMetadata?>(async (client, cancellation) =>
        {
            await EnsureFolderAsync(client, createDefault: false, cancellation).ConfigureAwait(false);
            if (!await ObjectExistsAsync(client, path, cancellation).ConfigureAwait(false)) return null;
            var size = await client.GetFileSize(path, -1, cancellation).ConfigureAwait(false);
            if (size < 0) throw AccessDenied();
            return new StorageObjectMetadata(new StorageLocation(Id, key), size, null, await ModifiedAsync(client, path, cancellation).ConfigureAwait(false));
        }, token);
    }

    public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken token)
    {
        var location = new StorageLocation(Id, key);
        var path = ResolvePath(key);
        return WithClientAsync(async (client, cancellation) =>
        {
            await EnsureFolderAsync(client, createDefault: false, cancellation).ConfigureAwait(false);
            if (!await ObjectExistsAsync(client, path, cancellation).ConfigureAwait(false))
                return new StorageVerificationResult(location, StorageVerificationStatus.Missing, StorageVerificationMethod.ReadBack, null, null);
            var size = await client.GetFileSize(path, -1, cancellation).ConfigureAwait(false);
            if (size < 0) throw AccessDenied();
            if (size != expected.SizeBytes)
                return new StorageVerificationResult(location, StorageVerificationStatus.SizeMismatch, StorageVerificationMethod.ReadBack, size, null);
            await using var stream = await client.OpenRead(path, FtpDataType.Binary, 0, size, cancellation).ConfigureAwait(false);
            var (actualSize, actualChecksum) = await HashStreamAsync(stream, cancellation).ConfigureAwait(false);
            return actualSize == expected.SizeBytes && actualChecksum == expected.Checksum
                ? new StorageVerificationResult(location, StorageVerificationStatus.Verified, StorageVerificationMethod.ReadBack, actualSize, actualChecksum)
                : new StorageVerificationResult(location, StorageVerificationStatus.ChecksumMismatch, StorageVerificationMethod.ReadBack, actualSize, actualChecksum);
        }, token);
    }

    public async Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken token)
    {
        var path = ResolvePath(key);
        var session = await ConnectAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureFolderAsync(session.Client, createDefault: false, token).ConfigureAwait(false);
            if (!await ObjectExistsAsync(session.Client, path, token).ConfigureAwait(false))
                throw new StorageException(StorageFailureKind.NotFound, "The stored object does not exist.");
            var stream = await session.Client.OpenRead(path, FtpDataType.Binary, 0, checkIfFileExists: true, token).ConfigureAwait(false);
            return new FtpReadStream(stream, session.Client);
        }
        catch (Exception exception) when (exception is not StorageException and not OperationCanceledException)
        {
            session.Client.Dispose();
            throw FtpExceptionMapper.Map(exception, session.CertificateFailure);
        }
        catch
        {
            session.Client.Dispose();
            throw;
        }
    }

    public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken token)
    {
        var path = ResolvePath(key);
        return WithClientAsync(async (client, cancellation) =>
        {
            await EnsureFolderAsync(client, createDefault: false, cancellation).ConfigureAwait(false);
            if (!await ObjectExistsAsync(client, path, cancellation).ConfigureAwait(false)) return false;
            await client.DeleteFile(path, cancellation).ConfigureAwait(false);
            return true;
        }, token);
    }

    public async Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!FileSystemStorageProvider.IsRetainedUploadName(key, providerState))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "Invalid retained upload identity.");
        Scoped(key);
        var temporaryPath = $"{Parent(ResolvePath(key))}/{providerState}";
        using var session = await ConnectAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureFolderAsync(session.Client, createDefault: false, token).ConfigureAwait(false);
            if (await ObjectExistsAsync(session.Client, temporaryPath, token).ConfigureAwait(false))
                await session.Client.DeleteFile(temporaryPath, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not StorageException and not OperationCanceledException)
        {
            throw FtpExceptionMapper.Map(exception, session.CertificateFailure);
        }
    }

    public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken token) =>
        throw new StorageException(StorageFailureKind.NotSupported, "FTP enumeration is not exposed through a connection.");

    public Task<string> EnsureDefaultFolderAsync(CancellationToken token) =>
        WithClientAsync(async (client, cancellation) =>
        {
            await EnsureFolderAsync(client, createDefault: true, cancellation).ConfigureAwait(false);
            return _options.EffectiveFolder;
        }, token);

    public Task<StorageFolderListing> ListFoldersAsync(string folder, CancellationToken token)
    {
        var normalized = NormalizeFolderArgument(folder);
        return WithClientAsync(async (client, cancellation) =>
        {
            if (!await client.DirectoryExists(normalized, cancellation).ConfigureAwait(false))
            {
                if (await ListedAsync(client, normalized, cancellation).ConfigureAwait(false)) throw AccessDenied();
                throw new StorageException(StorageFailureKind.NotFound, "The FTP folder does not exist.");
            }
            var items = await ListDirectoryAsync(client, normalized, cancellation).ConfigureAwait(false);
            var entries = new List<StorageFolderEntry>();
            var truncated = false;
            foreach (var item in items)
            {
                if (item.Type != FtpObjectType.Directory || string.IsNullOrEmpty(item.Name) || item.Name is "." or "..") continue;
                if (!FtpStorageOptions.IsSafeSegment(item.Name)) continue;
                if (entries.Count == IFolderBrowser.MaximumFolderEntries) { truncated = true; break; }
                var path = normalized == "/" ? "/" + item.Name : normalized + "/" + item.Name;
                entries.Add(new StorageFolderEntry(item.Name, path, true));
            }
            return new StorageFolderListing("/", normalized, _options.EffectiveFolder, entries, truncated);
        }, token);
    }

    public Task<StorageFolderEntry> CreateFolderAsync(string parent, string name, CancellationToken token)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 128 || !FtpStorageOptions.IsSafeSegment(name) || name.Contains('/') || name.Contains('\\'))
            throw new ArgumentException("The FTP folder name must be a single valid segment.", nameof(name));
        var normalizedParent = NormalizeFolderArgument(parent);
        return WithClientAsync(async (client, cancellation) =>
        {
            if (!await client.DirectoryExists(normalizedParent, cancellation).ConfigureAwait(false))
            {
                if (await ListedAsync(client, normalizedParent, cancellation).ConfigureAwait(false)) throw AccessDenied();
                throw new StorageException(StorageFailureKind.NotFound, "The FTP parent folder does not exist.");
            }
            var path = normalizedParent == "/" ? "/" + name : normalizedParent + "/" + name;
            if (await client.DirectoryExists(path, cancellation).ConfigureAwait(false))
                throw new StorageException(StorageFailureKind.AlreadyExists, "The FTP folder already exists.");
            await client.CreateDirectory(path, false, cancellation).ConfigureAwait(false);
            if (!await client.DirectoryExists(path, cancellation).ConfigureAwait(false))
                throw new StorageException(StorageFailureKind.Io, "The FTP server did not create the folder.");
            return new StorageFolderEntry(name, path, true);
        }, token);
    }

    private static string NormalizeFolderArgument(string folder)
    {
        try { return FtpStorageOptions.NormalizeFolder(folder); }
        catch (StorageException exception) { throw new ArgumentException("The FTP folder path is invalid.", nameof(folder), exception); }
    }

    private async Task<T> WithClientAsync<T>(Func<AsyncFtpClient, CancellationToken, Task<T>> operation, CancellationToken token)
    {
        using var session = await ConnectAsync(token).ConfigureAwait(false);
        try
        {
            return await operation(session.Client, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not StorageException and not OperationCanceledException)
        {
            throw FtpExceptionMapper.Map(exception, session.CertificateFailure);
        }
    }

    private async Task<FtpSession> ConnectAsync(CancellationToken token)
    {
        var pinned = await FtpNetworkValidator.ResolveAsync(_options.Host, _network, token).ConfigureAwait(false);
        var credential = await credentials(token).ConfigureAwait(false);
        if (string.IsNullOrEmpty(credential.Password) || FtpStorageOptions.HasLineBreak(credential.Password))
            throw new StorageException(StorageFailureKind.AuthenticationFailed, "The FTP credentials are invalid.");
        var encrypted = _options.Encryption == FtpEncryptionModes.Ftps;
        var config = new FtpConfig
        {
            EncryptionMode = encrypted ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None,
            DataConnectionEncryption = encrypted,
            EncryptAuthenticationOnly = false,
            DataConnectionType = pinned.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? FtpDataConnectionType.PASVEX : FtpDataConnectionType.EPSV,
            ConnectTimeout = (int)ConnectTimeout.TotalMilliseconds,
            ReadTimeout = (int)OperationTimeout.TotalMilliseconds,
            WriteTimeout = (int)OperationTimeout.TotalMilliseconds,
            DataConnectionConnectTimeout = (int)ConnectTimeout.TotalMilliseconds,
            DataConnectionReadTimeout = (int)OperationTimeout.TotalMilliseconds,
            DataConnectionWriteTimeout = (int)OperationTimeout.TotalMilliseconds
        };
        var client = new AsyncFtpClient(pinned.ToString(), _options.Username, credential.Password, _options.Port, config);
        client.ConfigureAuthentication += (_, e) => e.Options.TargetHost = _options.Host;
        var session = new FtpSession(client);
        var pin = string.IsNullOrWhiteSpace(_options.CertificateFingerprint) ? null : StorageFingerprint.Normalize(_options.CertificateFingerprint);
        client.ValidateCertificate += (_, args) =>
        {
            if (session.CertificateFailure is not null) { args.Accept = false; return; }
            if (args.Certificate is null)
            {
                session.CertificateFailure = new StorageException(StorageFailureKind.CertificateUntrusted, "The FTP server did not present a certificate. Enter its SHA256 fingerprint to confirm it.");
                args.Accept = false;
                return;
            }
            if (pin is not null)
            {
                if (StorageFingerprint.Matches(pin, args.Certificate.GetRawCertData())) { args.Accept = true; return; }
                session.CertificateFailure = new StorageException(StorageFailureKind.CertificateMismatch, "The FTP server certificate does not match the saved fingerprint. It may have changed; verify the server before entering a new fingerprint.");
                args.Accept = false;
                return;
            }
            var chainErrors = args.PolicyErrors & ~SslPolicyErrors.RemoteCertificateNameMismatch;
            if (chainErrors == SslPolicyErrors.None && CertificateMatchesHost(args.Certificate, _options.Host)) { args.Accept = true; return; }
            session.CertificateFailure = new StorageException(StorageFailureKind.CertificateUntrusted, "The FTP server certificate is not trusted. Enter its SHA256 fingerprint to confirm it.");
            args.Accept = false;
        };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(ConnectTimeout);
            await client.Connect(timeout.Token).ConfigureAwait(false);
            if (encrypted && !client.IsEncrypted)
                throw new StorageException(StorageFailureKind.TlsNotOffered, "The FTP server does not offer TLS.");
            return session;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            client.Dispose();
            throw;
        }
        catch (OperationCanceledException exception)
        {
            client.Dispose();
            throw new StorageException(StorageFailureKind.Timeout, "The FTP server did not answer in time.", exception);
        }
        catch (Exception exception) when (exception is not StorageException)
        {
            client.Dispose();
            throw FtpExceptionMapper.Map(exception, session.CertificateFailure);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static bool CertificateMatchesHost(X509Certificate certificate, string host)
    {
        using var parsed = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        var alternativeNames = parsed.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (IPAddress.TryParse(host.Trim('[', ']'), out var address))
            return alternativeNames is not null && alternativeNames.EnumerateIPAddresses().Any(item => item.Equals(address));
        var names = alternativeNames?.EnumerateDnsNames().ToList() ?? [];
        if (names.Count > 0) return names.Any(name => DnsNameMatches(name, host));
        var commonName = parsed.GetNameInfo(X509NameType.SimpleName, false);
        return commonName.Length > 0 && DnsNameMatches(commonName, host);
    }

    private static bool DnsNameMatches(string pattern, string host)
    {
        if (pattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var suffix = pattern[2..];
            return host.Length > suffix.Length + 1 && host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase)
                && host[..^(suffix.Length + 1)].IndexOf('.') < 0;
        }
        return string.Equals(pattern, host, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(long Length, ContentChecksum Checksum)> UploadAsync(AsyncFtpClient client, string path, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long total = 0;
        var stream = (FtpDataStream)await client.OpenWrite(path, FtpDataType.Binary, -1, token).ConfigureAwait(false);
        using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    int read;
                    try { read = await content.ReadAsync(buffer.AsMemory(0, BufferSize), token).ConfigureAwait(false); }
                    catch (IOException exception) { throw new StorageException(StorageFailureKind.Io, "The content to store could not be read.", exception); }
                    if (read == 0) break;
                    if (options.ExpectedLength is { } bound && total + read > bound) throw LengthMismatch();
                    hash.AppendData(buffer, 0, read);
                    writeTimeout.CancelAfter(OperationTimeout);
                    try
                    {
                        await stream.WriteAsync(buffer.AsMemory(0, read), writeTimeout.Token).ConfigureAwait(false);
                    }
                    catch (TimeoutException exception)
                    {
                        throw new StorageException(StorageFailureKind.Timeout, "The FTP server did not accept the write in time.", exception);
                    }
                    catch (OperationCanceledException exception) when (!token.IsCancellationRequested)
                    {
                        throw new StorageException(StorageFailureKind.Timeout, "The FTP server did not accept the write in time.", exception);
                    }
                    total += read;
                    progress?.Report(total);
                }
                await stream.FlushAsync(token).ConfigureAwait(false);
                try { await Task.Run(() => stream.CloseAsync(token).AsTask()).WaitAsync(OperationTimeout).ConfigureAwait(false); }
                catch (TimeoutException exception) { throw new StorageException(StorageFailureKind.Timeout, "The FTP server did not confirm the upload in time.", exception); }
            }
            catch (FtpCommandException command)
            {
                throw FtpExceptionMapper.Map(command);
            }
            catch (Exception exception) when (exception is not StorageException and not OperationCanceledException)
            {
                try { await Task.Run(() => stream.CloseAsync(CancellationToken.None).AsTask()).WaitAsync(OperationTimeout).ConfigureAwait(false); }
                catch (FtpCommandException command) { throw FtpExceptionMapper.Map(command); }
                catch (Exception) { }
                throw;
            }
        }
        finally
        {
            try { await Task.Run(() => stream.DisposeAsync().AsTask()).WaitAsync(OperationTimeout).ConfigureAwait(false); }
            catch (TimeoutException) { }
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return (total, ContentChecksum.Sha256(hash.GetHashAndReset()));
    }

    private static async Task VerifyReadbackAsync(AsyncFtpClient client, string path, long expectedLength, ContentChecksum expectedChecksum, IProgress<long>? progress, CancellationToken token)
    {
        var size = await client.GetFileSize(path, -1, token).ConfigureAwait(false);
        if (size < 0) throw AccessDenied();
        if (size != expectedLength) throw new StorageException(StorageFailureKind.IntegrityMismatch, "The stored object length differs from the uploaded length.");
        await using var stream = await client.OpenRead(path, FtpDataType.Binary, 0, expectedLength, token).ConfigureAwait(false);
        var (actualLength, actualChecksum) = await HashStreamAsync(stream, token, progress, expectedLength).ConfigureAwait(false);
        if (actualLength != expectedLength || actualChecksum != expectedChecksum)
            throw new StorageException(StorageFailureKind.IntegrityMismatch, "The stored object did not read back as uploaded.");
    }

    internal static async Task<(long Length, ContentChecksum Checksum)> HashStreamAsync(Stream stream, CancellationToken token, IProgress<long>? progress = null, long progressTotal = 0)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long total = 0;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), token).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                total += read;
                progress?.Report(progressTotal);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return (total, ContentChecksum.Sha256(hash.GetHashAndReset()));
    }

    private async Task EnsureFolderAsync(AsyncFtpClient client, bool createDefault, CancellationToken token)
    {
        var folder = _options.EffectiveFolder;
        if (await client.DirectoryExists(folder, token).ConfigureAwait(false)) return;
        if (createDefault && _options.UsesDefaultFolder)
        {
            try
            {
                await client.CreateDirectory(folder, true, token).ConfigureAwait(false);
            }
            catch (FtpCommandException exception)
            {
                var mapped = FtpExceptionMapper.Map(exception);
                if (mapped.Kind == StorageFailureKind.TlsSessionReuseRequired) throw mapped;
                if (await client.DirectoryExists(folder, token).ConfigureAwait(false)) return;
                throw AccessDenied(exception);
            }
            if (await client.DirectoryExists(folder, token).ConfigureAwait(false)) return;
        }
        if (await ListedAsync(client, folder.TrimStart('/'), token).ConfigureAwait(false)) throw AccessDenied();
        throw FolderNotFound();
    }

    private async Task<bool> ObjectExistsAsync(AsyncFtpClient client, string path, CancellationToken token)
    {
        if (await client.FileExists(path, token).ConfigureAwait(false)) return true;
        var folder = _options.EffectiveFolder;
        var prefix = folder == "/" ? "/" : folder + "/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("The FTP object path is outside the configured folder.");
        if (await ListedAsync(client, path[prefix.Length..], token, folder).ConfigureAwait(false)) throw AccessDenied();
        return false;
    }

    private static async Task<bool> ListedAsync(AsyncFtpClient client, string path, CancellationToken token, string startFolder = "/")
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = startFolder;
        for (var index = 0; index < segments.Length; index++)
        {
            var listing = await ListDirectoryAsync(client, current, token).ConfigureAwait(false);
            if (!listing.Any(item => string.Equals(item.Name, segments[index], StringComparison.Ordinal))) return false;
            if (index == segments.Length - 1) return true;
            current = current == "/" ? "/" + segments[index] : current + "/" + segments[index];
        }
        return false;
    }

    private static async Task<FtpListItem[]> ListDirectoryAsync(AsyncFtpClient client, string folder, CancellationToken token)
    {
        FtpListItem[] listing;
        var target = folder == "/" ? "/" : folder + "/.";
        try
        {
            listing = await client.GetListing(target, FtpListOption.Auto, token).ConfigureAwait(false);
        }
        catch (FtpCommandException exception)
        {
            var mapped = FtpExceptionMapper.Map(exception);
            if (mapped.Kind == StorageFailureKind.TlsSessionReuseRequired) throw mapped;
            throw AccessDenied(exception);
        }
        if (listing.Length == 0)
        {
            var reply = client.LastReply;
            if (!reply.Success || reply.Message.Contains("failed to open directory", StringComparison.OrdinalIgnoreCase))
                throw AccessDenied();
        }
        return listing;
    }

    private static async Task CreateDirectoryAsync(AsyncFtpClient client, string directory, CancellationToken token)
    {
        if (!await client.DirectoryExists(directory, token).ConfigureAwait(false))
            await client.CreateDirectory(directory, true, token).ConfigureAwait(false);
    }

    private async Task<DateTimeOffset> ModifiedAsync(AsyncFtpClient client, string path, CancellationToken token)
    {
        if (!client.HasFeature(FtpCapability.MDTM)) return DateTimeOffset.UtcNow;
        var modified = await client.GetModifiedTime(path, token).ConfigureAwait(false);
        return new DateTimeOffset(DateTime.SpecifyKind(modified, DateTimeKind.Utc), TimeSpan.Zero);
    }

    private string ResolvePath(StorageObjectKey key)
    {
        Scoped(key);
        foreach (var segment in key.Segments)
            if (!FtpStorageOptions.IsSafeSegment(segment))
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "The storage key is not valid on an FTP server.");
        return "/" + string.Join('/', _options.Prefix.Concat(key.Segments));
    }

    private static string Parent(string path) => path[..path.LastIndexOf('/')];

    private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private StorageObjectKey Scoped(StorageObjectKey key)
    {
        if (_options.ScopeSegments is not { Count: > 0 } scope) return key;
        if (key.Segments.Count < scope.Count || !key.Segments.Take(scope.Count).SequenceEqual(scope))
            throw new StorageException(StorageFailureKind.AccessDenied, "The object is outside the run-scoped FTP path.");
        return key;
    }

    private static StorageException AlreadyExists() => new(StorageFailureKind.AlreadyExists, "An object already exists under this key.");

    private static StorageException AccessDenied(Exception? inner = null) => new(StorageFailureKind.AccessDenied, "The FTP server refused access.", inner);

    private static StorageException FolderNotFound() => new(StorageFailureKind.FolderNotFound, "The FTP folder was not found on the server. Check the folder path.");

    private static StorageException LengthMismatch() => new(StorageFailureKind.IntegrityMismatch, "The content length differs from the expected length.");

    private static StorageException ChecksumMismatch() => new(StorageFailureKind.IntegrityMismatch, "The content checksum differs from the expected checksum.");

    private sealed class FtpSession(AsyncFtpClient client) : IDisposable
    {
        public AsyncFtpClient Client { get; } = client;
        public StorageException? CertificateFailure { get; set; }
        public void Dispose() => Client.Dispose();
    }

    private sealed class FtpReadStream(Stream inner, AsyncFtpClient client) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => inner.ReadAsync(buffer, offset, count, token);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => inner.ReadAsync(buffer, token);
        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                client.Dispose();
            }
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            client.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}

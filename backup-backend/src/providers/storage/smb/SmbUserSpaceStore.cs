using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Reflection;
using BackupPlatform.StorageProviders.Abstractions;
using SMBLibrary;
using SMBLibrary.Client;
using SmbAttributes = SMBLibrary.FileAttributes;

namespace BackupPlatform.StorageProviders.Smb;

internal interface ISmbSession : IDisposable
{
    ISMBFileStore Store { get; }
    uint MaxWriteSize { get; }
    uint MaxReadSize { get; }
    bool Aborted { get; }
    void Abort();
}

internal sealed class SmbUserSpaceStore(SmbStorageOptions options, StorageProviderId id,
    Func<SmbCredential, CancellationToken, Task<ISmbSession>>? open = null, TimeProvider? time = null, SmbNetworkOptions? network = null)
{
    private const int BlockSize = 1024 * 1024;
    private const AccessMask ReadAttributes = (AccessMask)0x80;
    private const AccessMask AddSubdirectory = (AccessMask)0x4;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(10);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SmbNetworkOptions _network = network ?? new SmbNetworkOptions();
    private readonly string[] _prefix = options.Prefix;

    public async Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions put, IProgress<long>? progress, SmbCredential credential, CancellationToken token)
    {
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        var segments = Segments(key);
        var directory = segments[..^1];
        EnsureDirectories(session, directory, create: true);
        var finalPath = Join(segments);
        if (Probe(session, finalPath) is not null) { if (put.Overwrite == StorageOverwritePolicy.Fail || IsDirectory(session, finalPath)) throw AlreadyExists(); }
        var earlierName = put.Checkpoint?.ProviderState is { } name && TemporaryObjectName.IsUniqueFor(name, key.FileName) ? name : null;
        var temporaryName = earlierName ?? TemporaryObjectName.Unique(key.FileName);
        var temporaryPath = Join([.. directory, temporaryName]);
        if (put.RecordCheckpointAsync is { } record) await record(new(0, temporaryName), token).ConfigureAwait(false);
        if (earlierName is not null) Probe(session, temporaryPath);
        object handle = null!;
        var status = Call(session, () => session.Store.CreateFile(out handle, out _, temporaryPath, AccessMask.GENERIC_WRITE | AccessMask.DELETE | AccessMask.SYNCHRONIZE, SmbAttributes.Normal,
            ShareAccess.None, earlierName is null ? CreateDisposition.FILE_CREATE : CreateDisposition.FILE_OVERWRITE_IF,
            CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SEQUENTIAL_ONLY | CreateOptions.FILE_OPEN_REPARSE_POINT, null));
        if (status == NTStatus.STATUS_SHARING_VIOLATION && earlierName is not null)
            throw new StorageException(StorageFailureKind.NetworkUnavailable, "The SMB server still holds the earlier upload open.");
        Check(status);
        var published = false;
        try
        {
            var (length, checksum) = await WriteAsync(session, handle, content, put, progress, token).ConfigureAwait(false);
            Check(Call(session, () => session.Store.FlushFileBuffers(handle)));
            var rename = new FileRenameInformationType2 { ReplaceIfExists = put.Overwrite == StorageOverwritePolicy.Replace, FileName = finalPath };
            status = Call(session, () => session.Store.SetFileInformation(handle, rename));
            if (status == NTStatus.STATUS_OBJECT_NAME_COLLISION) throw AlreadyExists();
            Check(status);
            published = true;
            return new StorageObjectMetadata(new StorageLocation(id, key), length, checksum, DateTimeOffset.UtcNow);
        }
        finally
        {
            Release(session, handle, delete: !published);
        }
    }

    public async Task<bool> ExistsAsync(StorageObjectKey key, SmbCredential credential, CancellationToken token)
    {
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        return Stat(session, Segments(key)) is { IsDirectory: false };
    }

    public async Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, SmbCredential credential, CancellationToken token)
    {
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        return Stat(session, Segments(key)) is { IsDirectory: false } info
            ? new StorageObjectMetadata(new StorageLocation(id, key), info.Length, null, new DateTimeOffset(info.Modified, TimeSpan.Zero)) : null;
    }

    public async Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, SmbCredential credential, CancellationToken token)
    {
        var location = new StorageLocation(id, key);
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        if (Stat(session, Segments(key)) is not { IsDirectory: false } info)
            return new(location, StorageVerificationStatus.Missing, StorageVerificationMethod.ReadBack, null, null);
        if (info.Length != expected.SizeBytes)
            return new(location, StorageVerificationStatus.SizeMismatch, StorageVerificationMethod.ReadBack, info.Length, null);
        await using var stream = OpenRead(session, Segments(key), info.Length, ownsSession: false);
        var actual = await ContentHasher.ComputeSha256Async(stream, null, token).ConfigureAwait(false);
        return new(location, actual == expected.Checksum ? StorageVerificationStatus.Verified : StorageVerificationStatus.ChecksumMismatch, StorageVerificationMethod.ReadBack, info.Length, actual);
    }

    public async Task<Stream> OpenReadAsync(StorageObjectKey key, SmbCredential credential, CancellationToken token)
    {
        var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        try
        {
            var segments = Segments(key);
            if (Stat(session, segments) is not { IsDirectory: false } info) throw new StorageException(StorageFailureKind.NotFound, "The stored object does not exist.");
            return OpenRead(session, segments, info.Length, ownsSession: true);
        }
        catch { session.Dispose(); throw; }
    }

    public async Task<bool> DeleteAsync(StorageObjectKey key, SmbCredential credential, CancellationToken token)
    {
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        var segments = Segments(key);
        if (Stat(session, segments) is not { IsDirectory: false }) return false;
        object handle = null!;
        var status = Call(session, () => session.Store.CreateFile(out handle, out _, Join(segments), AccessMask.DELETE | AccessMask.SYNCHRONIZE, SmbAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_OPEN_REPARSE_POINT, null));
        if (status == NTStatus.STATUS_OBJECT_NAME_NOT_FOUND) return false;
        Check(status);
        try { Check(Call(session, () => session.Store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true }))); }
        catch
        {
            Release(session, handle);
            throw;
        }
        if (Call(session, () => session.Store.CloseFile(handle)) != NTStatus.STATUS_SUCCESS) throw ConnectionLost();
        return true;
    }

    public async Task EnsureDirectoriesAsync(string[] directories, SmbCredential credential, bool create, CancellationToken token)
    {
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        EnsureDirectories(session, directories, create);
    }

    public async Task<bool> DirectoryExistsAsync(string[] segments, SmbCredential credential, CancellationToken token)
    {
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        return Probe(session, Join(segments)) is { IsDirectory: true };
    }

    public async Task<(IReadOnlyList<StorageFolderEntry> Entries, bool Truncated)> ListFoldersAsync(string folder, SmbCredential credential, CancellationToken token)
    {
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        var segments = SmbFolderPath.Segments(folder);
        var path = segments.Length == 0 ? string.Empty : Join(segments);
        object handle = null!;
        var status = Call(session, () => session.Store.CreateFile(out handle, out _, path, AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, SmbAttributes.Directory,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN,
            CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_OPEN_REPARSE_POINT, null));
        if (status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NOT_A_DIRECTORY)
            throw new StorageException(StorageFailureKind.NotFound, "The SMB folder does not exist.");
        Check(status);
        try
        {
            CheckNotLink(session, handle);
            List<QueryDirectoryFileInformation> batch = null!;
            var queryStatus = Call(session, () => session.Store.QueryDirectory(out batch, handle, "*", FileInformationClass.FileDirectoryInformation));
            if (queryStatus is not (NTStatus.STATUS_SUCCESS or NTStatus.STATUS_NO_MORE_FILES or NTStatus.STATUS_NO_SUCH_FILE)) Check(queryStatus);
            var entries = new List<StorageFolderEntry>();
            var truncated = false;
            foreach (var item in batch ?? [])
            {
                if (item is not FileDirectoryInformation info) continue;
                var name = info.FileName;
                if (string.IsNullOrEmpty(name) || name is "." or "..") continue;
                if (!info.FileAttributes.HasFlag(SmbAttributes.Directory) || info.FileAttributes.HasFlag(SmbAttributes.ReparsePoint)) continue;
                if (entries.Count == IFolderBrowser.MaximumFolderEntries) { truncated = true; break; }
                entries.Add(new StorageFolderEntry(name, SmbFolderPath.Join([.. segments, name]), true));
            }
            return (entries, truncated);
        }
        finally { Release(session, handle); }
    }

    public async Task<SmbCapacity> GetCapacityAsync(SmbCredential credential, CancellationToken token)
    {
        using var session = await OpenSessionAsync(credential, token).ConfigureAwait(false);
        FileSystemInformation information = null!;
        Check(Call(session, () => session.Store.GetFileSystemInformation(out information, FileSystemInformationClass.FileFsSizeInformation)));
        var size = (FileFsSizeInformation)information;
        var unit = checked((long)size.BytesPerSector * (long)size.SectorsPerAllocationUnit);
        var total = checked((long)size.TotalAllocationUnits * unit);
        var free = checked((long)size.AvailableAllocationUnits * unit);
        if (total <= 0 || free < 0 || free > total) throw new StorageException(StorageFailureKind.Io, "The SMB share reported an invalid capacity.");
        return new SmbCapacity(total, total - free, free);
    }

    private async Task<ISmbSession> OpenSessionAsync(SmbCredential credential, CancellationToken token) =>
        open is null ? await SmbSession.OpenAsync(options, credential, _network, token).ConfigureAwait(false) : await open(credential, token).ConfigureAwait(false);

    private string[] Segments(StorageObjectKey key)
    {
        var all = new List<string>(_prefix);
        foreach (var segment in key.Segments)
        {
            if (segment.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|', '\0']) >= 0 || segment.EndsWith('.') || segment.EndsWith(' '))
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "The storage key is not valid on an SMB share.");
            all.Add(segment);
        }
        return [.. all];
    }

    private static string Join(IEnumerable<string> segments) => string.Join('\\', segments);

    private static StorageException AlreadyExists() => new(StorageFailureKind.AlreadyExists, "An object already exists under this key.");

    private static NTStatus Call(ISmbSession session, Func<NTStatus> request)
    {
        if (session.Aborted) throw ConnectionLost();
        NTStatus status;
        try { status = request(); }
        catch (Exception exception)
        {
            session.Abort();
            throw ConnectionLost(exception);
        }
        if (status is NTStatus.STATUS_IO_TIMEOUT or NTStatus.STATUS_INVALID_SMB or NTStatus.STATUS_USER_SESSION_DELETED) session.Abort();
        return status;
    }

    private static void Release(ISmbSession session, object handle, bool delete = false)
    {
        try
        {
            if (delete) Call(session, () => session.Store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true }));
            Call(session, () => session.Store.CloseFile(handle));
        }
        catch (StorageException) { }
    }

    private static StorageException ConnectionLost(Exception? cause = null) => new(StorageFailureKind.NetworkUnavailable, "The SMB connection was lost.", cause);

    private async Task<(NTStatus Status, int Written)> WriteBlockAsync(ISmbSession session, object handle, long offset, byte[] data, CancellationToken token)
    {
        var written = 0;
        var request = Task.Run(() => Call(session, () => session.Store.WriteFile(out written, handle, offset, data)), CancellationToken.None);
        try
        {
            try { return (await request.WaitAsync(RequestTimeout, _time, token).ConfigureAwait(false), written); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                await ((Task)request.WaitAsync(CancelGrace, _time)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (!request.IsCompleted) Abandon(session, request);
                throw;
            }
        }
        catch (TimeoutException exception)
        {
            Abandon(session, request);
            throw ConnectionLost(exception);
        }
    }

    private static void Abandon(ISmbSession session, Task request)
    {
        session.Abort();
        _ = request.ContinueWith(static ended => ended.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private static bool EnsureDirectories(ISmbSession session, string[] directories, bool create)
    {
        for (var i = 1; i <= directories.Length; i++)
        {
            var path = Join(directories.Take(i));
            object handle = null!;
            var status = Call(session, () => session.Store.CreateFile(out handle, out _, path, ReadAttributes | AccessMask.SYNCHRONIZE | (create ? AddSubdirectory : 0), SmbAttributes.Directory,
                ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, create ? CreateDisposition.FILE_OPEN_IF : CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_OPEN_REPARSE_POINT, null));
            if (!create && status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NOT_A_DIRECTORY) return false;
            Check(status);
            try
            {
                CheckNotLink(session, handle);
            }
            finally { Release(session, handle); }
        }
        return true;
    }

    private static void CheckNotLink(ISmbSession session, object handle)
    {
        FileInformation result = null!;
        Check(Call(session, () => session.Store.GetFileInformation(out result, handle, FileInformationClass.FileBasicInformation)));
        if (((FileBasicInformation)result).FileAttributes.HasFlag(SmbAttributes.ReparsePoint))
            throw new StorageException(StorageFailureKind.FolderIsLink, "The folder is a link; enter the real folder.");
    }

    private readonly record struct FileStat(long Length, DateTime Modified, bool IsDirectory);

    private FileStat? Stat(ISmbSession session, string[] segments)
    {
        if (!EnsureDirectories(session, segments[..^1], create: false)) return null;
        return Probe(session, Join(segments));
    }

    private static FileStat? Probe(ISmbSession session, string path)
    {
        object handle = null!;
        var status = Call(session, () => session.Store.CreateFile(out handle, out _, path, ReadAttributes | AccessMask.SYNCHRONIZE, SmbAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN, CreateOptions.FILE_OPEN_REPARSE_POINT, null));
        if (status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND) return null;
        Check(status);
        try
        {
            FileInformation result = null!;
            Check(Call(session, () => session.Store.GetFileInformation(out result, handle, FileInformationClass.FileNetworkOpenInformation)));
            var info = (FileNetworkOpenInformation)result;
            if (info.FileAttributes.HasFlag(SmbAttributes.ReparsePoint))
                throw new StorageException(StorageFailureKind.FolderIsLink, "The folder is a link; enter the real folder.");
            return new FileStat(info.EndOfFile, info.LastWriteTime ?? DateTime.UtcNow, info.FileAttributes.HasFlag(SmbAttributes.Directory));
        }
        finally { Release(session, handle); }
    }

    private static bool IsDirectory(ISmbSession session, string path) => Probe(session, path) is { IsDirectory: true };

    private static SmbReadStream OpenRead(ISmbSession session, string[] segments, long length, bool ownsSession)
    {
        object handle = null!;
        var status = Call(session, () => session.Store.CreateFile(out handle, out _, Join(segments), AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, SmbAttributes.Normal,
            ShareAccess.Read, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SEQUENTIAL_ONLY | CreateOptions.FILE_OPEN_REPARSE_POINT, null));
        if (status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND)
            throw new StorageException(StorageFailureKind.NotFound, "The stored object does not exist.");
        Check(status);
        return new SmbReadStream(session, handle, length, ownsSession);
    }

    private async Task<(long Length, ContentChecksum Checksum)> WriteAsync(ISmbSession session, object handle, Stream content, StoragePutOptions put, IProgress<long>? progress, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block = (int)Math.Min(BlockSize, Math.Max(4096, session.MaxWriteSize));
        var buffer = ArrayPool<byte>.Shared.Rent(block);
        long total = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read;
                try { read = await content.ReadAsync(buffer.AsMemory(0, block), token).ConfigureAwait(false); }
                catch (IOException exception) { throw new StorageException(StorageFailureKind.Io, "The content to store could not be read.", exception); }
                if (read == 0) break;
                if (put.ExpectedLength is { } bound && total + read > bound) throw LengthMismatch();
                hash.AppendData(buffer, 0, read);
                var chunk = buffer.AsSpan(0, read).ToArray();
                var offset = 0;
                while (offset < chunk.Length)
                {
                    var (status, written) = await WriteBlockAsync(session, handle, total + offset, offset == 0 ? chunk : chunk[offset..], token).ConfigureAwait(false);
                    Check(status);
                    if (written <= 0) throw new StorageException(StorageFailureKind.Io, "The SMB share accepted no data.");
                    offset += written;
                }
                total += read;
                progress?.Report(total);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        if (put.ExpectedLength is { } expected && total != expected) throw LengthMismatch();
        var checksum = ContentChecksum.Sha256(hash.GetHashAndReset());
        if (put.ExpectedChecksum is { } wanted && wanted != checksum)
            throw new StorageException(StorageFailureKind.IntegrityMismatch, "The content checksum differs from the expected checksum.");
        return (total, checksum);
    }

    private static StorageException LengthMismatch() => new(StorageFailureKind.IntegrityMismatch, "The content length differs from the expected length.");

    internal static void Check(NTStatus status)
    {
        if (status == NTStatus.STATUS_SUCCESS) return;
        throw Map(status);
    }

    internal static StorageException Map(NTStatus status) => status switch
    {
        NTStatus.STATUS_LOGON_FAILURE or NTStatus.STATUS_WRONG_PASSWORD or NTStatus.STATUS_ACCOUNT_DISABLED or NTStatus.STATUS_ACCOUNT_LOCKED_OUT
            or NTStatus.STATUS_ACCOUNT_EXPIRED or NTStatus.STATUS_PASSWORD_EXPIRED or NTStatus.STATUS_ACCOUNT_RESTRICTION
            or NTStatus.STATUS_INVALID_LOGON_HOURS or NTStatus.STATUS_LOGON_TYPE_NOT_GRANTED or NTStatus.STATUS_PASSWORD_MUST_CHANGE
            => new(StorageFailureKind.AuthenticationFailed, "The SMB credentials were rejected."),
        NTStatus.STATUS_BAD_NETWORK_NAME => new(StorageFailureKind.ShareNotFound, "The SMB share was not found on the server."),
        NTStatus.STATUS_ACCESS_DENIED or NTStatus.STATUS_SHARING_VIOLATION => new(StorageFailureKind.AccessDenied, "The SMB share refused access."),
        NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NO_SUCH_FILE => new(StorageFailureKind.NotFound, "The stored object does not exist."),
        NTStatus.STATUS_OBJECT_NAME_COLLISION => AlreadyExists(),
        NTStatus.STATUS_DISK_FULL => new(StorageFailureKind.InsufficientSpace, "The SMB share has no space left."),
        NTStatus.STATUS_NOT_SUPPORTED
            => new(StorageFailureKind.UnsupportedSecurity, "The share requires a sign-in or encryption method this platform does not support."),
        NTStatus.STATUS_IO_TIMEOUT or NTStatus.STATUS_INVALID_SMB or NTStatus.STATUS_USER_SESSION_DELETED => ConnectionLost(),
        _ => new(StorageFailureKind.Io, "The SMB share could not be read or written.")
    };

    internal sealed class SmbSession : ISmbSession
    {
        private static readonly FieldInfo? SigningRequiredField = typeof(SMB2Client).GetField("m_signingRequired", BindingFlags.Instance | BindingFlags.NonPublic);
        private readonly SMB2Client _client;
        internal SmbSession(SMB2Client client, ISMBFileStore store) { _client = client; Store = store; }

        private static FieldInfo SigningField() =>
            SigningRequiredField ?? throw new InvalidOperationException("SMBLibrary SMB2Client no longer has the m_signingRequired field; update the SMB signing enforcement.");

        private static void SetSigningRequired(SMB2Client client) => SigningField().SetValue(client, true);

        private static bool SigningRequired(SMB2Client client) => SigningField().GetValue(client) is true;
        public ISMBFileStore Store { get; }
        public uint MaxWriteSize => _client.MaxWriteSize;
        public uint MaxReadSize => _client.MaxReadSize;
        public bool Aborted { get; private set; }

        public static async Task<SmbSession> OpenAsync(SmbStorageOptions options, SmbCredential credential, SmbNetworkOptions network, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var address = await SmbNetworkValidator.ResolveAsync(options.Host, network, token).ConfigureAwait(false);
            var client = new SMB2Client((int)RequestTimeout.TotalMilliseconds, enableSMB311Support: true, resolveDfsNamespace: false);
            try
            {
                if (!await ConnectAsync(() => client.Connect(address, SMBTransportType.DirectTCPTransport), client.Disconnect, TimeProvider.System, token).ConfigureAwait(false))
                    throw !await ReachableAsync(address, token).ConfigureAwait(false)
                        ? new StorageException(StorageFailureKind.NetworkUnavailable, "The SMB server could not be reached.")
                        : new StorageException(StorageFailureKind.UnsupportedSecurity, "The SMB server needs a sign-in or encryption method this platform does not support.");
                SetSigningRequired(client);
                var login = client.Login(credential.Domain ?? string.Empty, credential.Username, credential.Password, AuthenticationMethod.NTLMv2);
                if (login == NTStatus.STATUS_INVALID_PARAMETER)
                    throw new StorageException(StorageFailureKind.UnsupportedSecurity, "The share requires a sign-in or encryption method this platform does not support.");
                Check(login);
                if (!SigningRequired(client))
                    throw new StorageException(StorageFailureKind.UnsupportedSecurity, "The share does not sign the SMB session.");
                var store = client.TreeConnect(options.Share, out var status);
                Check(status);
                if (store is not SMB2FileStore) throw new StorageException(StorageFailureKind.InvalidConfiguration, "DFS shares are not supported.");
                return new SmbSession(client, store);
            }
            catch { try { client.Disconnect(); } catch (Exception) { } throw; }
        }

        internal static async Task<bool> ConnectAsync(Func<bool> connect, Action close, TimeProvider time, CancellationToken token)
        {
            var pending = Task.Run(connect, CancellationToken.None);
            if (await Task.WhenAny(pending, Task.Delay(ConnectTimeout, time, token)).ConfigureAwait(false) != pending)
            {
                _ = pending.ContinueWith(ended =>
                {
                    _ = ended.Exception;
                    close();
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                token.ThrowIfCancellationRequested();
                throw new StorageException(StorageFailureKind.Timeout, "The SMB server did not answer in time.");
            }
            return await pending.ConfigureAwait(false);
        }

        private static async Task<bool> ReachableAsync(IPAddress address, CancellationToken token)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(address, 445, token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception) when (exception is SocketException or TimeoutException or OperationCanceledException) { return false; }
        }

        public void Abort()
        {
            Aborted = true;
            try { _client.Disconnect(); } catch (Exception) { }
        }

        public void Dispose()
        {
            if (!Aborted)
            {
                try { Store.Disconnect(); _client.Logoff(); } catch (Exception) {  }
            }
            try { _client.Disconnect(); } catch (Exception) { }
        }
    }

    private sealed class SmbReadStream : Stream
    {
        private readonly ISmbSession _session;
        private readonly object _handle;
        private readonly long _length;
        private readonly bool _ownsSession;
        private long _position;
        private byte[] _buffer = [];
        private int _bufferOffset;

        public SmbReadStream(ISmbSession session, object handle, long length, bool ownsSession) { _session = session; _handle = handle; _length = length; _ownsSession = ownsSession; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position - (_buffer.Length - _bufferOffset); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            if (_bufferOffset == _buffer.Length)
            {
                if (_position >= _length) return 0;
                var want = (int)Math.Min(Math.Min(BlockSize, _length - _position), Math.Max(4096u, _session.MaxReadSize));
                byte[] data = [];
                Check(Call(_session, () => _session.Store.ReadFile(out data, _handle, _position, want)));
                if (data.Length == 0) return 0;
                _buffer = data; _bufferOffset = 0; _position += data.Length;
            }
            var count = Math.Min(buffer.Length, _buffer.Length - _bufferOffset);
            _buffer.AsSpan(_bufferOffset, count).CopyTo(buffer);
            _bufferOffset += count;
            return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            token.IsCancellationRequested ? ValueTask.FromCanceled<int>(token) : ValueTask.FromResult(Read(buffer.Span));
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Release(_session, _handle);
                if (_ownsSession) _session.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

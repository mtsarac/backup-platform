using System.Text;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Smb;
using SMBLibrary;
using SMBLibrary.Client;
using Xunit;
using SmbAttributes = SMBLibrary.FileAttributes;

namespace BackupPlatform.UnitTests.Storage;

[Trait("Category", "Frozen")]
public sealed class SmbResumedUploadTests
{
    private static readonly StorageObjectKey Key = new("tenant/job/run/attempt/backup.bak");
    private static readonly SmbStorageOptions Options = new("nas.example", "backups", Guid.NewGuid(), Guid.NewGuid());
    private static readonly string Folder = $@"tenants\{Options.TenantId:N}\connections\{Options.ConnectionId:N}\tenant\job\run\attempt";
    private static readonly byte[] Content = Encoding.UTF8.GetBytes("short");

    [Fact]
    public async Task A_resumed_upload_replaces_the_longer_earlier_one_and_leaves_only_the_final_file()
    {
        var earlier = TemporaryObjectName.Unique(Key.FileName);
        var share = new FakeShare();
        share.Files[$@"{Folder}\{earlier}"] = [.. Encoding.UTF8.GetBytes("a much longer first attempt")];

        await Upload(share, earlier);

        var (path, bytes) = Assert.Single(share.Files);
        Assert.Equal($@"{Folder}\backup.bak", path);
        Assert.Equal(Content, bytes);
    }

    [Fact]
    public async Task A_checkpoint_name_that_is_not_an_upload_of_the_key_is_not_touched()
    {
        var foreign = TemporaryObjectName.Unique("other.bak");
        var share = new FakeShare();
        share.Files[$@"{Folder}\{foreign}"] = [1, 2, 3];
        var recorded = new List<string?>();

        await Upload(share, foreign, recorded);

        Assert.Equal([1, 2, 3], share.Files[$@"{Folder}\{foreign}"]);
        Assert.Equal(Content, share.Files[$@"{Folder}\backup.bak"]);
        Assert.True(TemporaryObjectName.IsUniqueFor(Assert.Single(recorded)!, Key.FileName));
    }

    [Fact]
    public async Task An_earlier_upload_still_held_by_the_server_is_a_temporary_failure_that_keeps_its_name()
    {
        var earlier = TemporaryObjectName.Unique(Key.FileName);
        var share = new FakeShare { Held = $@"{Folder}\{earlier}" };
        share.Files[share.Held] = [1, 2, 3];
        var recorded = new List<string?>();

        var error = await Assert.ThrowsAsync<StorageException>(() => Upload(share, earlier, recorded));

        Assert.Equal(StorageFailureKind.NetworkUnavailable, error.Kind);
        Assert.Equal([earlier], recorded);
        Assert.Equal([share.Held], share.Files.Keys);
    }

    [Fact]
    public async Task A_resumed_upload_that_fails_its_length_check_removes_the_file()
    {
        var earlier = TemporaryObjectName.Unique(Key.FileName);
        var share = new FakeShare();
        share.Files[$@"{Folder}\{earlier}"] = [1, 2, 3];

        var error = await Assert.ThrowsAsync<StorageException>(() => Upload(share, earlier, expectedLength: Content.Length + 1));

        Assert.Equal(StorageFailureKind.IntegrityMismatch, error.Kind);
        Assert.Empty(share.Files);
    }

    private static Task<StorageObjectMetadata> Upload(FakeShare share, string checkpointName, List<string?>? recorded = null, long? expectedLength = null) =>
        new SmbUserSpaceStore(Options, new("smb"), (_, _) => Task.FromResult<ISmbSession>(share)).PutAsync(Key, new MemoryStream(Content),
            new StoragePutOptions(StorageOverwritePolicy.Fail, null, expectedLength ?? Content.Length)
            {
                Checkpoint = new(0, checkpointName),
                RecordCheckpointAsync = (checkpoint, _) => { recorded?.Add(checkpoint.ProviderState); return Task.CompletedTask; }
            }, null, new SmbCredential("user", "password"), default);

    internal sealed class FakeShare : ISmbSession, ISMBFileStore
    {
        public Dictionary<string, List<byte>> Files { get; } = [];
        public string? Held { get; init; }
        public Func<NTStatus?>? OnWrite { get; init; }
        public Func<NTStatus?>? OnFlush { get; init; }
        public Func<NTStatus?>? AfterRename { get; set; }
        public Func<NTStatus?>? OnClose { get; set; }
        public int RequestsAfterAbort { get; private set; }
        public int TreeDisconnects { get; private set; }
        public bool DeletePending { get; private set; }
        public bool Aborted { get; private set; }
        public TaskCompletionSource Released { get; } = new();
        public void Abort() { Aborted = true; Released.TrySetResult(); }
        public void Reconnect() => Aborted = false;
        private void Connected()
        {
            if (!Aborted) return;
            RequestsAfterAbort++;
            throw new InvalidOperationException("The client is no longer connected");
        }
        public ISMBFileStore Store => this;
        public uint MaxWriteSize => 65536;
        public uint MaxReadSize => 65536;

        private sealed class Handle(string path, bool directory)
        {
            public string Path { get; set; } = path;
            public bool Directory { get; } = directory;
            public bool Delete { get; set; }
        }

        public NTStatus CreateFile(out object handle, out FileStatus fileStatus, string path, AccessMask desiredAccess, SmbAttributes fileAttributes,
            ShareAccess shareAccess, CreateDisposition createDisposition, CreateOptions createOptions, SecurityContext securityContext)
        {
            handle = null!;
            fileStatus = FileStatus.FILE_OPENED;
            if (createOptions.HasFlag(CreateOptions.FILE_DIRECTORY_FILE))
            {
                handle = new Handle(path, true);
                return NTStatus.STATUS_SUCCESS;
            }
            var exists = Files.ContainsKey(path);
            if (path == Held && desiredAccess.HasFlag(AccessMask.GENERIC_WRITE)) return NTStatus.STATUS_SHARING_VIOLATION;
            if (createDisposition == CreateDisposition.FILE_OPEN && !exists) return NTStatus.STATUS_OBJECT_NAME_NOT_FOUND;
            if (createDisposition == CreateDisposition.FILE_CREATE && exists) return NTStatus.STATUS_OBJECT_NAME_COLLISION;
            if (createDisposition is CreateDisposition.FILE_CREATE or CreateDisposition.FILE_OVERWRITE_IF) Files[path] = [];
            handle = new Handle(path, false);
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus GetFileInformation(out FileInformation result, object handle, FileInformationClass informationClass)
        {
            var file = (Handle)handle;
            var attributes = file.Directory ? SmbAttributes.Directory : SmbAttributes.Normal;
            result = informationClass == FileInformationClass.FileBasicInformation
                ? new FileBasicInformation { FileAttributes = attributes }
                : new FileNetworkOpenInformation { FileAttributes = attributes, EndOfFile = file.Directory ? 0 : Files[file.Path].Count };
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus WriteFile(out int numberOfBytesWritten, object handle, long offset, byte[] data)
        {
            Connected();
            numberOfBytesWritten = 0;
            if (OnWrite?.Invoke() is { } scripted) return scripted;
            var bytes = Files[((Handle)handle).Path];
            while (bytes.Count < offset + data.Length) bytes.Add(0);
            for (var index = 0; index < data.Length; index++) bytes[(int)offset + index] = data[index];
            numberOfBytesWritten = data.Length;
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus SetFileInformation(object handle, FileInformation information)
        {
            Connected();
            var file = (Handle)handle;
            if (information is FileRenameInformationType2 rename)
            {
                if (Files.ContainsKey(rename.FileName) && !rename.ReplaceIfExists) return NTStatus.STATUS_OBJECT_NAME_COLLISION;
                Files[rename.FileName] = Files[file.Path];
                Files.Remove(file.Path);
                file.Path = rename.FileName;
                if (AfterRename?.Invoke() is { } lost) return lost;
            }
            if (information is FileDispositionInformation disposition) file.Delete = DeletePending = disposition.DeletePending;
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus CloseFile(object handle)
        {
            Connected();
            if (OnClose?.Invoke() is { } scripted) return scripted;
            if (handle is Handle { Delete: true } file) Files.Remove(file.Path);
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus FlushFileBuffers(object handle)
        {
            Connected();
            return OnFlush?.Invoke() ?? NTStatus.STATUS_SUCCESS;
        }
        public void Dispose() { }
        public NTStatus Disconnect()
        {
            TreeDisconnects++;
            return NTStatus.STATUS_SUCCESS;
        }
        public NTStatus ReadFile(out byte[] data, object handle, long offset, int maxCount)
        {
            data = [.. Files[((Handle)handle).Path].Skip((int)offset).Take(maxCount)];
            return NTStatus.STATUS_SUCCESS;
        }
        public NTStatus LockFile(object handle, long byteOffset, long length, bool exclusiveLock) => throw new NotSupportedException();
        public NTStatus UnlockFile(object handle, long byteOffset, long length) => throw new NotSupportedException();
        public NTStatus QueryDirectory(out List<QueryDirectoryFileInformation> result, object handle, string fileName, FileInformationClass informationClass) => throw new NotSupportedException();
        public NTStatus GetFileSystemInformation(out FileSystemInformation result, FileSystemInformationClass informationClass) => throw new NotSupportedException();
        public NTStatus SetFileSystemInformation(FileSystemInformation information) => throw new NotSupportedException();
        public NTStatus GetSecurityInformation(out SecurityDescriptor result, object handle, SecurityInformation securityInformation) => throw new NotSupportedException();
        public NTStatus SetSecurityInformation(object handle, SecurityInformation securityInformation, SecurityDescriptor securityDescriptor) => throw new NotSupportedException();
        public NTStatus NotifyChange(out object ioRequest, object handle, NotifyChangeFilter completionFilter, bool watchTree, int outputBufferSize, OnNotifyChangeCompleted onNotifyChangeCompleted, object context) => throw new NotSupportedException();
        public NTStatus Cancel(object ioRequest) => throw new NotSupportedException();
        public NTStatus DeviceIOControl(object handle, uint ctlCode, byte[] input, out byte[] output, int maxOutputLength) => throw new NotSupportedException();
    }
}

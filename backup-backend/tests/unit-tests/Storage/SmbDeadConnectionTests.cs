using System.Text;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.UnitTests.Backup;
using BackupPlatform.StorageProviders.Smb;
using Microsoft.Extensions.Time.Testing;
using SMBLibrary;
using SMBLibrary.Client;
using Xunit;
using FakeShare = BackupPlatform.UnitTests.Storage.SmbResumedUploadTests.FakeShare;

namespace BackupPlatform.UnitTests.Storage;

[Trait("Category", "Frozen")]
public sealed class SmbDeadConnectionTests
{
    private static readonly StorageObjectKey Key = new("tenant/job/run/attempt/backup.bak");
    private static readonly SmbStorageOptions Options = new("nas.example", "backups", Guid.NewGuid(), Guid.NewGuid());
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(20);
    private readonly SignallingTime _time = new();
    private readonly TaskCompletionSource _writing = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task A_write_that_never_returns_ends_at_the_deadline_as_a_network_failure()
    {
        var share = Blocked();
        var upload = Upload(share);
        await _writing.Task.WaitAsync(Guard);
        await _time.DeadlineStarted.Task.WaitAsync(Guard);

        Assert.Equal(TimeSpan.FromSeconds(60), SmbUserSpaceStore.RequestTimeout);
        _time.Advance(SmbUserSpaceStore.RequestTimeout - TimeSpan.FromSeconds(1));
        Assert.False(upload.IsCompleted);
        Assert.False(share.Aborted);
        _time.Advance(TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<StorageException>(() => upload.WaitAsync(Guard));
        Assert.Equal(StorageFailureKind.NetworkUnavailable, error.Kind);
        Assert.True(share.Aborted);
    }

    [Fact]
    public async Task Cancelling_during_a_write_that_never_returns_ends_the_connection_after_the_grace_time()
    {
        var share = Blocked();
        using var cancel = new CancellationTokenSource();
        var upload = Upload(share, cancel.Token);
        await _writing.Task.WaitAsync(Guard);

        await cancel.CancelAsync();
        await _time.GraceStarted.Task.WaitAsync(Guard);
        _time.Advance(SmbUserSpaceStore.CancelGrace - TimeSpan.FromSeconds(1));
        Assert.False(upload.IsCompleted);
        Assert.False(share.Aborted);
        _time.Advance(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload);
        Assert.True(share.Aborted);
    }

    [Fact]
    public async Task Cancelling_during_a_slow_write_lets_it_finish_and_removes_the_partial_file()
    {
        using var cancel = new CancellationTokenSource();
        using var finish = new ManualResetEventSlim();
        var share = new FakeShare { OnWrite = () => { _writing.TrySetResult(); finish.Wait(Guard); return null; } };
        var upload = Upload(share, cancel.Token);
        await _writing.Task.WaitAsync(Guard);

        await cancel.CancelAsync();
        finish.Set();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload.WaitAsync(Guard));
        Assert.False(share.Aborted);
        Assert.Empty(share.Files);
    }

    [Theory]
    [InlineData(NTStatus.STATUS_IO_TIMEOUT)]
    [InlineData(NTStatus.STATUS_INVALID_SMB)]
    public async Task A_lost_connection_is_a_network_failure_even_when_the_cleanup_throws(NTStatus status)
    {
        var share = new FakeShare { OnWrite = () => status };

        var error = await Assert.ThrowsAsync<StorageException>(() => Upload(share).WaitAsync(Guard));

        Assert.Equal(StorageFailureKind.NetworkUnavailable, error.Kind);
        Assert.True(share.Aborted);
    }

    [Fact]
    public async Task A_refused_write_keeps_its_reason_when_the_cleanup_throws()
    {
        FakeShare? share = null;
        share = new FakeShare { OnWrite = () => { share!.Abort(); return NTStatus.STATUS_DISK_FULL; } };

        var error = await Assert.ThrowsAsync<StorageException>(() => Upload(share).WaitAsync(Guard));

        Assert.Equal(StorageFailureKind.InsufficientSpace, error.Kind);
    }

    [Fact]
    public async Task A_library_failure_after_the_last_block_is_a_network_failure()
    {
        var share = new FakeShare { OnFlush = () => throw new InvalidOperationException("Not enough credits") };

        var error = await Assert.ThrowsAsync<StorageException>(() => Upload(share).WaitAsync(Guard));

        Assert.Equal(StorageFailureKind.NetworkUnavailable, error.Kind);
        Assert.True(share.Aborted);
    }

    [Theory]
    [InlineData(NTStatus.STATUS_IO_TIMEOUT)]
    [InlineData(NTStatus.STATUS_USER_SESSION_DELETED)]
    public async Task No_request_follows_a_lost_connection(NTStatus status)
    {
        var share = new FakeShare { OnWrite = () => status };

        await Assert.ThrowsAsync<StorageException>(() => Upload(share).WaitAsync(Guard));

        Assert.True(share.Aborted);
        Assert.Equal(0, share.RequestsAfterAbort);
    }

    [Fact]
    public void Disposing_an_aborted_session_sends_no_tree_disconnect()
    {
        var share = new FakeShare();
        var session = new SmbUserSpaceStore.SmbSession(new SMB2Client(), share);

        session.Abort();
        session.Dispose();

        Assert.Equal(0, share.TreeDisconnects);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connection_that_completes_after_it_was_given_up_is_closed(bool cancelled)
    {
        using var finish = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connect = SmbUserSpaceStore.SmbSession.ConnectAsync(() => { finish.Wait(Guard); return true; }, () => closed.TrySetResult(), _time, cancel.Token);

        if (cancelled) await cancel.CancelAsync();
        else _time.Advance(TimeSpan.FromSeconds(30));

        if (cancelled) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect.WaitAsync(Guard));
        else Assert.Equal(StorageFailureKind.Timeout, (await Assert.ThrowsAsync<StorageException>(() => connect.WaitAsync(Guard))).Kind);
        Assert.False(closed.Task.IsCompleted);
        finish.Set();
        await closed.Task.WaitAsync(Guard);
    }

    [Theory]
    [InlineData(NTStatus.STATUS_INVALID_SMB)]
    [InlineData(NTStatus.STATUS_ACCESS_DENIED)]
    public async Task A_delete_without_a_confirmed_close_is_a_network_failure(NTStatus closing)
    {
        var share = new FakeShare();
        await Upload(share);
        share.OnClose = () => share.Files.Count == 1 && share.DeletePending ? closing : null;

        var error = await Assert.ThrowsAsync<StorageException>(() => Store(share).DeleteAsync(Key, new SmbCredential("user", "password"), default));

        Assert.Equal(StorageFailureKind.NetworkUnavailable, error.Kind);
    }

    [Fact]
    public async Task A_backup_whose_rename_reply_is_lost_succeeds_when_the_published_file_is_identical()
    {
        using var harness = new PipelineHarness();
        var share = new FakeShare();
        share.AfterRename = () => { share.AfterRename = null; return NTStatus.STATUS_INVALID_SMB; };

        var result = await RunBackup(harness, share);

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        Assert.Equal(PipelineHarness.BackupBytes, Assert.Single(share.Files).Value);
    }

    [Fact]
    public async Task A_foreign_file_found_after_a_lost_rename_reply_is_neither_accepted_nor_deleted()
    {
        using var harness = new PipelineHarness();
        var share = new FakeShare();
        share.AfterRename = () =>
        {
            share.AfterRename = null;
            share.Files[share.Files.Keys.Single()] = [9, 9, 9];
            return NTStatus.STATUS_INVALID_SMB;
        };

        var result = await RunBackup(harness, share);

        Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
        Assert.Equal(BackupPipelineReasons.StorageAlreadyExists, result.Failure!.ReasonCode);
        Assert.Equal([9, 9, 9], Assert.Single(share.Files).Value);
    }

    private static Task<DatabaseBackupPipelineResult> RunBackup(PipelineHarness harness, FakeShare share) =>
        harness.RunAsync(harness.Request() with { AttemptId = Guid.NewGuid(),
            Destinations = [new(new("smb"), new SmbShare(Store(share)), Guid.NewGuid(), true)], RecordCheckpointAsync = (_, _) => Task.CompletedTask });

    private static SmbUserSpaceStore Store(FakeShare share) => new(Options, new("smb"), (_, _) =>
    {
        share.Reconnect();
        return Task.FromResult<ISmbSession>(share);
    });

    private sealed class SmbShare(SmbUserSpaceStore store) : IStorageProvider
    {
        private static readonly SmbCredential Credential = new("user", "password");
        public StorageProviderId Id { get; } = new("smb");
        public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Read, StorageCapabilityIds.Delete]);
        public StorageTopology Topology => StorageTopology.AgentDirect;
        public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken token) =>
            store.PutAsync(key, content, options, progress, Credential, token);
        public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken token) =>
            store.VerifyAsync(key, expected, Credential, token);
        public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken token) => store.DeleteAsync(key, Credential, token);
        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken token) =>
            store.DeleteAsync(new(string.Join('/', key.Segments.SkipLast(1).Append(providerState))), Credential, token);
        public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken token) => throw new NotSupportedException();
        public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken token) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken token) => throw new NotSupportedException();
        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class SignallingTime : FakeTimeProvider
    {
        public TaskCompletionSource DeadlineStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource GraceStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == SmbUserSpaceStore.RequestTimeout) DeadlineStarted.TrySetResult();
            if (dueTime == SmbUserSpaceStore.CancelGrace) GraceStarted.TrySetResult();
            return timer;
        }
    }

    private FakeShare Blocked()
    {
        FakeShare? share = null;
        share = new FakeShare
        {
            OnWrite = () =>
            {
                _writing.TrySetResult();
                share!.Released.Task.Wait(Guard);
                throw new InvalidOperationException("The client is no longer connected");
            }
        };
        return share;
    }

    private Task<StorageObjectMetadata> Upload(FakeShare share, CancellationToken token = default) =>
        new SmbUserSpaceStore(Options, new("smb"), (_, _) => Task.FromResult<ISmbSession>(share), _time).PutAsync(Key, new MemoryStream(Encoding.UTF8.GetBytes("short")),
            new StoragePutOptions(StorageOverwritePolicy.Fail), null, new SmbCredential("user", "password"), token);
}

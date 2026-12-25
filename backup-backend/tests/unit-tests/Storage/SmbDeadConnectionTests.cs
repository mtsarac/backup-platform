using System.Text;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Smb;
using Microsoft.Extensions.Time.Testing;
using SMBLibrary;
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
        await AdvanceUntilCompleted(upload, SmbUserSpaceStore.CancelGrace);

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

    private sealed class SignallingTime : FakeTimeProvider
    {
        public TaskCompletionSource DeadlineStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            DeadlineStarted.TrySetResult();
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

    private async Task AdvanceUntilCompleted(Task upload, TimeSpan step)
    {
        using var guard = new CancellationTokenSource(Guard);
        while (!upload.IsCompleted)
        {
            _time.Advance(step);
            await Task.Yield();
            guard.Token.ThrowIfCancellationRequested();
        }
    }

    private Task<StorageObjectMetadata> Upload(FakeShare share, CancellationToken token = default) =>
        new SmbUserSpaceStore(Options, new("smb"), (_, _) => Task.FromResult<ISmbSession>(share), _time).PutAsync(Key, new MemoryStream(Encoding.UTF8.GetBytes("short")),
            new StoragePutOptions(StorageOverwritePolicy.Fail), null, new SmbCredential("user", "password"), token);
}

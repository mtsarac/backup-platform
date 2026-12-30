namespace BackupPlatform.SnapshotProviders.Abstractions;

public enum SnapshotKind { Vss }

public sealed record SnapshotRequest(string Source, string SnapshotDirectory, string Name);

public interface ISnapshotProvider
{
    SnapshotKind Kind { get; }
    Task<SnapshotLease> CreateAsync(SnapshotRequest request, CancellationToken cancellationToken);
}

public interface ISnapshotSweeper
{
    SnapshotKind Kind { get; }
    Task<int> SweepLeftoversAsync(string snapshotDirectory, CancellationToken cancellationToken);
}

public sealed class SnapshotLease(string path, Func<Task> cleanup) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool deleted;
    public string Path { get; } = path;

    public bool Succeeded { get; set; }
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (deleted) return;
            await cleanup().ConfigureAwait(false);
            deleted = true;
        }
        finally { gate.Release(); }
    }
}

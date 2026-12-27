using System.Collections.Concurrent;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupArchiveLoadGate(TimeSpan? waitLimit = null)
{
    private const int GlobalLimit = 1;
    private readonly TimeSpan _waitLimit = waitLimit ?? TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim _global = new(GlobalLimit, GlobalLimit);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _perTenant = new(StringComparer.Ordinal);

    public async Task<IDisposable> EnterAsync(string tenantId, CancellationToken cancellationToken)
    {
        var tenant = _perTenant.GetOrAdd(tenantId, _ => new SemaphoreSlim(1, 1));
        using var timeout = new CancellationTokenSource(_waitLimit);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await tenant.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new BackupArchiveException("try_again_later");
        }
        try
        {
            await _global.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            tenant.Release();
            if (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                throw new BackupArchiveException("try_again_later");
            throw;
        }
        return new Lease(tenant, _global);
    }

    private sealed class Lease(SemaphoreSlim tenant, SemaphoreSlim global) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            global.Release();
            tenant.Release();
        }
    }
}

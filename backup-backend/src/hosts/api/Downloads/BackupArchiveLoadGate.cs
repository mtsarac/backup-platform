using System.Collections.Concurrent;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupArchiveLoadGate
{
    private const int GlobalLimit = 2;
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim _global = new(GlobalLimit, GlobalLimit);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _perTenant = new(StringComparer.Ordinal);

    public async Task<IDisposable> EnterAsync(string tenantId, CancellationToken cancellationToken)
    {
        var tenant = _perTenant.GetOrAdd(tenantId, _ => new SemaphoreSlim(1, 1));
        using var timeout = new CancellationTokenSource(WaitLimit);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await tenant.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new BackupArchiveException("try_again_later");
        }
        try
        {
            await _global.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            tenant.Release();
            throw new BackupArchiveException("try_again_later");
        }
        return new Lease(tenant, _global);
    }

    private sealed class Lease(SemaphoreSlim tenant, SemaphoreSlim global) : IDisposable
    {
        public void Dispose()
        {
            global.Release();
            tenant.Release();
        }
    }
}

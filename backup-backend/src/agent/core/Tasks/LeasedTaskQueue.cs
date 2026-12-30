using System.Threading.Channels;
using BackupPlatform.Agent.Core.Updates;

namespace BackupPlatform.Agent.Core.Tasks;

internal sealed class LeasedTaskQueue<TTask>(TimeProvider time, AgentUpdateGate? updates, int capacity = 1)
{
    private readonly Channel<(TTask Task, Guid Key)> _queue = Channel.CreateBounded<(TTask, Guid)>(new BoundedChannelOptions(capacity) { SingleReader = true });
    private readonly Dictionary<Guid, (DateTimeOffset ExpiresAt, bool InFlight)> _seen = [];
    private readonly object _sync = new();
    private int _started;

    public bool TryEnqueue(TTask task, Guid key, DateTimeOffset expiresAt)
    {
        lock (_sync)
        {
            var now = time.GetUtcNow();
            foreach (var (seen, entry) in _seen)
                if (!entry.InFlight && entry.ExpiresAt <= now) _seen.Remove(seen);

            if (expiresAt <= now || _seen.ContainsKey(key)) return false;
            bool Enqueue() => _queue.Writer.TryWrite((task, key));
            if (!(updates?.TryQueue(Enqueue) ?? Enqueue())) return false;
            _seen.Add(key, (expiresAt, true));
            return true;
        }
    }

    public void RetainUntil(Guid key, DateTimeOffset expiresAt)
    {
        lock (_sync) _seen[key] = (expiresAt, true);
    }

    public async Task RunAsync(Func<TTask, CancellationToken, Task> execute, Action<TTask, Exception> onError,
        CancellationToken stoppingToken, bool reportCancellation = true)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("The task worker can only run once.");
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!await _queue.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false)) break;
                if (!_queue.Reader.TryRead(out var entry)) continue;
                try { await execute(entry.Task, stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (OperationCanceledException) when (!reportCancellation) { }
                catch (Exception exception) { onError(entry.Task, exception); }
                finally
                {
                    lock (_sync) _seen[entry.Key] = (_seen[entry.Key].ExpiresAt, false);
                    updates?.Complete();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            _queue.Writer.Complete();
            while (_queue.Reader.TryRead(out _)) updates?.Complete();
        }
    }
}

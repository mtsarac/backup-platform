namespace BackupPlatform.Agent.Core.Updates;

public sealed class AgentUpdateGate(bool startBlocked = false)
{
    private readonly object _sync = new();
    private int _work;
    private bool _updating = startBlocked;
    private TaskCompletionSource? _drained;

    public bool TryQueue(Func<bool> enqueue)
    {
        lock (_sync)
        {
            if (_updating || !enqueue()) return false;
            _work++;
            return true;
        }
    }

    public void Complete()
    {
        lock (_sync)
        {
            if (--_work == 0) _drained?.TrySetResult();
        }
    }

    public Task BeginUpdateAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _updating = true;
            return _work == 0 ? Task.CompletedTask
                : (_drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(cancellationToken);
        }
    }

    public void CancelUpdate()
    {
        lock (_sync)
        {
            _drained = null;
            _updating = false;
        }
    }
}
